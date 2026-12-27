using System;
using System.Collections.Generic;

// Pure, platform-free helpers for high-DPI (PerMonitorV2) and multi-monitor placement.
// No Win32 calls here: callers resolve the real DPI and monitor rectangles and then use
// these functions, so the math stays testable on any machine.
// Not called by the app yet: only tests/UnitTests uses it. The Avalonia project's Shared\*.cs
// glob still compiles it into the app; the csc builds in build_setup.ps1 do not include it.
internal static class DisplayScale
{
    internal const int DpiBaseline = 96;
    internal const int DpiMinimum = 96;
    internal const int DpiMaximum = 480;

    internal static int ClampDpi(int dpi)
    {
        if (dpi < DpiMinimum) return DpiMinimum;
        if (dpi > DpiMaximum) return DpiMaximum;
        return dpi;
    }

    internal static double ScaleFactorForDpi(int dpi)
    {
        return (double)ClampDpi(dpi) / DpiBaseline;
    }

    internal static int LogicalToPhysical(int logicalPixels, int dpi)
    {
        double scaled = (double)logicalPixels * ScaleFactorForDpi(dpi);
        if (scaled >= int.MaxValue) return int.MaxValue;
        if (scaled <= int.MinValue) return int.MinValue;
        return (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
    }

    internal static int PhysicalToLogical(int physicalPixels, int dpi)
    {
        double scaled = (double)physicalPixels / ScaleFactorForDpi(dpi);
        if (scaled >= int.MaxValue) return int.MaxValue;
        if (scaled <= int.MinValue) return int.MinValue;
        return (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
    }

    internal struct Area
    {
        internal int X;
        internal int Y;
        internal int Width;
        internal int Height;

        internal Area(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }
    }

    // Moves a window top-left point so a window of the given size stays inside the work area.
    // A window larger than the area in one dimension is pinned to that edge of the area.
    internal static Area ClampWindow(Area window, Area area)
    {
        int width = Math.Max(0, window.Width);
        int height = Math.Max(0, window.Height);
        int x = window.X;
        int y = window.Y;

        if (width >= area.Width) x = area.X;
        else if (x < area.X) x = area.X;
        else if (x + width > area.X + area.Width) x = area.X + area.Width - width;

        if (height >= area.Height) y = area.Y;
        else if (y < area.Y) y = area.Y;
        else if (y + height > area.Y + area.Height) y = area.Y + area.Height - height;

        return new Area(x, y, width, height);
    }

    internal static long IntersectionArea(Area first, Area second)
    {
        int left = Math.Max(first.X, second.X);
        int top = Math.Max(first.Y, second.Y);
        int right = Math.Min(first.X + first.Width, second.X + second.Width);
        int bottom = Math.Min(first.Y + first.Height, second.Y + second.Height);
        int width = right - left;
        int height = bottom - top;
        if (width <= 0 || height <= 0) return 0;
        return (long)width * height;
    }

    // Returns the index of the monitor with the largest overlap with the window.
    // Ties and zero-overlap windows resolve to the primary monitor (index 0).
    internal static int BestMonitorIndex(Area window, IList<Area> monitors)
    {
        if (monitors == null || monitors.Count == 0) return -1;
        int best = 0;
        long bestArea = -1;
        for (int i = 0; i < monitors.Count; i++)
        {
            long overlap = IntersectionArea(window, monitors[i]);
            if (overlap > bestArea)
            {
                bestArea = overlap;
                best = i;
            }
        }
        return best;
    }
}
