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
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace QuickLook.Plugin.CADImport;

internal partial class CADImaging
{
    // Overscan cache; all engine calls remain on the UI thread.
    private const long MaxNavigationCachePixels = 16L * 1024 * 1024;
    private readonly Timer navigationRefreshTimer = new Timer { Interval = 180 };
    private Bitmap navigationFrame;
    private RectangleF navigationFrameView;
    private bool navigationCacheDisabled;
    private bool overscanDisabled;
    private bool navigationRefreshPending;
    private Size navigationViewport;
    private Point navigationPadding;
    private long lastCacheRefresh;

    private void RequestNavigationRefresh()
    {
        if (navigationCacheDisabled || navigationFrame == null)
            return;

        navigationRefreshTimer.Stop();
        navigationRefreshTimer.Start();
    }

    private void OnNavigationRefresh(object sender, EventArgs e)
    {
        navigationRefreshTimer.Stop();
        navigationRefreshPending = true;
        cadPictBox?.Invalidate();
    }

    private void ClearNavigationFrame()
    {
        navigationFrame?.Dispose();
        navigationFrame = null;
        navigationRefreshPending = false;
    }

    private void DrawNavigationFrame(Graphics g, RectangleF view)
    {
        Size size = cadPictBox.ClientSize;

        if (navigationCacheDisabled || size.Width <= 0 || size.Height <= 0 ||
            (long)size.Width * size.Height > MaxNavigationCachePixels ||
            view.Width <= 0 || view.Height <= 0 ||
            float.IsInfinity(view.Width) || float.IsInfinity(view.Height) ||
            float.IsNaN(view.Width) || float.IsNaN(view.Height))
        {
            ClearNavigationFrame();
            DrawEngine(g, view);
            return;
        }

        try
        {
            if (navigationFrame != null)
            {
                bool exact = navigationFrameView == view &&
                    navigationViewport == size &&
                    Math.Abs(navigationFrame.HorizontalResolution - g.DpiX) < 0.1f &&
                    Math.Abs(navigationFrame.VerticalResolution - g.DpiY) < 0.1f;

                if (exact)
                {
                    var start = Stopwatch.GetTimestamp();
                    navigationRefreshPending = false;
                    g.DrawImageUnscaled(navigationFrame, -navigationPadding.X, -navigationPadding.Y);
                    profile.Record("draw.cache_exact", start);
                    return;
                }

                if (!navigationRefreshPending && (isMouseDown || navigationRefreshTimer.Enabled))
                {
                    var start = Stopwatch.GetTimestamp();
                    if (TryDrawTransformedFrame(g, view, size))
                    {
                        profile.Record("draw.cache_transform", start);
                        return;
                    }
                }
            }

            var fullStart = Stopwatch.GetTimestamp();
            // A 2x bitmap gives half a viewport of margin in each direction.
            // Bound memory independently of the drawing extents and current zoom.
            var padding = !overscanDisabled && 4L * size.Width * size.Height <= MaxNavigationCachePixels
                ? new Point(size.Width / 2, size.Height / 2)
                : Point.Empty;

            Bitmap next;
            try
            {
                next = RenderCacheBitmap(g, view, size, padding);
            }
            catch (Exception ex) when (padding != Point.Empty)
            {
                profile.Note("cache.overscan_disabled " + ex.GetType().Name);
                overscanDisabled = true;
                padding = Point.Empty;
                next = RenderCacheBitmap(g, view, size, padding);
            }

            try
            {
                g.DrawImageUnscaled(next, -padding.X, -padding.Y);
                ClearNavigationFrame();
                navigationFrame = next;
                navigationFrameView = view;
                navigationViewport = size;
                navigationPadding = padding;
                lastCacheRefresh = Stopwatch.GetTimestamp();
                next = null;
            }
            finally
            {
                next?.Dispose();
            }
            profile.Note("cache.size width=" + navigationFrame.Width + " height=" + navigationFrame.Height +
                " pad_x=" + padding.X + " pad_y=" + padding.Y);
            profile.Record("draw.cache_refresh", fullStart);
        }
        catch (Exception ex)
        {
            // Some CAD formats or engine versions may reject off-screen rendering.
            // Fall back to the original path for the rest of this preview.
            profile.Note("cache.disabled " + ex.GetType().Name);
            navigationCacheDisabled = true;
            navigationRefreshTimer.Stop();
            ClearNavigationFrame();
            DrawEngine(g, view);
        }
    }

    private Bitmap RenderCacheBitmap(Graphics screen, RectangleF view, Size size, Point padding)
    {
        var bitmap = new Bitmap(size.Width + 2 * padding.X, size.Height + 2 * padding.Y, PixelFormat.Format32bppRgb);
        try
        {
            bitmap.SetResolution(screen.DpiX, screen.DpiY);
            using (Graphics buffer = Graphics.FromImage(bitmap))
            {
                buffer.PageUnit = GraphicsUnit.Pixel;
                buffer.Clear(cadPictBox.BackColor);
                var shifted = view;
                shifted.Offset(padding.X, padding.Y);
                DrawEngine(buffer, shifted, padding != Point.Empty);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private void DrawEngine(Graphics graphics, RectangleF view, bool overscan = false)
    {
        var drawStart = Stopwatch.GetTimestamp();
        try
        {
            if (overscan)
                cadImage.Draw(graphics, view);
            else
                cadImage.Draw(graphics, view, cadPictBox);
        }
        finally
        {
            profile.Record("draw.engine", drawStart);
        }
    }

    private bool TryDrawTransformedFrame(Graphics g, RectangleF view, Size viewport)
    {
        double sx = (double)view.Width / navigationFrameView.Width;
        double sy = (double)view.Height / navigationFrameView.Height;
        double tx = view.X - (navigationFrameView.X + navigationPadding.X) * sx;
        double ty = view.Y - (navigationFrameView.Y + navigationPadding.Y) * sy;
        if (sx <= 0 || sy <= 0 ||
            double.IsNaN(sx) || double.IsNaN(sy) ||
            double.IsInfinity(sx) || double.IsInfinity(sy) ||
            double.IsNaN(tx) || double.IsNaN(ty) ||
            double.IsInfinity(tx) || double.IsInfinity(ty))
            return false;

        // Only draw the part intersecting the viewport. A zoom-out or a large
        // pan may temporarily expose an area not present in the cached frame.
        double left = Math.Max(0, tx);
        double top = Math.Max(0, ty);
        double right = Math.Min(viewport.Width, tx + navigationFrame.Width * sx);
        double bottom = Math.Min(viewport.Height, ty + navigationFrame.Height * sy);

        // Recenter only after substantial loss of coverage during a long drag.
        // Throttle synchronous engine calls so small moves stay responsive.
        double covered = Math.Max(0, right - left) * Math.Max(0, bottom - top);
        double sinceRefresh = (Stopwatch.GetTimestamp() - lastCacheRefresh) * 1000.0 / Stopwatch.Frequency;
        if (isMouseDown && covered < 0.75 * viewport.Width * viewport.Height && sinceRefresh >= 750)
        {
            profile.Note("cache.edge_refresh");
            return false;
        }

        using (var background = new SolidBrush(cadPictBox.BackColor))
            g.FillRectangle(background, 0, 0, viewport.Width, viewport.Height);

        if (right <= left || bottom <= top)
            return true;

        if (Math.Abs(sx - 1) < 0.00001 && Math.Abs(sy - 1) < 0.00001 &&
            Math.Abs(tx - Math.Round(tx)) < 0.001 && Math.Abs(ty - Math.Round(ty)) < 0.001)
        {
            g.DrawImageUnscaled(navigationFrame, (int)Math.Round(tx), (int)Math.Round(ty));
            return true;
        }

        RectangleF destination = RectangleF.FromLTRB((float)left, (float)top, (float)right, (float)bottom);
        RectangleF source = RectangleF.FromLTRB(
            (float)((left - tx) / sx), (float)((top - ty) / sy),
            (float)((right - tx) / sx), (float)((bottom - ty) / sy));

        var state = g.Save();
        try
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(navigationFrame, destination, source, GraphicsUnit.Pixel);
        }
        finally
        {
            g.Restore(state);
        }
        return true;
    }
}
