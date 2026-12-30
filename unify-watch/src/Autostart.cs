// "Start with Windows" for the current user only, through the standard Run key (listed in Task Manager > Startup apps). No service, no admin rights.
using System;
using Microsoft.Win32;
namespace UnifyWatch;

static class Autostart {
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "UnifyWatch";
    static string Command => $"\"{Environment.ProcessPath}\"";
    /// True only if Windows would start this copy of the program.
    public static bool Enabled { get => IsOn(Name); set => Set(Name, value); }
    static bool IsOn(string name) { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return string.Equals(k?.GetValue(name) as string, Command, StringComparison.OrdinalIgnoreCase); }
    static void Set(string name, bool on) {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(name, Command); else k.DeleteValue(name, false);
        if (IsOn(name) != on) throw new InvalidOperationException("Windows did not keep the startup setting");
    }
    /// Turns a throwaway entry on and off, leaving the real one alone.
    public static bool SelfTest() { const string t = "UnifyWatch-selftest"; try { Set(t, true); bool on = IsOn(t); Set(t, false); return on && !IsOn(t); } finally { Set(t, false); } }
}
