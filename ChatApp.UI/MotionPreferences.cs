using System.Runtime.InteropServices;

namespace ChatApp.UI;

internal static class MotionPreferences
{
    private static long checkedAt = long.MinValue;
    private static bool allowed;

    public static bool Allowed
    {
        get
        {
            var now = Environment.TickCount64;
            if (checkedAt == long.MinValue || now - checkedAt >= 100)
            {
                allowed = ReadSystemPreference();
                checkedAt = now;
            }
            return allowed;
        }
    }

    private static bool ReadSystemPreference()
    {
        if (OperatingSystem.IsMacOS())
        {
            var workspace = SendPointer(GetClass("NSWorkspace"), RegisterSelector("sharedWorkspace"));
            return workspace != IntPtr.Zero && SendBool(workspace, RegisterSelector("accessibilityDisplayShouldReduceMotion")) == 0;
        }

        const uint getClientAreaAnimation = 0x1042;
        return OperatingSystem.IsWindows() &&
            SystemParametersInfoW(getClientAreaAnimation, 0, out var enabled, 0) && enabled != 0;
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterSelector(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendPointer(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern byte SendBool(IntPtr receiver, IntPtr selector);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint flags);
}
