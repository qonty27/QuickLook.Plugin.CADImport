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
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace QuickLook.Plugin.CADImport;

internal partial class CADImaging
{
    private const long MaxCachePixels = 16L * 1024 * 1024;
    private readonly Timer renderPollTimer = new Timer { Interval = 16 };
    private CadRenderWorker renderWorker;
    private Bitmap navigationFrame;
    private CadRenderRequest frameRequest;
    private CadRenderRequest lastRequested;
    private long nextSequence;
    private string renderError;
    private CadRenderResult overviewFrame;
    private bool overviewRequested;

    private void OnRenderPoll(object sender, EventArgs e)
    {
        if (renderWorker == null || cadPictBox == null)
            return;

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
            navigationFrame?.Dispose();
            navigationFrame = result.Bitmap;
            frameRequest = result.Request;
            renderError = null;
        }
        else
        {
            renderError = result.Error;
        }
        cadPictBox.Invalidate();
    }

    private void ClearNavigationFrames()
    {
        navigationFrame?.Dispose();
        navigationFrame = null;
        frameRequest = null;
        overviewFrame?.Bitmap?.Dispose();
        overviewFrame = null;
        overviewRequested = false;
        lastRequested = null;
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

        if (lastRequested == null || !lastRequested.Matches(view, size, g.DpiX, g.DpiY))
        {
            lastRequested = new CadRenderRequest(++nextSequence, view, size, g.DpiX, g.DpiY);
            renderWorker.Request(lastRequested);
            profile.Note("async.request seq=" + lastRequested.Sequence);
        }

        if (navigationFrame == null && overviewFrame == null)
        {
            using (var brush = new SolidBrush(IsDark ? Color.White : Color.Black))
                g.DrawString(renderError == null ? "Rendering CAD preview..." : "CAD render failed: " + renderError,
                    SystemFonts.MessageBoxFont, brush, 12, 12);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        if (navigationFrame != null && frameRequest.Matches(view, size, g.DpiX, g.DpiY))
        {
            g.DrawImageUnscaled(navigationFrame, 0, 0);
            profile.Record("draw.cache_exact", start);
            return;
        }

        // An exact overview is particularly useful on a zoom reset.
        if (overviewFrame != null && overviewFrame.Request.Matches(view, size, g.DpiX, g.DpiY))
        {
            g.DrawImageUnscaled(overviewFrame.Bitmap, 0, 0);
            profile.Record("draw.cache_overview_exact", start);
            return;
        }

        var viewport = new RectangleF(0, 0, size.Width, size.Height);
        var coverage = navigationFrame == null ? RectangleF.Empty :
            GetCoverage(navigationFrame, frameRequest, view, size);

        // Draw the overview only if the detailed frame cannot cover the screen.
        // Overlay the newest detail last, retaining its native resolution.
        if (overviewFrame != null && !coverage.Contains(viewport))
        {
            long fillStart = Stopwatch.GetTimestamp();
            DrawTransformedFrame(g, overviewFrame.Bitmap, overviewFrame.Request, view, size);
            profile.Record("draw.cache_fill", fillStart);
        }

        if (navigationFrame != null)
            DrawTransformedFrame(g, navigationFrame, frameRequest, view, size);

        profile.Record("draw.cache_transform", start);
    }

    private static RectangleF GetCoverage(Bitmap bitmap, CadRenderRequest request, RectangleF view, Size viewport)
    {
        var old = request.View;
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

    private static void DrawTransformedFrame(Graphics g, Bitmap bitmap, CadRenderRequest request,
        RectangleF view, Size viewport)
    {
        var destination = GetCoverage(bitmap, request, view, viewport);
        if (destination.IsEmpty)
            return;
        var old = request.View;
        double sx = (double)view.Width / old.Width;
        double sy = (double)view.Height / old.Height;
        double tx = view.X - old.X * sx;
        double ty = view.Y - old.Y * sy;

        if (Math.Abs(sx - 1) < 0.00001 && Math.Abs(sy - 1) < 0.00001 &&
            Math.Abs(tx - Math.Round(tx)) < 0.001 && Math.Abs(ty - Math.Round(ty)) < 0.001)
        {
            g.DrawImageUnscaled(bitmap, (int)Math.Round(tx), (int)Math.Round(ty));
            return;
        }

        var source = RectangleF.FromLTRB(
            (float)((destination.Left - tx) / sx), (float)((destination.Top - ty) / sy),
            (float)((destination.Right - tx) / sx), (float)((destination.Bottom - ty) / sy));
        var state = g.Save();
        try
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(bitmap, destination, source, GraphicsUnit.Pixel);
        }
        finally
        {
            g.Restore(state);
        }
    }
}
