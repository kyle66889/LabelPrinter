using Microsoft.Win32;

namespace LabelPrinter.Services;

/// <summary>
/// Finds a real Cainiao print component (菜鸟打印组件) on this PC: running processes, installed
/// programs (Uninstall keys) and auto-start entries. Used to decide whether 魔方 compat may take
/// ws://localhost:13528 by default — on a PC that still prints Cainiao waybills for other sites,
/// grabbing the port first at login would break those sites. Never throws.
/// </summary>
public static class CainiaoComponentDetector
{
    private static readonly string[] UninstallRoots =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    public static IReadOnlyCollection<string> Find()
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (MzlSelfCheckRules.IsCainiaoName(p.ProcessName))
                            found.Add(p.ProcessName + ".exe");
                    }
                    catch
                    {
                        // process exited while enumerating
                    }
                }
            }
        }
        catch
        {
            // process list unavailable
        }

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var root in UninstallRoots)
            {
                try
                {
                    using var key = hive.OpenSubKey(root);
                    if (key is null)
                        continue;
                    foreach (var sub in key.GetSubKeyNames())
                    {
                        using var app = key.OpenSubKey(sub);
                        if (app?.GetValue("DisplayName") is string name && MzlSelfCheckRules.IsCainiaoName(name))
                            found.Add(name);
                    }
                }
                catch
                {
                    // unreadable key: treat as nothing found
                }
            }

            try
            {
                using var run = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
                if (run is not null)
                {
                    foreach (var name in run.GetValueNames())
                    {
                        if (MzlSelfCheckRules.IsCainiaoName(name)
                            || MzlSelfCheckRules.IsCainiaoName(MzlSelfCheckRules.ExecutableFileName(run.GetValue(name) as string)))
                            found.Add(name);
                    }
                }
            }
            catch
            {
                // unreadable Run key
            }
        }

        return found;
    }
}
