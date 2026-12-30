// Checks that need no fault: detector logic, dump writing (on a throwaway process), mic test, full snapshot without UNIFY interaction beyond reads.
using System; using System.Diagnostics; using System.IO; using System.Linq;
namespace UnifyWatch;
static class SelfTest {
    public static int Run(string outDir) {
        Directory.CreateDirectory(outDir); var o = new StreamWriter(Path.Combine(outDir, "selftest.txt")) { AutoFlush = true }; int bad = 0;
        void Check(string n, bool ok) { o.WriteLine((ok ? "PASS " : "FAIL ") + n); if (!ok) bad++; }
        int[] Feed(Func<double, float> f, double sec, StallDetector d = null) { d ??= new StallDetector(); return Enumerable.Range(0, (int)(sec * 2)).Select(i => d.Add(i * .5, f(i * .5))).Where(x => x != 0).ToArray(); }
        var rnd = new Random(1); float Live() => 0.001f + (float)rnd.NextDouble() * .05f;
        Check("live signal never triggers", Feed(_ => Live(), 3600).Length == 0);
        Check("zeros trigger once", Feed(t => t < 10 ? Live() : 0, 300).SequenceEqual(new[] { 1 }));
        Check("frozen level triggers once", Feed(t => t < 10 ? Live() : .02f, 300).SequenceEqual(new[] { 1 }));
        Check("10 s dropout does not trigger", Feed(t => t > 10 && t < 20 ? 0 : Live(), 60).Length == 0);
        Check("stall then recovery reported", Feed(t => t > 10 && t < 60 ? 0 : Live(), 120).SequenceEqual(new[] { 1, -1 }));
        Check("second stall reported", Feed(t => (t > 10 && t < 60) || t > 100 ? 0 : Live(), 200).SequenceEqual(new[] { 1, -1, 1 }));
        // Fault detection, sampled every 100 ms, with made-up CPU readings per thread.
        double? First(Func<double, float> peak, Func<double, double> cpuMs, double sec) { var d = new SpinDetector(); for (int i = 0; i < sec * 10; i++) { double t = i * .1; if (d.Add(t, peak(t), () => new() { [1] = cpuMs(t), [2] = t * 120 }, out _)) return t; } return null; }
        double Spin(double t, double from, double to = 1e9) => t < from ? 0 : (Math.Min(t, to) - from) * 990;
        var hit = First(t => t < 10 ? Live() : 0, t => Spin(t, 10), 60); Check($"fault found {hit - 10:0.0} s after it starts", hit is >= 10.9 and <= 11.3);
        Check("muted mic (zero, no spin) never restarts", First(t => t < 10 ? Live() : 0, _ => 0, 3600) == null);
        Check("busy thread with live audio never restarts", First(_ => Live(), t => Spin(t, 0), 3600) == null);
        Check("0.7 s blip never restarts", First(t => t >= 10 && t < 10.7 ? 0 : Live(), t => Spin(t, 10, 10.7), 60) == null);
        var late = First(t => t < 10 ? Live() : 0, t => Spin(t, 20.5), 60); Check($"fault during a mute found after {late - 20.5:0.0} s", late is > 20.5 and <= 22.7);
        var lim = new RestartLimit(); Check("at most 3 restarts in 10 minutes", lim.Allow(0) && lim.Allow(60) && lim.Allow(120) && !lim.Allow(180) && lim.Allow(601));
        Check("start with Windows can be turned on and off", Autostart.SelfTest());
        bool halt = false; var th = new System.Threading.Thread(() => { while (!halt) { } }) { IsBackground = true };
        bool Real() { var d = new SpinDetector(); var w = Stopwatch.StartNew(); using var me = Process.GetCurrentProcess(); while (w.Elapsed.TotalSeconds < 3) { if (d.Add(w.Elapsed.TotalSeconds, 0, () => Snapshot.Cpu(me), out _)) return true; System.Threading.Thread.Sleep(100); } return false; }
        Check("real idle process is not flagged", !Real()); th.Start(); Check("real spinning thread is flagged", Real()); halt = true;
        using (var p = Process.Start(new ProcessStartInfo("ping.exe", "-n 20 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })) {
            var f = Path.Combine(outDir, "dummy.dmp"); var s = Snapshot.Dump(p, f); p.Kill(); var sig = File.ReadAllBytes(f).Take(4).ToArray();
            Check("thread dump written: " + s, System.Text.Encoding.ASCII.GetString(sig) == "MDMP"); }
        o.WriteLine(bad == 0 ? "ALL PASSED" : bad + " FAILED"); o.Dispose(); return bad;
    }
}
