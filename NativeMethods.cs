using System.Runtime.InteropServices;

namespace Play;

internal static class NativeMethods
{
    internal static readonly nint Bottom = 1;
    internal static readonly nint Topmost = -1;
    internal static readonly nint NotTopmost = -2;

    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    [DllImport("user32.dll")]
    internal static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    internal static extern nint MonitorFromWindow(nint window, uint flags);

    internal static bool TryFillMonitor(nint window, nint monitor, bool workArea)
    {
        if (!TryGetMonitor(monitor, out var info))
            return false;

        var bounds = workArea ? info.WorkArea : info.Monitor;
        return SetWindowPos(window, 0, bounds.Left, bounds.Top,
            bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, NoZOrder | NoActivate);
    }

    internal static void SetWindowLayer(nint window, nint layer) =>
        SetWindowPos(window, layer, 0, 0, 0, 0, NoSize | NoMove | NoActivate);

    internal static void KeepWindowAtBottom(nint windowPos)
    {
        var position = Marshal.PtrToStructure<WindowPosition>(windowPos);
        position.Flags |= NoActivate;
        if ((position.Flags & NoZOrder) == 0)
            position.InsertAfter = Bottom;
        Marshal.StructureToPtr(position, windowPos, false);
    }

    internal static void FitMaximizedWindow(nint window, nint minMaxInfo)
    {
        if (!TryGetMonitor(MonitorFromWindow(window, 2), out var monitor))
            return;

        var limits = Marshal.PtrToStructure<MinMaxInfo>(minMaxInfo);
        limits.MaxPosition = new ScreenPoint(monitor.WorkArea.Left - monitor.Monitor.Left,
            monitor.WorkArea.Top - monitor.Monitor.Top);
        limits.MaxSize = new ScreenPoint(monitor.WorkArea.Right - monitor.WorkArea.Left,
            monitor.WorkArea.Bottom - monitor.WorkArea.Top);
        Marshal.StructureToPtr(limits, minMaxInfo, false);
    }

    private static bool TryGetMonitor(nint monitor, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y,
        int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Window;
        public nint InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public ScreenPoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public ScreenRect Monitor;
        public ScreenRect WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
