using System.Diagnostics;
using Microsoft.Win32;

namespace MediaOrganizerNAS.Services;

/// <summary>
/// Gestisce l'avvio automatico dell'applicazione al login di Windows per l'utente corrente.
/// </summary>
public static class StartupManager
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "MediaOrganizerNAS";

    public static void SetStartWithWindows(bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
        if (key is null)
        {
            return;
        }

        if (enabled)
        {
            string? exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(AppValueName, $"\"{exePath}\" --tray");
            }
        }
        else
        {
            key.DeleteValue(AppValueName, throwOnMissingValue: false);
        }
    }
}
