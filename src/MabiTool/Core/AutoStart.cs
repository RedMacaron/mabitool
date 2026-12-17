using Microsoft.Win32;

namespace MabiTool.Core;

public static class AutoStart
{
    public const string TraySwitch = "--tray";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MabiTool";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is not null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {TraySwitch}");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
