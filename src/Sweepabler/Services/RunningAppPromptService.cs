using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ProperAppUpdater.Services;

public static class RunningAppPromptService
{
    private const uint YesNo = 0x00000004;
    private const uint WarningIcon = 0x00000030;
    private const uint DefaultButtonNo = 0x00000100;
    private const uint SetForeground = 0x00010000;
    private const uint Topmost = 0x00040000;
    private const int YesResult = 6;

    public static bool ConfirmClose(Window owner, string message, string title)
    {
        owner.Dispatcher.VerifyAccess();

        // A minimized owner can hide its owned dialogs. Restore it before asking.
        if (owner.WindowState == WindowState.Minimized)
        {
            owner.WindowState = WindowState.Normal;
        }

        owner.Activate();
        var ownerHandle = new WindowInteropHelper(owner).EnsureHandle();
        // Only the prompt stays on top. No is the default because the user may be
        // typing in another app when this foreground prompt appears.
        var result = MessageBoxW(ownerHandle, message, title,
            YesNo | WarningIcon | DefaultButtonNo | SetForeground | Topmost);
        if (result == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return result == YesResult;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr owner, string message, string title, uint type);
}
