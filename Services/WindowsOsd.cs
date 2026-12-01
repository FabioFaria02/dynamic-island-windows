using System.Runtime.InteropServices;
using System.Text;

namespace DynamicIsland.Services;

/// <summary>
/// Windows' own volume / brightness pop-up. On Windows 10 it is a window of its own ("NativeHWNDHost" holding a
/// "DirectUIHWND"), made once, on the first volume key: minimising it keeps it from showing, restoring it brings it back
/// (the method of HideVolumeOSD). On Windows 11 the pop-up is part of the shell and cannot be hidden from outside.
/// </summary>
public static class WindowsOsd
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);

    public static bool Supported => Environment.OSVersion.Version.Build < 22000;

    /// <summary>The pop-up's window, or zero while Windows hasn't made it yet.</summary>
    private static IntPtr Find()
    {
        IntPtr host = IntPtr.Zero;
        while ((host = FindWindowEx(IntPtr.Zero, host, "NativeHWNDHost", "")) != IntPtr.Zero)
            if (FindWindowEx(host, IntPtr.Zero, "DirectUIHWND", "") != IntPtr.Zero) return host;
        return IntPtr.Zero;
    }

    /// <summary>Hide (true) or bring back (false). False when there is nothing to act on (yet, or on Windows 11).</summary>
    public static bool Set(bool hide)
    {
        if (!Supported) return false;
        var h = Find();
        if (h == IntPtr.Zero) return false;
        ShowWindow(h, hide ? 6 : 9);   // SW_MINIMIZE / SW_RESTORE
        return true;
    }
}
