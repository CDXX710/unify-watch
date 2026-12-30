// Recognises the known UNIFY fault quickly and restarts UNIFY.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
namespace UnifyWatch;

/// The fault: output exactly zero AND one UNIFY thread spinning, both for a whole window. A muted mic has the zero but not the spin.
class SpinDetector {
    public const double Window = 1.0, MinCore = 0.8;
    double since = -1; Dictionary<int, double> start;
    public void Reset() { since = -1; start = null; }
    /// cpu returns total CPU milliseconds per thread; it is only called while the output is zero.
    public bool Add(double t, float peak, Func<Dictionary<int, double>> cpu, out string detail) {
        detail = null;
        if (peak != 0) { Reset(); return false; }
        if (since < 0) { start = cpu(); since = t; return false; }
        if (t - since < Window) return false;
        var now = cpu(); double s = t - since;
        var top = now.Where(x => start.ContainsKey(x.Key)).Select(x => (id: x.Key, core: (x.Value - start[x.Key]) / 1000 / s)).OrderByDescending(x => x.core).FirstOrDefault();
        since = t; start = now;
        if (top.core < MinCore) return false;
        detail = $"output zero for {s:0.0} s while thread {top.id} used {100 * top.core:0}% of a core"; Reset(); return true;
    }
}

/// Stops a restart loop when restarting does not help.
class RestartLimit {
    readonly Queue<double> times = new(); public const int Max = 3; public const double Per = 600;
    public bool Allow(double t) { while (times.Count > 0 && t - times.Peek() > Per) times.Dequeue(); if (times.Count >= Max) return false; times.Enqueue(t); return true; }
}

static class Restarter {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
    const uint WM_QUERYENDSESSION = 0x11, SMTO_ABORTIFHUNG = 2; const int WS_POPUP = unchecked((int)0x80000000);

    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
    /// UNIFY opens its window at every start. If it was in the tray before, close the window again, but only if UNIFY is set to go to the tray when closed.
    public static void BackToTray(int pid, Action<string> log) {
        string cfg = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "R\u00D8DE", "RODE UNIFY.settings");
        if (!System.IO.File.Exists(cfg) || !System.IO.File.ReadAllText(cfg).Contains("name=\"CloseAction\" val=\"2\"")) { log("UNIFY's window left open: its close button is not set to use the tray"); return; }
        var w = Windows(pid, true).FirstOrDefault(h => GetWindowTextLength(h) > 0); if (w == IntPtr.Zero) return;
        PostMessage(w, 0x10, IntPtr.Zero, IntPtr.Zero); Thread.Sleep(700);
        bool alive; try { using var p = Process.GetProcessById(pid); alive = !p.HasExited; } catch (ArgumentException) { alive = false; }
        if (!alive) throw new InvalidOperationException("UNIFY quit instead of going to the tray. Start it again yourself");
        log(IsWindowVisible(w) ? "UNIFY's window is still open" : "UNIFY is back in the tray");
    }
    static List<IntPtr> Windows(int pid, bool visibleOnly) {
        var r = new List<IntPtr>();
        EnumWindows((h, _) => { GetWindowThreadProcessId(h, out uint p); if (p != pid) return true; var c = new StringBuilder(128); GetClassName(h, c, 128);
            if (c.ToString().StartsWith("JUCE_") && (GetWindowLong(h, -16) & WS_POPUP) != 0 && (!visibleOnly || IsWindowVisible(h))) r.Add(h); return true; }, IntPtr.Zero);
        return r;
    }
    /// Closes UNIFY (politely, then by force) and starts it again. Returns the new process id. Throws if it cannot.
    public static int Run(Process p, Action<string> log, out bool shown) {
        string exe = p.MainModule.FileName; shown = Windows(p.Id, true).Count > 0; var sw = Stopwatch.StartNew(); bool quit = false;
        // The request Windows sends at sign-out. A plain window close would only hide UNIFY in the tray.
        var w = Windows(p.Id, false).FirstOrDefault();
        if (w != IntPtr.Zero) { bool answered = SendMessageTimeout(w, WM_QUERYENDSESSION, IntPtr.Zero, (IntPtr)1, SMTO_ABORTIFHUNG, 1500, out var res) != IntPtr.Zero;
            log($"Asked UNIFY to quit: answered={answered}, agreed={res != IntPtr.Zero}"); if (answered) quit = p.WaitForExit(2500); }
        if (!quit) { log("UNIFY did not quit by itself, forcing it to close"); p.Kill(); if (!p.WaitForExit(5000)) throw new InvalidOperationException("UNIFY could not be closed"); }
        log($"UNIFY closed {(quit ? "normally" : "by force")} in {sw.Elapsed.TotalSeconds:0.0} s");
        using var n = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(exe), WindowStyle = shown ? ProcessWindowStyle.Normal : ProcessWindowStyle.Minimized });
        if (n == null) throw new InvalidOperationException("UNIFY did not start");
        log($"UNIFY started again as pid {n.Id}{(shown ? "" : ", was in the tray")}"); return n.Id;
    }
}
