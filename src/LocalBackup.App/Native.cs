using System.Runtime.InteropServices;

namespace LocalBackup.App;

internal static partial class Native
{
    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [LibraryImport("kernel32")] private static partial uint SetThreadExecutionState(uint flags);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)] private static partial int RegisterApplicationRestart(string? arguments, uint flags);
    [LibraryImport("kernel32")] private static partial int GetCurrentPackageFullName(ref int length, nint name);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint hwnd, int index);
    [LibraryImport("user32", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    /// <summary>The window draws its own caption buttons; without this the system ones shine through.</summary>
    public static void HideSystemButtons(nint hwnd) => SetWindowLongPtr(hwnd, -16, GetWindowLongPtr(hwnd, -16) & ~0x80000);

    public static void StyleWindow(nint hwnd, bool dark)
    {
        int on = dark ? 1 : 0, round = 2;
        _ = DwmSetWindowAttribute(hwnd, 20, ref on, 4);
        _ = DwmSetWindowAttribute(hwnd, 33, ref round, 4);
    }

    /// <summary>Keeps the PC from falling asleep while files are copied. The screen may still turn off.</summary>
    public static void KeepAwake(bool on) => _ = SetThreadExecutionState(0x80000000 | (on ? 1u : 0u));

    /// <summary>Windows starts the app again after a crash or an update restart.</summary>
    public static void RestartAfterCrash(string arguments) => _ = RegisterApplicationRestart(arguments, 0);

    public static bool IsPackaged { get; } = CheckPackaged();
    private static bool CheckPackaged() { var n = 0; return GetCurrentPackageFullName(ref n, 0) != 15700; }

    private delegate nint WindowProc(nint hwnd, uint msg, nint w, nint l, nint id, nint data);
    [LibraryImport("comctl32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowSubclass(nint hwnd, nint proc, nint id, nint data);
    [LibraryImport("comctl32")] private static partial nint DefSubclassProc(nint hwnd, uint msg, nint w, nint l);
    [LibraryImport("user32")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumThreadWindows(uint thread, nint proc, nint data);
    [LibraryImport("kernel32")] private static partial uint GetCurrentThreadId();
    private delegate int EachWindow(nint hwnd, nint data);
    private static WindowProc? _proc;

    /// <summary>
    /// WPF ends the app as soon as Windows asks whether it may shut down. If another program then says no, the app would be gone
    /// and nothing backed up until the next sign-in. So answer for all windows of this thread and only act when it really happens.
    /// </summary>
    public static void OnSessionEnd(Action end)
    {
        _proc = (hwnd, msg, w, l, _, _) =>
        {
            const uint query = 0x11, happens = 0x16;
            if (msg == query) return 1;
            if (msg == happens) { if (w != 0) end(); return 0; }
            return DefSubclassProc(hwnd, msg, w, l);
        };
        var proc = Marshal.GetFunctionPointerForDelegate(_proc);
        EachWindow each = (hwnd, _) => { SetWindowSubclass(hwnd, proc, 1, 0); return 1; };
        EnumThreadWindows(GetCurrentThreadId(), Marshal.GetFunctionPointerForDelegate(each), 0);
        GC.KeepAlive(each);
    }

    public static void ToFront(nint hwnd) => SetForegroundWindow(hwnd);
}
