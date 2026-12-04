// Copyright © 2017-2025 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace QuickLook.Plugin.CADImport;

internal partial class CADImaging
{
    private const long MaxCachePixels = 16L * 1024 * 1024;
    private readonly Timer renderPollTimer = new Timer { Interval = 16 };
    private CadRenderWorker renderWorker;
    private CadRenderResult detailFrame;
    private Bitmap navigationFrame => detailFrame?.Bitmap;
    private CadRenderRequest frameRequest => detailFrame?.Request;
    private readonly List<CadRenderResult> scaleHistory = new List<CadRenderResult>();
    private const int MaxHistoryFrames = 6;
    private CadRenderRequest lastRequested;
    private long nextSequence;
    private string renderError;
    private CadRenderResult overviewFrame;
    private bool overviewRequested;
    private const double NavigationFrameIntervalMs = 1000.0 / 30;
    private long lastPaintStart;
    private long lastWheelInput;
    private bool navigationPaintPending;

    // Keep the last actually presented camera separate from the requested
    // camera. Only the latter is sent to the CAD worker.
    private const double MaxZoomUpscale = 1.5;
    // Do not magnify a single overview pixel into a large coloured band
    // while revealing a new part of the drawing during pan.
    private const double MaxPanUpscale = 1.5;
    private Bitmap presentedFrame;
    private RectangleF presentedView;
    private bool zoomHeld;

    private void ClearPresentedFrame()
    {
        presentedFrame?.Dispose();
        presentedFrame = null;
        presentedView = RectangleF.Empty;
        zoomHeld = false;
    }

    private static double Since(long timestamp)
    {
        return (Stopwatch.GetTimestamp() - timestamp) * 1000.0 / Stopwatch.Frequency;
    }

    private void RequestNavigationPaint()
    {
        if (cadPictBox == null)
            return;
        // Coalesce only mouse-driven invalidations. Never skip Paint itself:
        // Windows may need the image after resize, expose or a render result.
        if (lastPaintStart == 0 || Since(lastPaintStart) >= NavigationFrameIntervalMs)
        {
            navigationPaintPending = false;
            cadPictBox.Invalidate();
        }
        else
            navigationPaintPending = true;
    }

    private void OnRenderPoll(object sender, EventArgs e)
    {
        if (renderWorker == null || cadPictBox == null)
            return;

        if (navigationPaintPending &&
            (lastPaintStart == 0 || Since(lastPaintStart) >= NavigationFrameIntervalMs))
        {
            navigationPaintPending = false;
            cadPictBox.Invalidate();
        }

        // Overview has its own one-shot result slot, so a newer detail
        // result cannot evict it before the UI receives it.
        bool changed = false;
        var overview = renderWorker.TakeOverviewResult();
        if (overview != null)
        {
            profile.Note(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "async.overview_result seq={0} render_ms={1:F3} wait_ms={2:F3} error={3}",
                overview.Request.Sequence, overview.RenderMs, overview.WaitMs, overview.Error ?? "none"));
            if (overview.Bitmap != null)
            {
                overviewFrame?.Bitmap?.Dispose();
                overviewFrame = overview;
                TrimHistory();
                profile.Note("cache.overview captured seq=" + overview.Request.Sequence +
                    " size=" + overview.Bitmap.Width + "x" + overview.Bitmap.Height);
            }
            else
            {
                profile.Note("cache.overview_failed " + overview.Error);
                if (ReferenceEquals(lastRequested, overview.Request))
                    lastRequested = null;
            }
            changed = true;
        }

        var result = renderWorker.TakeResult();
        if (result == null)
        {
            if (changed)
                cadPictBox.Invalidate();
            return;
        }

        profile.Note(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "async.result seq={0} render_ms={1:F3} wait_ms={2:F3} error={3}",
            result.Request.Sequence, result.RenderMs, result.WaitMs, result.Error ?? "none"));

        if (result.Bitmap != null)
        {
            // Retain completed frames, even if the camera has already moved.
            // Selection is independent from arrival order and occurs in Paint.
            var old = detailFrame;
            detailFrame = result;
            renderError = null;
            if (old != null)
                RememberFrame(old);
            TrimHistory();
            profile.Note("cache.detail_captured seq=" + frameRequest.Sequence +
                " size=" + navigationFrame.Width + "x" + navigationFrame.Height +
                " padding=" + frameRequest.Padding.X + "," + frameRequest.Padding.Y +
                " history=" + scaleHistory.Count);
        }
        else
        {
            renderError = result.Error;
        }
        cadPictBox.Invalidate();
    }

    private void ClearNavigationFrames()
    {
        ClearPresentedFrame();
        detailFrame?.Bitmap?.Dispose();
        detailFrame = null;
        foreach (var frame in scaleHistory)
            frame.Bitmap.Dispose();
        scaleHistory.Clear();
        overviewFrame?.Bitmap?.Dispose();
        overviewFrame = null;
        overviewRequested = false;
        lastRequested = null;
        lastPaintStart = 0;
        lastWheelInput = 0;
        navigationPaintPending = false;
    }

    private void RememberFrame(CadRenderResult frame)
    {
        // Keep different scales or substantially different drawing regions.
        // Overlapping frames at approximately the same zoom are redundant.
        if (SimilarFrame(frame, detailFrame))
        {
            frame.Bitmap.Dispose();
            return;
        }
        for (int i = scaleHistory.Count - 1; i >= 0; --i)
        {
            if (!SimilarFrame(scaleHistory[i], frame) &&
                !SimilarFrame(scaleHistory[i], detailFrame))
                continue;
            scaleHistory[i].Bitmap.Dispose();
            scaleHistory.RemoveAt(i);
        }
        scaleHistory.Insert(0, frame);
    }

    private static bool SimilarFrame(CadRenderResult a, CadRenderResult b)
    {
        if (a == null || b == null)
            return false;
        double ratioX = (double)a.Request.View.Width / b.Request.View.Width;
        double ratioY = (double)a.Request.View.Height / b.Request.View.Height;
        if (ratioX < 0.9 || ratioX > 1.1 || ratioY < 0.9 || ratioY > 1.1 ||
            Math.Abs(a.Request.DpiX - b.Request.DpiX) >= 0.1f ||
            Math.Abs(a.Request.DpiY - b.Request.DpiY) >= 0.1f)
            return false;
        var coverage = GetCoverage(b.Bitmap, b.Request, a.Request.View, a.Request.Size);
        return Area(coverage) >= 0.85 * a.Request.Size.Width * a.Request.Size.Height;
    }

    private static long FramePixels(CadRenderResult frame)
    {
        return frame == null ? 0 : (long)frame.Bitmap.Width * frame.Bitmap.Height;
    }

    private void TrimHistory()
    {
        long pixels = FramePixels(detailFrame) + FramePixels(overviewFrame);
        foreach (var frame in scaleHistory)
            pixels += FramePixels(frame);
        while (scaleHistory.Count > MaxHistoryFrames ||
            (scaleHistory.Count > 0 && pixels > MaxCachePixels))
        {
            int last = scaleHistory.Count - 1;
            var frame = scaleHistory[last];
            pixels -= FramePixels(frame);
            frame.Bitmap.Dispose();
            scaleHistory.RemoveAt(last);
        }
    }

    private static string DescribeView(RectangleF view)
    {
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "x={0:F2} y={1:F2} w={2:F2} h={3:F2}", view.X, view.Y, view.Width, view.Height);
    }

    private void RequestOverview(Graphics g, RectangleF currentView, Size size)
    {
        if (overviewRequested)
            return;

        overviewRequested = true;
        // Compute an explicit fit rectangle from the loaded drawing dimensions,
        // not an approximate test of whether the current pan/zoom happens to fit.
        double width = drawingWidth;
        double height = drawingHeight;
        if (width <= 0 || height <= 0 || double.IsNaN(width) || double.IsNaN(height) ||
            double.IsInfinity(width) || double.IsInfinity(height))
        {
            profile.Note("cache.overview_skipped invalid_drawing_extents");
            return;
        }

        double scale = Math.Min(size.Width / width, size.Height / height);
        float fitWidth = (float)(width * scale);
        float fitHeight = (float)(height * scale);
        if (fitWidth <= 0 || fitHeight <= 0 || float.IsNaN(fitWidth) || float.IsNaN(fitHeight) ||
            float.IsInfinity(fitWidth) || float.IsInfinity(fitHeight))
        {
            profile.Note("cache.overview_skipped invalid_fit");
            return;
        }

        var fit = new RectangleF((size.Width - fitWidth) / 2f, (size.Height - fitHeight) / 2f,
            fitWidth, fitHeight);
        // Reuse the initial view if it already fits exactly; otherwise the
        // dedicated overview is independent of the current camera.
        if (currentView.Left >= 0 && currentView.Top >= 0 &&
            currentView.Right <= size.Width && currentView.Bottom <= size.Height &&
            Math.Abs(currentView.Width - fit.Width) < 0.01f &&
            Math.Abs(currentView.Height - fit.Height) < 0.01f)
            fit = currentView;

        var request = new CadRenderRequest(++nextSequence, fit, size, g.DpiX, g.DpiY, true);
        renderWorker.Request(request);
        profile.Note("cache.overview_requested seq=" + request.Sequence + " " + DescribeView(fit) +
            " viewport=" + size.Width + "x" + size.Height);

        if (request.Matches(currentView, size, g.DpiX, g.DpiY))
            lastRequested = request;
    }

    private static double Area(RectangleF rectangle)
    {
        return (double)rectangle.Width * rectangle.Height;
    }

    private static bool SameScale(CadRenderRequest request, RectangleF view)
    {
        return Math.Abs((double)view.Width / request.View.Width - 1) < 0.00001 &&
            Math.Abs((double)view.Height / request.View.Height - 1) < 0.00001;
    }

    private static bool CanReuseOverscan(CadRenderResult frame, Graphics g, RectangleF view, Size size)
    {
        if (frame == null || !SameScale(frame.Request, view) ||
            Math.Abs(frame.Request.DpiX - g.DpiX) >= 0.1f ||
            Math.Abs(frame.Request.DpiY - g.DpiY) >= 0.1f)
            return false;
        var request = frame.Request;
        double x = view.X - request.RenderView.X;
        double y = view.Y - request.RenderView.Y;
        double marginX = request.Padding.X / 2.0;
        double marginY = request.Padding.Y / 2.0;
        return x <= -marginX && y <= -marginY &&
            x + frame.Bitmap.Width >= size.Width + marginX &&
            y + frame.Bitmap.Height >= size.Height + marginY;
    }

    private static double FrameScore(CadRenderResult frame, RectangleF view, Size size, RectangleF region)
    {
        if (frame == null)
            return 0;
        var covered = RectangleF.Intersect(GetCoverage(frame.Bitmap, frame.Request, view, size), region);
        if (covered.Width <= 0 || covered.Height <= 0)
            return 0;

        double sx = (double)view.Width / frame.Request.RenderView.Width;
        double sy = (double)view.Height / frame.Request.RenderView.Height;
        // Prefer useful pixel density: upscaling is expensive in lost detail,
        // moderate downscaling is less objectionable, extreme downscaling
        // still risks losing thin strokes. Score only the visible area.
        double upscale = Math.Max(1, Math.Max(sx, sy));
        double downscale = Math.Min(1, Math.Min(sx, sy));
        return Area(covered) / upscale * Math.Pow(downscale, 0.35);
    }

    private static double Upscale(CadRenderResult frame, RectangleF view)
    {
        return Math.Max((double)view.Width / frame.Request.RenderView.Width,
            (double)view.Height / frame.Request.RenderView.Height);
    }

    private static bool AcceptableUpscale(CadRenderResult frame, RectangleF view, double maximum)
    {
        if (frame == null)
            return false;
        double ratio = Upscale(frame, view);
        return ratio > 0 && !double.IsInfinity(ratio) && ratio <= maximum;
    }

    private CadRenderResult ChooseFrame(RectangleF view, Size size, RectangleF region,
        CadRenderResult exclude = null, double maxUpscale = double.PositiveInfinity)
    {
        CadRenderResult best = null;
        double score = 0;
        ConsiderFrame(detailFrame, exclude, view, size, region, ref best, ref score, maxUpscale);
        foreach (var frame in scaleHistory)
            ConsiderFrame(frame, exclude, view, size, region, ref best, ref score, maxUpscale);
        ConsiderFrame(overviewFrame, exclude, view, size, region, ref best, ref score, maxUpscale);
        return best;
    }

    private static void ConsiderFrame(CadRenderResult frame, CadRenderResult exclude, RectangleF view,
        Size size, RectangleF region, ref CadRenderResult best, ref double score,
        double maxUpscale = double.PositiveInfinity)
    {
        if (ReferenceEquals(frame, exclude) || !AcceptableUpscale(frame, view, maxUpscale))
            return;
        double candidate = FrameScore(frame, view, size, region);
        if (candidate > score)
        {
            best = frame;
            score = candidate;
        }
    }

    private CadRenderResult ChooseQualityFrame(Graphics g, RectangleF view, Size size)
    {
        // Blank margins outside drawing extents do not require detail.
        var visibleDrawing = RectangleF.Intersect(view,
            new RectangleF(0, 0, size.Width, size.Height));
        if (visibleDrawing.Width <= 0 || visibleDrawing.Height <= 0)
            return ChooseFrame(view, size, new RectangleF(0, 0, size.Width, size.Height));

        CadRenderResult best = null;
        double score = 0;
        void Consider(CadRenderResult candidate)
        {
            if (candidate == null ||
                Math.Abs(candidate.Request.DpiX - g.DpiX) >= 0.1f ||
                Math.Abs(candidate.Request.DpiY - g.DpiY) >= 0.1f)
                return;
            double sx = (double)view.Width / candidate.Request.RenderView.Width;
            double sy = (double)view.Height / candidate.Request.RenderView.Height;
            if (Math.Max(sx, sy) > MaxZoomUpscale)
                return;

            var covered = GetCoverage(candidate.Bitmap, candidate.Request, view, size);
            // Allow rounding noise at the raster boundary only.
            if (covered.Left > visibleDrawing.Left + 0.5f ||
                covered.Top > visibleDrawing.Top + 0.5f ||
                covered.Right < visibleDrawing.Right - 0.5f ||
                covered.Bottom < visibleDrawing.Bottom - 0.5f)
                return;
            ConsiderFrame(candidate, null, view, size, visibleDrawing, ref best, ref score);
        }

        Consider(detailFrame);
        foreach (var frame in scaleHistory)
            Consider(frame);
        Consider(overviewFrame);
        return best;
    }

    private CadRenderResult FindExactFrame(Graphics g, RectangleF view, Size size)
    {
        if (detailFrame != null && detailFrame.Request.Matches(view, size, g.DpiX, g.DpiY))
            return detailFrame;
        foreach (var frame in scaleHistory)
            if (frame.Request.Matches(view, size, g.DpiX, g.DpiY))
                return frame;
        if (overviewFrame != null && overviewFrame.Request.Matches(view, size, g.DpiX, g.DpiY))
            return overviewFrame;
        return null;
    }

    private void NoteCoarseSkip(CadRenderResult frame, RectangleF view, string role)
    {
        profile.Note(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "cache.pan_coarse_skipped role={0} seq={1} upscale={2:F3}",
            role, frame.Request.Sequence, Upscale(frame, view)));
    }

    private void FillRegion(Graphics g, RectangleF view, Size size, RectangleF region,
        CadRenderResult primary, double maxUpscale)
    {
        if (region.Width <= 0 || region.Height <= 0)
            return;
        var fill = ChooseFrame(view, size, region, primary);
        if (fill != null && !AcceptableUpscale(fill, view, maxUpscale))
        {
            NoteCoarseSkip(fill, view, "edge");
            fill = ChooseFrame(view, size, region, primary, maxUpscale);
        }
        if (fill == null)
            return;

        // A more detailed historical tile may only cover part of this strip.
        // Keep the overview below it to avoid newly exposed blank areas.
        if (overviewFrame != null && !ReferenceEquals(overviewFrame, fill) &&
            !ReferenceEquals(overviewFrame, primary) &&
            !GetCoverage(fill.Bitmap, fill.Request, view, size).Contains(region))
        {
            if (AcceptableUpscale(overviewFrame, view, maxUpscale))
                DrawTransformedFrame(g, overviewFrame.Bitmap, overviewFrame.Request, view, size, region);
            else
                NoteCoarseSkip(overviewFrame, view, "overview");
        }

        DrawTransformedFrame(g, fill.Bitmap, fill.Request, view, size, region);
        if (!ReferenceEquals(fill, overviewFrame) && !ReferenceEquals(fill, detailFrame))
            profile.Note("cache.history_fill seq=" + fill.Request.Sequence);
    }

    private void DrawNavigationFrame(Graphics g, RectangleF view)
    {
        var size = cadPictBox.ClientSize;
        if (size.Width <= 0 || size.Height <= 0 ||
            (long)size.Width * size.Height > MaxCachePixels ||
            view.Width <= 0 || view.Height <= 0 ||
            float.IsNaN(view.Width) || float.IsNaN(view.Height) ||
            float.IsInfinity(view.Width) || float.IsInfinity(view.Height) ||
            float.IsNaN(view.X) || float.IsNaN(view.Y) ||
            float.IsInfinity(view.X) || float.IsInfinity(view.Y))
            return;

        RequestOverview(g, view, size);

        var viewport = new RectangleF(0, 0, size.Width, size.Height);
        bool canHold = presentedFrame != null &&
            Math.Abs(presentedFrame.HorizontalResolution - g.DpiX) < 0.1f &&
            Math.Abs(presentedFrame.VerticalResolution - g.DpiY) < 0.1f;
        bool zoomingIn = canHold &&
            (view.Width > presentedView.Width * 1.00001 ||
             view.Height > presentedView.Height * 1.00001);
        bool zoomingOut = canHold &&
            (view.Width < presentedView.Width * 0.99999 ||
             view.Height < presentedView.Height * 0.99999);
        bool scaleChanged = zoomingIn || zoomingOut;

        // Also limit fallback on subsequent paints after releasing the drag.
        // Do not alter the V5.7 quality gate for a changed zoom camera.
        bool limitPanCache = isMouseDown || (canHold && !scaleChanged);
        double maxUpscale = limitPanCache ? MaxPanUpscale : double.PositiveInfinity;
        var exact = FindExactFrame(g, view, size);
        var primary = exact ?? ChooseFrame(view, size, viewport);
        if (exact == null && primary != null && !AcceptableUpscale(primary, view, maxUpscale))
        {
            NoteCoarseSkip(primary, view, "primary");
            primary = ChooseFrame(view, size, viewport, maxUpscale: maxUpscale);
        }
        bool reuseOverscan = CanReuseOverscan(primary, g, view, size);

        // A matching native-resolution frame is a valid final image.
        // Otherwise request the exact current camera as in V5.2.
        if (exact == null && !reuseOverscan &&
            (lastRequested == null || !lastRequested.Matches(view, size, g.DpiX, g.DpiY)))
        {
            int coalesceMs = lastWheelInput != 0 && Since(lastWheelInput) < 120 ? 45 : 0;
            lastRequested = new CadRenderRequest(++nextSequence, view, size, g.DpiX, g.DpiY,
                coalesceMs: coalesceMs);
            renderWorker.Request(lastRequested);
            profile.Note("async.request seq=" + lastRequested.Sequence + " coalesce_ms=" + coalesceMs);
        }

        if (reuseOverscan)
            profile.Note("cache.overscan_reuse");

        if (primary == null && (!limitPanCache ||
            (detailFrame == null && overviewFrame == null && scaleHistory.Count == 0)))
        {
            if (detailFrame == null && overviewFrame == null && scaleHistory.Count == 0)
            {
                using (var brush = new SolidBrush(IsDark ? Color.White : Color.Black))
                    g.DrawString(renderError == null ? "Rendering CAD preview..." : "CAD render failed: " + renderError,
                        SystemFonts.MessageBoxFont, brush, 12, 12);
            }
            return;
        }

        var start = Stopwatch.GetTimestamp();
        string zoomDirection = zoomingIn ? "in" : "out";

        // Both directions require sufficiently detailed coverage. Zooming
        // out can expose strips backed only by a much coarser overview.
        // Never hold a drag: pan remains responsive even if a zoom is pending.
        // Re-select quality on an unchanged camera too, so another Paint
        // cannot immediately undo a successful quality-gated presentation.
        if (!isMouseDown && exact == null &&
            (scaleChanged || (canHold && presentedView == view)))
        {
            var quality = ChooseQualityFrame(g, view, size);
            if (scaleChanged && quality == null && renderError == null)
            {
                // Repaint the old, already composed image, not a resampled
                // version at the new camera. Keep requesting the target above.
                g.DrawImageUnscaled(presentedFrame, 0, 0);
                if (!zoomHeld)
                {
                    zoomHeld = true;
                    profile.Note("cache.zoom_hold target " + DescribeView(view) +
                        " direction=" + zoomDirection);
                }
                profile.Record("draw.cache_held", start);
                return;
            }
            if (quality != null && AcceptableUpscale(quality, view, maxUpscale))
                primary = quality;
        }

        if (zoomHeld)
        {
            profile.Note("cache.zoom_release " + DescribeView(view) +
                " direction=" + (scaleChanged ? zoomDirection : "same") +
                " reason=" + (isMouseDown ? "pan" : renderError != null ? "render_error" : "camera_ready") +
                " error=" + (renderError ?? "none"));
            zoomHeld = false;
        }

        // Save exactly what is being shown, including all historical strips.
        // This is a separate viewport-sized buffer, not an engine render.
        // A scrollbar-induced size change may crop the held frame by a few
        // pixels; recreate the snapshot only when presenting a new camera.
        if (presentedFrame == null || presentedFrame.Size != size || !canHold)
        {
            ClearPresentedFrame();
            presentedFrame = new Bitmap(size.Width, size.Height,
                System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            presentedFrame.SetResolution(g.DpiX, g.DpiY);
        }

        using (var buffer = Graphics.FromImage(presentedFrame))
        {
            buffer.PageUnit = GraphicsUnit.Pixel;
            buffer.Clear(cadPictBox.BackColor);
            ComposeNavigationFrame(buffer, view, size, viewport, exact, primary, start, maxUpscale);
        }
        presentedView = view;
        g.DrawImageUnscaled(presentedFrame, 0, 0);
        profile.Record("draw.cache_present", start);
    }

    private void ComposeNavigationFrame(Graphics g, RectangleF view, Size size,
        RectangleF viewport, CadRenderResult exact, CadRenderResult primary, long start,
        double maxUpscale)
    {
        // The viewport was cleared to the drawing background before composing.
        // With no suitably detailed coverage, leave it empty until the worker
        // provides the requested region; never hold mouse-driven panning.
        if (primary == null)
        {
            profile.Note("cache.pan_uncovered");
            return;
        }

        bool fromHistory = !ReferenceEquals(primary, detailFrame) && !ReferenceEquals(primary, overviewFrame);
        if (fromHistory)
            profile.Note("cache.history_selected seq=" + primary.Request.Sequence);

        if (exact != null)
        {
            g.DrawImageUnscaled(exact.Bitmap, -exact.Request.Padding.X, -exact.Request.Padding.Y);
            profile.Record(fromHistory ? "draw.cache_history_exact" :
                ReferenceEquals(exact, overviewFrame) ? "draw.cache_overview_exact" : "draw.cache_exact", start);
            return;
        }

        var coverage = GetCoverage(primary.Bitmap, primary.Request, view, size);
        if (!coverage.Contains(viewport))
        {
            long fillStart = Stopwatch.GetTimestamp();
            FillRegion(g, view, size, RectangleF.FromLTRB(0, 0, size.Width, coverage.Top), primary, maxUpscale);
            FillRegion(g, view, size, RectangleF.FromLTRB(0, coverage.Bottom, size.Width, size.Height), primary, maxUpscale);
            FillRegion(g, view, size, RectangleF.FromLTRB(0, coverage.Top, coverage.Left, coverage.Bottom), primary, maxUpscale);
            FillRegion(g, view, size, RectangleF.FromLTRB(coverage.Right, coverage.Top, size.Width, coverage.Bottom), primary, maxUpscale);
            profile.Record("draw.cache_fill", fillStart);
        }

        DrawTransformedFrame(g, primary.Bitmap, primary.Request, view, size);
        profile.Record("draw.cache_transform", start);
    }

    private static RectangleF GetCoverage(Bitmap bitmap, CadRenderRequest request, RectangleF view, Size viewport)
    {
        var old = request.RenderView;
        double sx = (double)view.Width / old.Width;
        double sy = (double)view.Height / old.Height;
        double tx = view.X - old.X * sx;
        double ty = view.Y - old.Y * sy;
        if (sx <= 0 || sy <= 0 || double.IsNaN(sx) || double.IsNaN(sy) ||
            double.IsInfinity(sx) || double.IsInfinity(sy) ||
            double.IsNaN(tx) || double.IsNaN(ty) ||
            double.IsInfinity(tx) || double.IsInfinity(ty))
            return RectangleF.Empty;

        double left = Math.Max(0, tx);
        double top = Math.Max(0, ty);
        double right = Math.Min(viewport.Width, tx + bitmap.Width * sx);
        double bottom = Math.Min(viewport.Height, ty + bitmap.Height * sy);
        return right > left && bottom > top
            ? RectangleF.FromLTRB((float)left, (float)top, (float)right, (float)bottom)
            : RectangleF.Empty;
    }

    private void DrawTransformedFrame(Graphics g, Bitmap bitmap, CadRenderRequest request,
        RectangleF view, Size viewport, RectangleF? clip = null)
    {
        var destination = GetCoverage(bitmap, request, view, viewport);
        if (clip.HasValue)
            destination = RectangleF.Intersect(destination, clip.Value);
        if (destination.Width <= 0 || destination.Height <= 0)
            return;
        var old = request.RenderView;
        double sx = (double)view.Width / old.Width;
        double sy = (double)view.Height / old.Height;
        double tx = view.X - old.X * sx;
        double ty = view.Y - old.Y * sy;

        // A fractional screen translation need not resample every pixel.
        // Round only at native scale (at most half a pixel of displacement).
        if (Math.Abs(sx - 1) < 0.00001 && Math.Abs(sy - 1) < 0.00001)
        {
            if (clip.HasValue)
            {
                var clipState = g.Save();
                try
                {
                    g.SetClip(destination, CombineMode.Intersect);
                    g.DrawImageUnscaled(bitmap, (int)Math.Round(tx), (int)Math.Round(ty));
                }
                finally
                {
                    g.Restore(clipState);
                }
            }
            else
                g.DrawImageUnscaled(bitmap, (int)Math.Round(tx), (int)Math.Round(ty));
            return;
        }

        var source = RectangleF.FromLTRB(
            (float)((destination.Left - tx) / sx), (float)((destination.Top - ty) / sy),
            (float)((destination.Right - tx) / sx), (float)((destination.Bottom - ty) / sy));
        var state = g.Save();
        try
        {
            // Preserve edge contrast during enlargement; reducing an image
            // still uses interpolation to avoid dropping fine strokes.
            bool magnifying = Math.Max(sx, sy) > 1.10 && Math.Min(sx, sy) >= 1;
            g.InterpolationMode = magnifying
                ? InterpolationMode.NearestNeighbor
                : InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            if (magnifying)
                profile.Note("cache.interpolate_nearest");
            g.DrawImage(bitmap, destination, source, GraphicsUnit.Pixel);
        }
        finally
        {
            g.Restore(state);
        }
    }
}
