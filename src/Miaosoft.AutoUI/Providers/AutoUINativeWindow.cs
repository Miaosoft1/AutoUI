using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Miaosoft.AutoUI.Providers;

internal sealed record AutoUIWindowIdentity(nint Handle, int ProcessId, long Started)
{
    public void Verify()
    {
        if (!AutoUINativeWindow.IsWindow(Handle)) throw new AutoUIFailure(FailureKind.Unavailable, "Window closed.");
        AutoUINativeWindow.GetWindowThreadProcessId(Handle, out var pid);
        if (pid != ProcessId) throw new AutoUIFailure(FailureKind.Unavailable, "Window identity changed.");
        try
        {
            using var process = Process.GetProcessById(ProcessId);
            if (process.StartTime.ToUniversalTime().Ticks != Started)
                throw new AutoUIFailure(FailureKind.Unavailable, "Process identity changed.");
        }
        catch (ArgumentException) { throw new AutoUIFailure(FailureKind.Unavailable, "Process exited."); }
        catch (Win32Exception) { throw new AutoUIFailure(FailureKind.Unavailable, "Cannot verify process identity; check integrity level."); }
    }
}

internal static class AutoUINativeWindow
{
    internal delegate bool EnumProc(nint hwnd, nint param);
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumProc callback, nint param);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(nint context);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] private struct Mouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData
    {
        [FieldOffset(0)] public Mouse Mouse;
        [FieldOffset(0)] public Keyboard Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }

    internal static string Title(nint hwnd) { var s = new StringBuilder(1024); GetWindowText(hwnd, s, s.Capacity); return s.ToString(); }
    internal static string Class(nint hwnd) { var s = new StringBuilder(256); GetClassName(hwnd, s, s.Capacity); return s.ToString(); }
    internal static Rectangle Bounds(nint hwnd) => GetWindowRect(hwnd, out var r)
        ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)
        : throw new AutoUIFailure(FailureKind.Unavailable, "Cannot read window bounds.");
    internal static IReadOnlyList<AutoUIWindowIdentity> Find(AutoUISelector selector)
    {
        var found = new List<AutoUIWindowIdentity>();
        EnumWindows((hwnd, _) =>
        {
            if (selector.ClassName is { } cls && Class(hwnd) != cls) return true;
            if (selector.Name is { } name && !selector.Matches(Title(hwnd), name)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (selector.ProcessId is { } expectedPid && pid != expectedPid) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (selector.Process is { } expected && !process.ProcessName.Equals(expected, StringComparison.OrdinalIgnoreCase)) return true;
                found.Add(new(hwnd, (int)pid, process.StartTime.ToUniversalTime().Ticks));
            }
            catch (ArgumentException) { /* A window can disappear while enumerating. */ }
            catch (Win32Exception) { /* Inaccessible processes cannot establish a trusted identity. */ }
            return true;
        }, 0);
        return found;
    }
    internal static void Show(AutoUIWindowIdentity window)
    {
        window.Verify();
        if (GetForegroundWindow() == window.Handle && IsWindowVisible(window.Handle) && !IsIconic(window.Handle)) return;
        ShowWindow(window.Handle, IsIconic(window.Handle) ? 9 : 5);
        SetForegroundWindow(window.Handle);
        window.Verify();
        if (GetForegroundWindow() != window.Handle || IsIconic(window.Handle) || !IsWindowVisible(window.Handle))
            throw new AutoUIFailure(FailureKind.NotForeground, "Windows did not grant foreground activation.");
    }
    internal static void RequireForeground(AutoUIWindowIdentity window)
    {
        window.Verify();
        if (GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) != 2)
            throw new AutoUIFailure(FailureKind.Unavailable, "Physical UI access requires a PerMonitorV2 DPI-aware host.");
        if (GetForegroundWindow() != window.Handle || !IsWindowVisible(window.Handle) || IsIconic(window.Handle))
            throw new AutoUIFailure(FailureKind.NotForeground, "Call ShowIfNotShowing explicitly before physical UI access.");
    }
    internal static void RequireVisibleRegion(AutoUIWindowIdentity window, Rectangle region)
    {
        RequireForeground(window);
        var screen = new Rectangle(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
        if (!screen.Contains(region)) throw new AutoUIFailure(FailureKind.Unavailable, "Capture region is outside the virtual screen.");
        for (var above = GetWindow(window.Handle, 3); above != 0; above = GetWindow(above, 3))
        {
            if (!IsWindowVisible(above) || IsIconic(above)) continue;
            if (DwmGetWindowAttribute(above, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if (GetWindowRect(above, out var rect) && Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom).IntersectsWith(region))
                throw new AutoUIFailure(FailureKind.Unavailable, "Capture region is overlapped by another window; bind the dialog separately.");
        }
    }
    internal static void VerifyPoint(AutoUIWindowIdentity window, Rectangle expected, System.Drawing.Point point)
    {
        RequireForeground(window);
        if (Bounds(window.Handle) != expected || !expected.Contains(point))
            throw new AutoUIFailure(FailureKind.Unavailable, "Window geometry changed or point is outside it.");
        var hit = GetAncestor(WindowFromPoint(new() { X = point.X, Y = point.Y }), 2);
        if (hit != window.Handle) throw new AutoUIFailure(FailureKind.Unavailable, "Target point is occluded.");
    }
    internal static void Move(AutoUIWindowIdentity window, Rectangle bounds, System.Drawing.Point point, bool click, AutoUIOperationContext context)
    {
        context.ThrowIfCancellationRequested();
        VerifyPoint(window, bounds, point);
        var left = GetSystemMetrics(76); var top = GetSystemMetrics(77);
        var width = GetSystemMetrics(78); var height = GetSystemMetrics(79);
        if (width <= 1 || height <= 1) throw new AutoUIFailure(FailureKind.Unavailable, "Interactive desktop is unavailable.");
        var move = new Input { Type = 0, Data = new() { Mouse = new()
        {
            X = (int)Math.Round((point.X - left) * 65535.0 / (width - 1)),
            Y = (int)Math.Round((point.Y - top) * 65535.0 / (height - 1)), Flags = 0xC001
        } } };
        Send([move]);
        context.ThrowIfCancellationRequested();
        VerifyPoint(window, bounds, point);
        if (click) Send([new() { Data = new() { Mouse = new() { Flags = 2 } } }, new() { Data = new() { Mouse = new() { Flags = 4 } } }]);
    }
    internal static void Type(AutoUIWindowIdentity window, string text, bool replace, AutoUIOperationContext context)
    {
        if (replace) Key(window, "CTRL+A", context);
        foreach (var ch in text)
        {
            context.ThrowIfCancellationRequested();
            RequireForeground(window);
            Send([new() { Type = 1, Data = new() { Keyboard = new() { Scan = ch, Flags = 4 } } },
                  new() { Type = 1, Data = new() { Keyboard = new() { Scan = ch, Flags = 6 } } }]);
        }
    }
    internal static void Key(AutoUIWindowIdentity window, string key, AutoUIOperationContext context)
    {
        context.ThrowIfCancellationRequested();
        RequireForeground(window);
        ushort[] keys = key.ToUpperInvariant() switch
        {
            "ENTER" => [13], "ESCAPE" => [27], "TAB" => [9], "SPACE" => [32],
            "CTRL+A" => [17, 65], "BACKSPACE" => [8],
            _ => throw new ArgumentException("Supported physical keys: Enter, Escape, Tab, Space, Ctrl+A, Backspace.")
        };
        Send(keys.Select(k => new Input { Type = 1, Data = new() { Keyboard = new() { Key = k } } })
            .Concat(keys.Reverse().Select(k => new Input { Type = 1, Data = new() { Keyboard = new() { Key = k, Flags = 2 } } })).ToArray());
    }
    private static void Send(Input[] input)
    {
        if (SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) != input.Length)
            throw new AutoUIFailure(FailureKind.Failed, "Input injection failed or was blocked by integrity level.");
    }
}
