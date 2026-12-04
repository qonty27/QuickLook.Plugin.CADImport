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

namespace QuickLook.Plugin.CADImport;

internal partial class CADImaging
{
    public void LoadFile(string fileName)
    {
        var loadStart = Stopwatch.GetTimestamp();
        profile.BeginLoad(fileName);
        renderPollTimer.Stop();
        renderWorker?.Dispose();
        renderWorker = null;
        navigationFrame?.Dispose();
        navigationFrame = null;
        lastRequested = null;
        renderError = null;
        imageScale = 1f;
        imageScalePrev = 1f;
        position = new PointF();
        cadPictBox.BackColor = IsDark ? Color.Black : Color.White;

        var worker = new CadRenderWorker(fileName, cadPictBox.BackColor);
        try
        {
            // Synchronous initialization for comparable loading times;
            // all engine operations belong to the worker thread.
            worker.WaitUntilLoaded();
            drawingWidth = worker.Width;
            drawingHeight = worker.Height;
            drawingIsRaster = worker.IsRaster;
            profile.Note("async.load.create ms=" + worker.CreateMs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
            profile.Note("async.load.read ms=" + worker.ReadMs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
            renderWorker = worker;
            Resize();
            SetPictureBoxPosition(position);
            profile.Record("load.total", loadStart);
            renderPollTimer.Start();
        }
        catch
        {
            renderWorker = null;
            worker.Dispose();
            throw;
        }
    }

    public void ResetScaling()
    {
        imageScale = 1f;
        imageScalePrev = 1f;
        LeftImagePosition = (cadPictBox.ClientRectangle.Width - visibleArea.Width) / 2f;
        TopImagePosition = (cadPictBox.ClientRectangle.Height - visibleArea.Height) / 2f;
        cadPictBox.Invalidate();
    }
}
