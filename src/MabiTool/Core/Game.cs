using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MabiTool.Core;

public readonly record struct GameWindow(IntPtr Handle, uint ProcessId);

public static partial class Game
{
    private const string WindowClass = "Mabinogi";
    private const string ProcessName = "Client";

    public static bool IsRunning => FindWindow() is not null;

    public static DateTime? StartTime
    {
        get
        {
            if (FindWindow() is not { } window) return null;
            try
            {
                using var process = Process.GetProcessById((int)window.ProcessId);
                return process.StartTime;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }
    }

    public static GameWindow? FindWindow()
    {
        var window = IntPtr.Zero;
        while ((window = FindWindowEx(IntPtr.Zero, window, WindowClass, null)) != IntPtr.Zero)
        {
            if (!IsWindowVisible(window)) continue;
            GetWindowThreadProcessId(window, out var pid);
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.ProcessName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase))
                    return new GameWindow(window, pid);
            }
            catch (ArgumentException) { } // 그 사이 종료됨
        }
        return null;
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
