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
using CADImport.FaceModule;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace QuickLook.Plugin.CADImport;

internal partial class CADImaging
{
    private CADPictureBox cadPictBox;
    private PointF positionPrev;
    private PointF position;
    private float imageScalePrev;
    private float imageScale;
    private SizeF visibleArea;
    private int currentXClickPosition;
    private int currentYClickPosition;
    private bool isMouseDown;
    private double drawingWidth;
    private double drawingHeight;
    private bool drawingIsRaster;

    private float LeftImagePosition
    {
        get => position.X;
        set => position.X = value;
    }

    private float TopImagePosition
    {
        get => position.Y;
        set => position.Y = value;
    }

    private RectangleF ImageRectangleF => new(LeftImagePosition, TopImagePosition, visibleArea.Width * imageScale, visibleArea.Height * imageScale);
    public bool IsLoaded => renderWorker != null;
    public bool IsDark { get; set; }
}

public class CADImagingEventArgs : EventArgs
{
    public enum EventType
    {
        None,
        Status,
        Cursor,
        RealPoint,
        OffsetPoint,
    }

    public EventType Type = default;

    public object[] Arguments = null;

    public string ScaleRatio
    {
        get
        {
            if (Type == EventType.Status && Arguments.Length > 0)
            {
                if (Arguments[0] is string)
                {
                    return $"{Arguments[0]}%";
                }
            }
            return string.Empty;
        }
    }

    public Cursor Cursor
    {
        get
        {
            if (Type == EventType.Cursor && Arguments.Length > 0 && Arguments[0] is Cursor)
            {
                return Arguments[0] as Cursor;
            }
            return Cursors.Default;
        }
    }

    public string RealPointString
    {
        get
        {
            if (Type == EventType.RealPoint && Arguments.Length >= 2)
            {
                if (Arguments[0] is string && Arguments[1] is string)
                {
                    return $"{Arguments[0]}, {Arguments[1]}";
                }
            }
            return string.Empty;
        }
    }

    public string OffsetPointString
    {
        get
        {
            if (Type == EventType.OffsetPoint && Arguments.Length >= 2)
            {
                if (Arguments[0] is string && Arguments[1] is string)
                {
                    return $"{Arguments[0]}, {Arguments[1]}";
                }
            }
            return string.Empty;
        }
    }

    public CADImagingEventArgs()
    {
        Type = default;
        Arguments = null;
    }

    public CADImagingEventArgs(object[] args)
    {
        Type = default;
        Arguments = args;
    }

    public CADImagingEventArgs(EventType type, object[] args)
    {
        Type = type;
        Arguments = args;
    }

    public static CADImagingEventArgs NewCursorUpdatedEventArgs(Cursor cursor)
    {
        return new CADImagingEventArgs(EventType.Cursor, [cursor]);
    }

    public static CADImagingEventArgs NewStatusUpdatedEventArgs(params object[] texts)
    {
        return new CADImagingEventArgs(EventType.Status, texts);
    }

    public static CADImagingEventArgs NewRealPointUpdatedEventArgs(DPoint point)
    {
        return new CADImagingEventArgs(EventType.RealPoint,
        [
            point.X.ToString("f2"),
            point.Y.ToString("f2")
        ]);
    }

    public static CADImagingEventArgs NewOffsetPointUpdatedEventArgs(DPoint realPoint, DPoint orgPoint)
    {
        return new CADImagingEventArgs(EventType.OffsetPoint,
        [
            (realPoint.X - orgPoint.X).ToString("f2"),
            (realPoint.Y - orgPoint.Y).ToString("f2")
        ]);
    }
}
