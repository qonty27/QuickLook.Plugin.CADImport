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
using System.Globalization;
using System.IO;
using System.Text;

namespace QuickLook.Plugin.CADImport;

internal partial class CADImaging
{
    private readonly RenderProfile profile = new RenderProfile();
}

// Local experimental diagnostics. Keep disk I/O outside the paint loop.
internal sealed class RenderProfile
{
    private const int MaxLines = 30000;
    private readonly StringBuilder log = new StringBuilder();
    private readonly long sessionStart = Stopwatch.GetTimestamp();
    private long loadStart;
    private int lines;
    private int paints;
    private string navigation = "idle";
    private long lastNavigation;

    public void BeginLoad(string path)
    {
        loadStart = Stopwatch.GetTimestamp();
        paints = 0;
        navigation = "idle";
        lastNavigation = 0;
        long bytes = -1;
        string extension = "unknown";
        try
        {
            // Do not record project paths or drawing names.
            extension = Path.GetExtension(path);
            if (File.Exists(path))
                bytes = new FileInfo(path).Length;
        }
        catch (Exception)
        {
        }

        Note("build.variant=V5.8-pan-quality-edges mvid=" + typeof(CADImaging).Module.ModuleVersionId +
            " engine=" + typeof(global::CADImport.CADImage).Assembly.GetName().Version);
        Note("load.begin ext=" + extension + " bytes=" + bytes.ToString(CultureInfo.InvariantCulture));
    }

    public void Navigation(string kind)
    {
        navigation = kind;
        lastNavigation = Stopwatch.GetTimestamp();
        Note("input." + kind);
    }

    public void Record(string stage, long start)
    {
        Note(stage + " ms=" + Milliseconds(start).ToString("F3", CultureInfo.InvariantCulture));
    }

    public void RecordPaint(long start, bool dragging, float scale, Size viewport)
    {
        paints++;
        string mode = dragging ? "pan" :
            lastNavigation != 0 && Milliseconds(lastNavigation) < 1500 ? navigation : "idle";
        Note(string.Format(CultureInfo.InvariantCulture,
            "paint.total frame={0} mode={1} ms={2:F3} scale={3:F4} viewport={4}x{5}",
            paints, mode, Milliseconds(start), scale, viewport.Width, viewport.Height));
        if (paints == 1 && loadStart != 0)
            Record("load.to_first_paint", loadStart);
    }

    private static double Milliseconds(long start)
    {
        return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    }

    public void Note(string message)
    {
        if (lines >= MaxLines)
            return;

        log.Append(Milliseconds(sessionStart).ToString("F3", CultureInfo.InvariantCulture))
            .Append(" ms | ").AppendLine(message);
        lines++;
    }

    public void Flush()
    {
        if (log.Length == 0)
            return;

        try
        {
            var path = Path.Combine(Path.GetTempPath(), "QuickLook.CADImport.profiling.log");
            var header = Environment.NewLine + "=== session " +
                DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " UTC ===" + Environment.NewLine;
            File.AppendAllText(path, header + log.ToString() +
                (lines >= MaxLines ? "[sample limit reached]" + Environment.NewLine : ""), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("CADImport profiling log: " + ex);
        }

        log.Clear();
        lines = 0;
    }
}
