// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;

namespace Fernlight;

/// <summary>Starting with Windows, in the tray. Windows keeps this setting, so it isn't in settings.json.</summary>
static class Startup
{
    public const string TrayArgument = "--tray";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";  // Task Manager's switch
    const string Name = "Fernlight";

    static string Command => $"\"{Environment.ProcessPath}\" {TrayArgument}";

    public static bool On
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Run);
            using var approved = Registry.CurrentUser.OpenSubKey(Approved);
            bool blocked = approved?.GetValue(Name) is byte[] { Length: > 0 } state && (state[0] & 1) != 0;
            return !blocked && string.Equals(run?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(Run);
            if (!value)
            {
                run.DeleteValue(Name, throwOnMissingValue: false);
                return;
            }
            run.SetValue(Name, Command);
            using var approved = Registry.CurrentUser.OpenSubKey(Approved, writable: true);
            approved?.DeleteValue(Name, throwOnMissingValue: false);
        }
    }
}
