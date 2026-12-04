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

using CADImport;
using CADImport.RasterImage;
using CADImport.FaceModule;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;

namespace QuickLook.Plugin.CADImport;

// Test-only worker. It never receives a WinForms control or screen Graphics.
internal sealed class CadRenderWorker : IDisposable
{
    private static readonly object EngineGate = new object();
    private readonly object gate = new object();
    private readonly string path;
    private readonly Color background;
    private readonly Thread thread;
    private bool loaded;
    private bool stopped;
    private Exception loadError;
    private CadRenderRequest pending;
    private long pendingSince;
    private CadRenderResult completed;
    private CadRenderRequest pendingOverview;
    private CadRenderResult completedOverview;

    public double Width { get; private set; }
    public double Height { get; private set; }
    public bool IsRaster { get; private set; }
    public double CreateMs { get; private set; }
    public double ReadMs { get; private set; }

    public CadRenderWorker(string path, Color background)
    {
        this.path = path;
        this.background = background;
        thread = new Thread(Run) { IsBackground = true, Name = "CADImport render experiment" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public void WaitUntilLoaded()
    {
        lock (gate)
        {
            while (!loaded)
                Monitor.Wait(gate);
            if (loadError != null)
                throw new InvalidOperationException("CADImport worker could not load drawing", loadError);
        }
    }

    public void Request(CadRenderRequest request)
    {
        lock (gate)
        {
            if (stopped)
                return;
            if (request.IsOverview)
                pendingOverview = request;
            else
            {
                if (pending == null)
                    pendingSince = Stopwatch.GetTimestamp();
                pending = request;
            }
            Monitor.PulseAll(gate);
        }
    }

    public CadRenderResult TakeResult()
    {
        lock (gate)
        {
            var result = completed;
            completed = null;
            return result;
        }
    }

    public CadRenderResult TakeOverviewResult()
    {
        lock (gate)
        {
            var result = completedOverview;
            completedOverview = null;
            return result;
        }
    }

    public void Dispose()
    {
        // Do not wait for an in-flight native call on the UI thread.
        lock (gate)
        {
            stopped = true;
            pending = null;
            pendingOverview = null;
            completed?.Bitmap?.Dispose();
            completedOverview?.Bitmap?.Dispose();
            completed = null;
            completedOverview = null;
            Monitor.PulseAll(gate);
        }
    }

    private void Run()
    {
        CADImage image = null;
        try
        {
            lock (EngineGate)
            {
                var start = Stopwatch.GetTimestamp();
                image = CADImage.CreateImageByExtension(path);
                CreateMs = Elapsed(start);
                start = Stopwatch.GetTimestamp();
                if (CADConst.IsWebPath(path))
                    image.LoadFromWeb(path);
                else
                    image.LoadFromFile(path);
                ReadMs = Elapsed(start);

                var foreground = background == Color.White ? Color.Black : Color.White;
                image.IsShowLineWeight = false;
                image.Painter.Settings.DefaultColor = foreground.ToArgb();
                image.Painter.Settings.BackgroundColor = background.ToArgb();
                image.DefaultColor = foreground;
                image.BackgroundColor = background;
                image.DrawMode = CADDrawMode.Normal;
                image.TextVisible = true;
                CADImage.LastLoadedFilePath = path;
                Width = image.AbsWidth;
                Height = image.AbsHeight;
                IsRaster = image is CADRasterImage;
            }
            lock (gate)
            {
                loaded = true;
                Monitor.PulseAll(gate);
            }

            while (true)
            {
                CadRenderRequest request;
                lock (gate)
                {
                    while (!stopped && pending == null && pendingOverview == null)
                        Monitor.Wait(gate);
                    if (stopped)
                        break;
                    // One non-coalesced overview request per drawing; all
                    // subsequent detail requests use the original latest slot.
                    if (pendingOverview != null)
                    {
                        request = pendingOverview;
                        pendingOverview = null;
                    }
                    else
                    {
                        // Give a rapid sequence of wheel requests time to
                        // coalesce, but never postpone a queued render forever.
                        double delay = Math.Min(pending.CoalesceMs - Elapsed(pending.Created),
                            120 - Elapsed(pendingSince));
                        if (delay > 0)
                        {
                            Monitor.Wait(gate, Math.Max(1, (int)Math.Ceiling(delay)));
                            continue;
                        }

                        request = pending;
                        pending = null;
                    }
                }

                var result = Render(image, request);
                lock (gate)
                {
                    if (stopped)
                    {
                        result.Bitmap?.Dispose();
                        break;
                    }
                    if (request.IsOverview)
                    {
                        completedOverview?.Bitmap?.Dispose();
                        completedOverview = result;
                    }
                    else
                    {
                        completed?.Bitmap?.Dispose();
                        completed = result;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                loadError = ex;
                loaded = true;
                Monitor.PulseAll(gate);
            }
            Debug.WriteLine(ex);
        }
        finally
        {
            try
            {
                lock (EngineGate)
                    image?.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }
    }

    private CadRenderResult Render(CADImage image, CadRenderRequest request)
    {
        var wait = Elapsed(request.Created);
        long start = Stopwatch.GetTimestamp();
        Bitmap bitmap = null;
        try
        {
            bitmap = new Bitmap(request.BufferSize.Width, request.BufferSize.Height, PixelFormat.Format32bppRgb);
            bitmap.SetResolution(request.DpiX, request.DpiY);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.PageUnit = GraphicsUnit.Pixel;
                graphics.Clear(background);
                lock (EngineGate)
                    image.Draw(graphics, request.RenderView);
            }
            return new CadRenderResult(request, bitmap, Elapsed(start), wait, null);
        }
        catch (Exception ex)
        {
            bitmap?.Dispose();
            return new CadRenderResult(request, null, Elapsed(start), wait, ex.GetType().Name);
        }
    }

    private static double Elapsed(long start)
    {
        return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    }
}

internal sealed class CadRenderRequest
{
    public long Sequence { get; }
    public RectangleF View { get; }
    public Size Size { get; }
    public float DpiX { get; }
    public float DpiY { get; }
    public bool IsOverview { get; }
    public int CoalesceMs { get; }
    public Point Padding { get; }
    public Size BufferSize { get; }
    public RectangleF RenderView { get; }
    public long Created { get; } = Stopwatch.GetTimestamp();

    public CadRenderRequest(long sequence, RectangleF view, Size size, float dpiX, float dpiY,
        bool isOverview = false, int coalesceMs = 0)
    {
        Sequence = sequence;
        View = view;
        Size = size;
        DpiX = dpiX;
        DpiY = dpiY;
        IsOverview = isOverview;
        CoalesceMs = coalesceMs;

        // Increase the surface, not the drawing scale. Coordinates of the
        // original viewport are translated by the padding in the bitmap.
        int padX = isOverview ? 0 : size.Width / 4;
        int padY = isOverview ? 0 : size.Height / 4;
        if ((long)(size.Width + 2 * padX) * (size.Height + 2 * padY) > 16L * 1024 * 1024)
        {
            padX = 0;
            padY = 0;
        }
        Padding = new Point(padX, padY);
        BufferSize = new Size(size.Width + 2 * padX, size.Height + 2 * padY);
        RenderView = new RectangleF(view.X + padX, view.Y + padY, view.Width, view.Height);
    }

    public bool Matches(RectangleF view, Size size, float dpiX, float dpiY)
    {
        return View == view && Size == size && Math.Abs(DpiX - dpiX) < 0.1f && Math.Abs(DpiY - dpiY) < 0.1f;
    }
}

internal sealed class CadRenderResult
{
    public CadRenderRequest Request { get; }
    public Bitmap Bitmap { get; }
    public double RenderMs { get; }
    public double WaitMs { get; }
    public string Error { get; }

    public CadRenderResult(CadRenderRequest request, Bitmap bitmap, double renderMs, double waitMs, string error)
    {
        Request = request;
        Bitmap = bitmap;
        RenderMs = renderMs;
        WaitMs = waitMs;
        Error = error;
    }
}
