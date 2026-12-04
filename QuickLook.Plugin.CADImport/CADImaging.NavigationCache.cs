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

    private void OnRenderPoll(object sender, EventArgs e)
    {
        if (renderWorker == null || cadPictBox == null)
            return;

        var result = renderWorker.TakeResult();
        if (result == null)
            return;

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

        if (lastRequested == null || !lastRequested.Matches(view, size, g.DpiX, g.DpiY))
        {
            lastRequested = new CadRenderRequest(++nextSequence, view, size, g.DpiX, g.DpiY);
            renderWorker.Request(lastRequested);
            profile.Note("async.request seq=" + lastRequested.Sequence);
        }

        if (navigationFrame == null)
        {
            using (var brush = new SolidBrush(IsDark ? Color.White : Color.Black))
                g.DrawString(renderError == null ? "Rendering CAD preview..." : "CAD render failed: " + renderError,
                    SystemFonts.MessageBoxFont, brush, 12, 12);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        if (frameRequest.Matches(view, size, g.DpiX, g.DpiY))
        {
            g.DrawImageUnscaled(navigationFrame, 0, 0);
            profile.Record("draw.cache_exact", start);
            return;
        }

        DrawTransformedFrame(g, view, size);
        profile.Record("draw.cache_transform", start);
    }

    private void DrawTransformedFrame(Graphics g, RectangleF view, Size viewport)
    {
        var old = frameRequest.View;
        double sx = (double)view.Width / old.Width;
        double sy = (double)view.Height / old.Height;
        double tx = view.X - old.X * sx;
        double ty = view.Y - old.Y * sy;
        double left = Math.Max(0, tx);
        double top = Math.Max(0, ty);
        double right = Math.Min(viewport.Width, tx + navigationFrame.Width * sx);
        double bottom = Math.Min(viewport.Height, ty + navigationFrame.Height * sy);
        if (right <= left || bottom <= top)
            return;

        if (Math.Abs(sx - 1) < 0.00001 && Math.Abs(sy - 1) < 0.00001 &&
            Math.Abs(tx - Math.Round(tx)) < 0.001 && Math.Abs(ty - Math.Round(ty)) < 0.001)
        {
            g.DrawImageUnscaled(navigationFrame, (int)Math.Round(tx), (int)Math.Round(ty));
            return;
        }

        var destination = RectangleF.FromLTRB((float)left, (float)top, (float)right, (float)bottom);
        var source = RectangleF.FromLTRB(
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
    }
}
