// UnifyWatch: records what surrounds a RODE UNIFY microphone stall. Local only. Never saves audio, only levels.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
namespace UnifyWatch;

static class Program {
    [STAThread] static int Main(string[] a) {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string logs = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "logs"));
        if (a.Length > 1 && a[0] == "--selftest") return SelfTest.Run(a[1]);
        // --autostart on|off: changes the "Start with Windows" setting and exits. Exit code 0 means it was changed.
        if (a.Length > 1 && a[0] == "--autostart") { if (a[1] != "on" && a[1] != "off") return 2; try { Autostart.Enabled = a[1] == "on"; return 0; } catch (Exception) { return 1; } }
        // --simulate <folder>: feeds fake silence from second 5 to 28 through the real pipeline, then exits.
        bool sim = a.Length > 1 && a[0] == "--simulate"; if (sim) { logs = Path.GetFullPath(a[1]); Snapshot.SkipDump = true; }
        using var one = new Mutex(true, "UnifyWatch-single-instance", out bool first);
        if (!first) { MessageBox.Show("UNIFY Watch is already running. Look for its icon near the clock.", "UNIFY Watch"); return 1; }
        Application.EnableVisualStyles();
        Application.Run(new Tray(logs, sim, a.Length > 0 && a[0] == "--restart")); // --restart: restart UNIFY once, then keep watching
        return 0;
    }
}

/// Decides from output levels alone whether UNIFY has stalled. A healthy output always carries a changing noise floor.
class StallDetector {
    readonly double stallSec, recoverSec; float last = -1; double flatSince = -1, liveSince = -1;
    public bool Stalled { get; private set; }
    public StallDetector(double stall = 15, double recover = 3) { stallSec = stall; recoverSec = recover; }
    public void MarkStalled() { Stalled = true; liveSince = -1; }
    public void Reset() { last = -1; flatSince = liveSince = -1; Stalled = false; }
    /// Returns +1 when a stall begins, -1 when it ends, else 0.
    public int Add(double t, float peak) {
        bool flat = peak == 0 || peak == last; last = peak;
        if (flat) { liveSince = -1; if (flatSince < 0) flatSince = t; if (!Stalled && t - flatSince >= stallSec) { Stalled = true; return 1; } }
        else { flatSince = -1; if (liveSince < 0) liveSince = t; if (Stalled && t - liveSince >= recoverSec) { Stalled = false; return -1; } }
        return 0;
    }
}

class Log {
    readonly object gate = new(); readonly string dir; readonly Queue<string> recent = new();
    public Log(string d) { dir = d; Directory.CreateDirectory(d);
        foreach (var f in Directory.GetFiles(d, "events-*.log").Concat(Directory.GetFiles(d, "levels-*.csv"))) if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-60)) File.Delete(f); }
    public void Event(string s) { var l = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {s}";
        lock (gate) { recent.Enqueue(l); if (recent.Count > 400) recent.Dequeue(); Append($"events-{DateTime.Now:yyyy-MM-dd}.log", l); } }
    public void Level(string s) { lock (gate) Append($"levels-{DateTime.Now:yyyy-MM-dd}.csv", s); }
    void Append(string f, string l) { try { File.AppendAllText(Path.Combine(dir, f), l + Environment.NewLine); } catch (IOException) { } }
    public string[] Recent() { lock (gate) return recent.ToArray(); }
}

class Watcher : IMMNotificationClient {
    readonly Log log; readonly string dir; readonly ConcurrentQueue<string> notes = new();
    readonly AutoResetEvent wake = new(false); volatile bool stop; volatile bool rescan = true; volatile string manual;
    readonly StallDetector det = new(); readonly Queue<string> levels = new(); readonly Stopwatch clock = Stopwatch.StartNew();
    readonly SpinDetector spin = new(); readonly RestartLimit limit = new(); volatile bool restartNow; readonly string offFile;
    IMMDeviceEnumerator en; Endpoint mic, uni, sonar; Dictionary<string, string> names = new();
    readonly Dictionary<string, int> pids = new(); readonly Dictionary<string, string> lastText = new();
    static readonly string[] Watched = { "RODE UNIFY", "SteelSeriesSonar", "audiodg" };
    public event Action<string, string> Notify; public string Status = "Starting";
    readonly bool sim;
    public Watcher(Log l, string d, bool simulate) { sim = simulate; log = l; dir = d; offFile = Path.Combine(d, "auto-restart-off.txt"); log.Event("Automatic restart is " + (AutoRestart ? "on" : "off")); new Thread(Run) { IsBackground = true, Name = "watch" }.Start(); }
    public void RequestSnapshot(string reason) { manual = reason; wake.Set(); }
    public void RequestRestart() { restartNow = true; wake.Set(); }
    /// On unless the marker file exists, so the choice survives a restart of this tool.
    public bool AutoRestart { get => !File.Exists(offFile); set { if (value) File.Delete(offFile); else File.WriteAllText(offFile, "Delete this file to turn automatic restart back on."); log.Event("Automatic restart turned " + (value ? "on" : "off")); } }
    public void Stop() { stop = true; wake.Set(); }

    static string S(int s) => s switch { 1 => "active", 2 => "disabled", 4 => "not present", 8 => "unplugged", _ => s.ToString() };
    int IMMNotificationClient.OnDeviceStateChanged(string id, int s) { notes.Enqueue($"{id}\tdevice state -> {S(s)}"); rescan = true; return 0; }
    int IMMNotificationClient.OnDeviceAdded(string id) { notes.Enqueue($"{id}\tdevice added"); rescan = true; return 0; }
    int IMMNotificationClient.OnDeviceRemoved(string id) { notes.Enqueue($"{id}\tdevice removed"); rescan = true; return 0; }
    int IMMNotificationClient.OnDefaultDeviceChanged(int f, int r, string id) { notes.Enqueue($"{id}\tnow default {(f == 1 ? "recording" : "playback")} device, role {r}"); return 0; }
    int IMMNotificationClient.OnPropertyValueChanged(string id, PropKey k) {
        if (k.Fmt == new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c")) notes.Enqueue($"{id}\taudio format changed"); return 0; }

    void Run() {
        // Right after sign-in, Windows audio may not be ready yet, so keep trying.
        while (!stop) {
            try { en = Endpoint.CreateEnumerator(); en.RegisterEndpointNotificationCallback(this); break; }
            catch (Exception e) { Change("audio", $"Windows audio is not available yet, retrying: 0x{e.HResult:X8} {e.Message}"); Status = "Waiting for Windows audio"; wake.WaitOne(2000); }
        }
        if (stop) return;
        double nextLevel = 0, nextSlow = 0, nextScan = 0; float mx = 0, mn = 9, smx = 0;
        while (!stop) {
            double t = clock.Elapsed.TotalSeconds;
            try {
                if (rescan || t >= nextScan) { rescan = false; Scan(); nextScan = t + 30; }
                while (notes.TryDequeue(out var n)) { var p = n.Split('\t'); log.Event($"{(names.TryGetValue(p[0] ?? "", out var nm) ? nm : p[0])}: {p[1]}"); }
                float u = Read(uni), s = Read(sonar); if (sim && t > 5 && t < 28 && u >= 0) u = 0;
                levels.Enqueue($"{DateTime.Now:HH:mm:ss.fff},{u:E3},{s:E3}"); if (levels.Count > 6000) levels.Dequeue();
                if (u >= 0) { mx = Math.Max(mx, u); mn = Math.Min(mn, u); smx = Math.Max(smx, s); }
                if (t >= nextLevel) { if (mn <= mx) log.Level($"{DateTime.Now:HH:mm:ss},{mn:E3},{mx:E3},{smx:E3}"); nextLevel = t + 10; mx = 0; mn = 9; smx = 0; }
                if (t >= nextSlow) { Slow(); nextSlow = t + 5; }
                if (restartNow) { restartNow = false; log.Event("Restart requested by the user"); RestartUnify(t, null, true); continue; }
                if (!sim && u == 0 && FaultFound(t, u, out var why)) { OnFault(t, why); continue; }
                if (u != 0) spin.Reset();
                bool listening = uni != null && pids.GetValueOrDefault("RODE UNIFY") != 0 && u >= 0 && uniActive;
                if (!listening) { if (det.Stalled) log.Event("Stall tracking ended: UNIFY closed or nothing is listening to it"); det.Reset(); Status = "Waiting for UNIFY"; }
                else {
                    int d = det.Add(t, u); Status = det.Stalled ? "UNIFY is SILENT" : "UNIFY output is OK";
                    if (d == 1) { log.Event("STALL DETECTED: UNIFY output flat for 15 s"); Notify?.Invoke("UNIFY has gone silent", "This is not the known fault, so UNIFY is not restarted. Is the mic muted? Saving a snapshot."); Snap("auto-stall"); }
                    if (d == -1) { gaveUp = false; log.Event("RECOVERED: UNIFY output is live again"); Notify?.Invoke("UNIFY is working again", "Recovery logged."); }
                }
                var m = manual; if (m != null) { manual = null; log.Event("Snapshot requested: " + m); Snap(m); }
            } catch (Exception e) { Change("loop", $"Watcher error 0x{e.HResult:X8} {e.Message}"); rescan = true; }
            wake.WaitOne(100);
        }
        try { en.UnregisterEndpointNotificationCallback(this); } catch { }
        log.Event("Watcher stopped");
    }
    bool uniActive, gaveUp;
    static Process Unify() { var ps = Process.GetProcessesByName("RODE UNIFY"); foreach (var x in ps.Skip(1)) x.Dispose(); return ps.FirstOrDefault(); }
    bool FaultFound(double t, float u, out string why) {
        why = null; using var p = Unify(); if (p == null || (DateTime.Now - p.StartTime).TotalSeconds < 10) { spin.Reset(); return false; } // loading can also be busy and silent
        return spin.Add(t, u, () => Snapshot.Cpu(p), out why);
    }
    void OnFault(double t, string why) {
        if (gaveUp || det.Stalled) return; // already reported; cleared when the output is live again or UNIFY changes
        log.Event("FAULT DETECTED: " + why);
        if (AutoRestart) RestartUnify(t, why, false);
        else { det.MarkStalled(); Status = "UNIFY is SILENT"; Notify?.Invoke("UNIFY's mic is stuck", "Automatic restart is off. Restart UNIFY, or use this icon's menu."); QuickSnap(why); }
    }
    string QuickSnap(string why) { try { var d = Snapshot.Quick(dir, why, levels.ToArray(), log); log.Event("Snapshot saved: " + d); return d; } catch (Exception e) { log.Event("Snapshot FAILED: " + e.Message); return null; } }
    void RestartUnify(double t, string why, bool byUser) {
        if (!byUser && !limit.Allow(t)) { gaveUp = true; Status = "UNIFY is SILENT"; log.Event($"NOT restarting: already done {RestartLimit.Max} times in {RestartLimit.Per / 60:0} minutes");
            Notify?.Invoke("UNIFY keeps failing", $"Restarted {RestartLimit.Max} times in 10 minutes without a lasting fix. Try unplugging the mic and plugging it back in."); return; }
        var sw = Stopwatch.StartNew(); Status = "Restarting UNIFY"; Notify?.Invoke("Restarting UNIFY", byUser ? "Your mic will be back in a few seconds." : "Its mic got stuck. It will be back in a few seconds.");
        try {
            var before = Endpoint.Defaults(en); bool shown; int pid;
            using (var p = Unify()) { if (p == null) { log.Event("Cannot restart: UNIFY is not running"); Notify?.Invoke("UNIFY is not running", "Start it yourself first."); return; }
                if (why != null) QuickSnap(why); pids["RODE UNIFY"] = pid = Restarter.Run(p, log.Event, out shown); }
            double live = -1; bool ok = false; int n = 0;
            while (!stop && sw.Elapsed.TotalSeconds < 30) { Thread.Sleep(50); float u = Read(uni); if (u > 0) { if (live < 0) live = sw.Elapsed.TotalSeconds; if (++n >= 10) { ok = true; break; } } else { live = -1; n = 0; } if (u < 0) Scan(); }
            if (!shown) Restarter.BackToTray(pid, log.Event);
            var changed = Endpoint.Defaults(en).Except(before).ToArray(); log.Event(changed.Length == 0 ? "Windows default devices are the same as before" : "WARNING, Windows default devices changed: " + string.Join("; ", changed));
            if (changed.Length > 0) Notify?.Invoke("Default audio device changed", string.Join("\n", changed));
            if (ok) { gaveUp = false; log.Event($"RECOVERED: mic live {live:0.0} s after the restart began"); Notify?.Invoke("UNIFY is working again", $"Your mic was back after {live:0.0} seconds."); }
            else if (Users(uni, out bool used) is var who && !used) { log.Event("Restarted, but nothing is listening to UNIFY, so the result cannot be checked"); Notify?.Invoke("UNIFY was restarted", "No app is using it, so I could not check the mic."); }
            else { log.Event("RESTART DID NOT HELP: output still silent after 30 s, used by " + who); Notify?.Invoke("UNIFY is still silent", "The restart did not bring the mic back."); }
        } catch (Exception e) { log.Event($"RESTART FAILED: 0x{e.HResult:X8} {e.Message}"); Notify?.Invoke("Could not restart UNIFY", e.Message); }
        finally { det.Reset(); spin.Reset(); }
    }
    float Read(Endpoint e) { if (e == null) return -1; try { return e.Peak(); } catch (COMException) { rescan = true; return -1; } }
    void Change(string key, string text) { if (!lastText.TryGetValue(key, out var o) || o != text) { lastText[key] = text; log.Event(text); } }
    void Scan() {
        var all = Endpoint.List(en, 2, 15); foreach (var e in all) names[e.Id] = e.Name;
        var cap = Endpoint.List(en, 1, 1);
        Endpoint Pick(Endpoint old, Func<string, bool> f) { var n = cap.FirstOrDefault(x => f(x.Name)); return n != null && old != null && n.Id == old.Id && old.State == 1 && ok(old) ? old : n; }
        bool ok(Endpoint e) { try { e.Peak(); return true; } catch { return false; } }
        mic = Pick(mic, n => n.Contains("XDM-100")); uni = Pick(uni, n => n.StartsWith("Stream Input") && n.Contains("UNIFY")); sonar = Pick(sonar, n => n.StartsWith("SteelSeries Sonar - Microphone"));
        Change("present", $"Present: mic={mic != null}, UNIFY output={uni != null}, Sonar mic={sonar != null}");
    }
    static string Proc(uint pid) { try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch { return "pid " + pid; } }
    static string Users(Endpoint e, out bool active) {
        active = false; if (e == null) return "absent";
        try { var a = e.Sessions().Where(x => x.state == 1).ToList(); active = a.Count > 0; return a.Count == 0 ? "nobody" : string.Join(", ", a.Select(x => Proc(x.pid)).OrderBy(x => x)); } catch (Exception x) { return $"error 0x{x.HResult:X8}"; }
    }
    void Slow() {
        foreach (var n in Watched) {
            var ps = Process.GetProcessesByName(n); int id = ps.FirstOrDefault()?.Id ?? 0; foreach (var p in ps) p.Dispose();
            if (!pids.TryGetValue(n, out var old) || old != id) { log.Event(id == 0 ? $"{n} is not running" : $"{n} running as pid {id}"); pids[n] = id; }
        }
        Change("uu", "Using UNIFY output: " + Users(uni, out uniActive)); Change("mu", "Using mic directly: " + Users(mic, out _));
        if (mic != null) Change("mv", "Mic gain: " + mic.Volume()); if (uni != null) Change("uv", "UNIFY output volume: " + uni.Volume());
    }
    void Snap(string reason) {
        try { var path = Snapshot.Take(dir, reason, mic, uni, en, levels.ToArray(), log);
            Notify?.Invoke("Snapshot saved", reason == "healthy" ? "Healthy reference stored." : "You can fix UNIFY now."); log.Event("Snapshot saved: " + path); }
        catch (Exception e) { log.Event("Snapshot FAILED: " + e); Notify?.Invoke("Snapshot failed", e.Message); }
    }
}

static class Snapshot {
    [DllImport("dbghelp.dll", SetLastError = true)] static extern bool MiniDumpWriteDump(IntPtr p, int pid, IntPtr f, int type, IntPtr a, IntPtr b, IntPtr c);
    // Handles | unloaded modules | process+thread data | thread info. Deliberately not a full-memory dump.
    public static bool SkipDump;
    const int DumpType = 0x4 | 0x20 | 0x100 | 0x1000;
    public static string Dump(Process p, string file) {
        var sw = Stopwatch.StartNew(); using var f = File.Create(file);
        bool ok = MiniDumpWriteDump(p.Handle, p.Id, f.SafeFileHandle.DangerousGetHandle(), DumpType, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return ok ? $"saved, {f.Length / 1024} KB in {sw.ElapsedMilliseconds} ms" : $"FAILED 0x{Marshal.GetLastWin32Error():X8}";
    }
    /// Fast evidence before a restart: thread positions and levels only.
    public static string Quick(string root, string why, string[] levels, Log log) {
        var dir = Path.Combine(root, "snapshots", $"{DateTime.Now:yyyyMMdd-HHmmss}-auto-restart"); Directory.CreateDirectory(dir);
        using var p = Process.GetProcessesByName("RODE UNIFY").First(); var r = new StringBuilder($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\nFault: {why}\nUNIFY pid {p.Id}, started {p.StartTime:yyyy-MM-dd HH:mm:ss}\nThread dump: {Dump(p, Path.Combine(dir, "unify.dmp"))}\n\n== Recent watcher events\n");
        foreach (var l in log.Recent().TakeLast(60)) r.AppendLine(l);
        File.WriteAllText(Path.Combine(dir, "report.txt"), r.ToString()); File.WriteAllLines(Path.Combine(dir, "levels.csv"), new[] { "time,unify_output_peak,sonar_mic_peak" }.Concat(levels));
        return dir;
    }
    public static Dictionary<int, double> Cpu(Process p) { p.Refresh(); var d = new Dictionary<int, double>(); foreach (ProcessThread t in p.Threads) try { d[t.Id] = t.TotalProcessorTime.TotalMilliseconds; } catch { } return d; }
    public static string Take(string root, string reason, Endpoint mic, Endpoint uni, IMMDeviceEnumerator en, string[] levels, Log log) {
        var dir = Path.Combine(root, "snapshots", $"{DateTime.Now:yyyyMMdd-HHmmss}-{reason}"); Directory.CreateDirectory(dir);
        var r = new StringBuilder(); r.AppendLine($"Reason: {reason}\nTime: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\nUptime: {TimeSpan.FromMilliseconds(Environment.TickCount64):d\\.hh\\:mm\\:ss}");
        void Part(string title, Action a) { r.AppendLine($"\n== {title}"); try { a(); } catch (Exception e) { r.AppendLine($"unavailable: 0x{e.HResult:X8} {e.Message}"); } File.WriteAllText(Path.Combine(dir, "report.txt"), r.ToString()); }
        // Order matters: levels first (the thread dump pauses UNIFY for ~0.2 s), mic test last (opening the mic could disturb the fault).
        Part("Audio devices", () => { foreach (int f in new[] { 1, 0 }) foreach (var e in Endpoint.List(en, f, 1)) {
            string us; try { us = string.Join(", ", e.Sessions().Where(x => x.state == 1).Select(x => { try { return Process.GetProcessById((int)x.pid).ProcessName; } catch { return "pid " + x.pid; } })); } catch (Exception x) { us = $"error 0x{x.HResult:X8}"; }
            r.AppendLine($"{(f == 1 ? "IN " : "OUT")} {e.Name} | {e.Volume()} | peak {Safe(e)} | in use by: {us}"); } });
        Part("UNIFY process", () => {
            var p = Process.GetProcessesByName("RODE UNIFY").FirstOrDefault(); if (p == null) { r.AppendLine("not running"); return; }
            var a = Cpu(p); var sw = Stopwatch.StartNew(); Thread.Sleep(2000); var b = Cpu(p); double s = sw.Elapsed.TotalSeconds;
            r.AppendLine($"pid {p.Id}, started {p.StartTime:yyyy-MM-dd HH:mm:ss}, responding={p.Responding}, threads={p.Threads.Count}, handles={p.HandleCount}, memory={p.WorkingSet64 >> 20} MB");
            r.AppendLine("thread  priority  state  wait reason  CPU ms per second  total CPU ms");
            foreach (ProcessThread t in p.Threads) try { r.AppendLine($"{t.Id,6}  {t.CurrentPriority,3}  {t.ThreadState}  {(t.ThreadState == System.Diagnostics.ThreadState.Wait ? t.WaitReason.ToString() : "-")}  {(b.GetValueOrDefault(t.Id) - a.GetValueOrDefault(t.Id, b.GetValueOrDefault(t.Id))) / s:0.0}  {b.GetValueOrDefault(t.Id):0}"); } catch { }
            r.AppendLine("Thread dump: " + (SkipDump ? "skipped in simulation" : Dump(p, Path.Combine(dir, "unify.dmp"))));
        });
        Part("Recent watcher events", () => { foreach (var l in log.Recent().TakeLast(120)) r.AppendLine(l); });
        Part("Windows events, last 20 minutes", () => WinEvents(r));
        File.WriteAllLines(Path.Combine(dir, "levels.csv"), new[] { "time,unify_output_peak,sonar_mic_peak" }.Concat(levels));
        Part("Direct mic test (levels only, nothing recorded)", () => { var m = mic == null ? "mic endpoint is absent" : MicTest(mic); r.AppendLine(m); log.Event("Direct mic test: " + m); });
        Part("UNIFY output 1 s after the mic test", () => { Thread.Sleep(1000); r.AppendLine(uni == null ? "absent" : "peak " + Safe(uni)); });
        return dir;
    }
    static string Safe(Endpoint e) { try { return e.Peak().ToString("E3"); } catch (Exception x) { return $"error 0x{x.HResult:X8}"; } }
    public static string MicTest(Endpoint e, double seconds = 3) {
        IAudioClient c = null;
        try {
            c = e.Activate<IAudioClient>(); c.GetMixFormat(out var wf); int ch = Marshal.ReadInt16(wf, 2), rate = Marshal.ReadInt32(wf, 4), bits = Marshal.ReadInt16(wf, 14);
            c.Initialize(0, 0, 2000000, 0, wf, IntPtr.Zero); Marshal.FreeCoTaskMem(wf);
            var g = typeof(IAudioCaptureClient).GUID; c.GetService(ref g, out var o); var cap = (IAudioCaptureClient)o; c.Start();
            long frames = 0, zeros = 0, silent = 0, gaps = 0; float peak = 0; var buf = new float[48000]; var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds) { Thread.Sleep(10); cap.GetNextPacketSize(out uint n);
                while (n > 0) { cap.GetBuffer(out var data, out uint fr, out uint fl, out _, out _); int k = Math.Min((int)fr * ch, buf.Length);
                    if ((fl & 1) != 0) gaps++; if ((fl & 2) != 0) { silent += fr; zeros += k; } else if (bits == 32) { Marshal.Copy(data, buf, 0, k); for (int i = 0; i < k; i++) { float v = Math.Abs(buf[i]); if (v == 0) zeros++; if (v > peak) peak = v; } }
                    frames += fr; cap.ReleaseBuffer(fr); cap.GetNextPacketSize(out n); } }
            c.Stop(); Array.Clear(buf);
            string verdict = frames == 0 ? "NO DATA from Windows" : peak == 0 ? "data arrives but is pure silence" : "mic delivers live audio";
            return $"{verdict}: {frames} frames in {seconds} s (expected about {rate * seconds:0}), peak {(peak > 0 ? 20 * Math.Log10(peak) : -999):0.0} dBFS, zero samples {(frames > 0 ? 100.0 * zeros / (frames * ch) : 0):0}%, silent frames {silent}, gaps {gaps}";
        } catch (Exception x) { return $"could not open mic: 0x{x.HResult:X8}" + ((uint)x.HResult == 0x8889000A ? " (held exclusively, normally by UNIFY; this is also the result when UNIFY is healthy)" : ""); }
        finally { if (c != null) Marshal.ReleaseComObject(c); }
    }
    static void WinEvents(StringBuilder r) {
        const string W = "TimeCreated[timediff(@SystemTime) <= 1200000]"; var rows = new List<(DateTime, string)>();
        var qs = new[] { ("System", $"*[System[{W}]]"), ("Application", $"*[System[(Level=1 or Level=2 or Level=3) and {W}]]"), ("Microsoft-Windows-Audio/Operational", $"*[System[{W}]]"), ("Microsoft-Windows-Kernel-PnP/Configuration", $"*[System[{W}]]"), ("Microsoft-Windows-DeviceSetupManager/Admin", $"*[System[{W}]]") };
        foreach (var (l, q) in qs) try { using var rd = new EventLogReader(new EventLogQuery(l, PathType.LogName, q) { ReverseDirection = true });
            for (int i = 0; i < 150; i++) { using var ev = rd.ReadEvent(); if (ev == null) break; string m = null; try { m = ev.FormatDescription(); } catch { }
                if (l.Contains("Audio")) m += " " + string.Join(" ", ev.Properties.Select(p => p.Value)); m = (m ?? "").Replace("\r", " ").Replace("\n", " "); rows.Add((ev.TimeCreated ?? default, $"{ev.TimeCreated:HH:mm:ss.fff} [{l.Split('/')[0].Replace("Microsoft-Windows-", "")}] {ev.ProviderName} {ev.Id}: {m[..Math.Min(300, m.Length)]}")); } }
            catch (Exception e) { r.AppendLine($"{l}: {e.Message}"); }
        foreach (var x in rows.OrderBy(x => x.Item1)) r.AppendLine(x.Item2); if (rows.Count == 0) r.AppendLine("none");
    }
}

class Tray : ApplicationContext {
    readonly NotifyIcon icon; readonly Watcher w; readonly Log log; readonly SynchronizationContext ui;
    public Tray(string dir, bool sim, bool restart) {
        log = new Log(dir); log.Event($"UNIFY Watch started, Windows up {TimeSpan.FromMilliseconds(Environment.TickCount64):d\\.hh\\:mm}");
        var m = new ContextMenuStrip(); ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var st = m.Items.Add("Status"); st.Enabled = false; m.Items.Add(new ToolStripSeparator());
        m.Items.Add("The bug is happening now: save snapshot", null, (_, _) => w.RequestSnapshot("manual-bug"));
        m.Items.Add("All is well: save healthy reference", null, (_, _) => w.RequestSnapshot("healthy"));
        m.Items.Add("I just fixed it: add a note to the log", null, (_, _) => log.Event("USER: fixed UNIFY just now"));
        m.Items.Add("Restart UNIFY now", null, (_, _) => w.RequestRestart());
        var auto = new ToolStripMenuItem("Restart UNIFY automatically"); auto.Click += (_, _) => w.AutoRestart = !w.AutoRestart; m.Items.Add(auto);
        var boot = new ToolStripMenuItem("Start with Windows"); m.Items.Add(boot);
        boot.Click += (_, _) => { bool on = !boot.Checked; try { Autostart.Enabled = on; log.Event("Start with Windows turned " + (on ? "on" : "off")); }
            catch (Exception e) { log.Event("Could not change Start with Windows: " + e.Message); icon.ShowBalloonTip(8000, "Could not change Start with Windows", e.Message, ToolTipIcon.Warning); } };
        m.Items.Add("Open logs folder", null, (_, _) => Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }));
        m.Items.Add(new ToolStripSeparator()); m.Items.Add("Exit", null, (_, _) => { w.Stop(); icon.Visible = false; ExitThread(); });
        icon = new NotifyIcon { Icon = SystemIcons.Information, Text = "UNIFY Watch", ContextMenuStrip = m, Visible = true };
        w = new Watcher(log, dir, sim);
        if (restart) w.RequestRestart();
        if (sim) { var q = new System.Windows.Forms.Timer { Interval = 35000 }; q.Tick += (_, _) => { w.Stop(); icon.Visible = false; Thread.Sleep(700); ExitThread(); }; q.Start(); } m.Opening += (_, _) => { st.Text = "Status: " + w.Status; auto.Checked = w.AutoRestart; boot.Checked = Autostart.Enabled; };
        w.Notify += (t, b) => ui.Post(_ => icon.ShowBalloonTip(8000, t, b, ToolTipIcon.Info), null);
        SystemEvents.PowerModeChanged += (_, e) => log.Event("Power: " + e.Mode);
        SystemEvents.SessionSwitch += (_, e) => log.Event("Windows session: " + e.Reason);
        SystemEvents.DisplaySettingsChanged += (_, _) => log.Event("Display configuration changed");
    }
}
