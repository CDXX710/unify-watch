# UNIFY Watch

A tray tool that restarts RØDE UNIFY when its microphone gets stuck, and records what happened. It makes no network connections, never changes audio settings, and saves levels, never audio.

## Automatic restart

The known fault is described in [docs/STALL-FINDINGS.md](../docs/STALL-FINDINGS.md). It is recognised when both of these hold for 1 second:

- UNIFY's output is exactly zero (a working mic always has some noise), and
- one UNIFY thread uses at least 80% of a CPU core.

A muted mic is silent but has no busy thread, so it does not cause a restart. Then the tool:

1. saves a quick snapshot (`...-auto-restart`),
2. asks UNIFY to quit, so it saves its settings, and forces it to close only if it has not quit within about 4 seconds,
3. starts UNIFY, checks that the mic is live, and puts UNIFY back in the tray if it was there.

Measured on 2026-12-30: fault recognised in 1.0 s, mic live 2.2 s after the restart began. It stops after 3 restarts in 10 minutes and tells you.

Tray menu: **Restart UNIFY automatically** turns this on or off (remembered), **Restart UNIFY now** does it by hand. `UnifyWatch.exe --restart` restarts UNIFY once and keeps watching.

## Start with Windows

Off by default. Turn it on or off in the tray menu, or with `UnifyWatch.exe --autostart on` or `off`. It applies to your Windows account only, needs no administrator rights, and is also listed in Task Manager under Startup apps. It starts UNIFY Watch, not UNIFY.

## If UNIFY goes silent and is not restarted

This means a different fault, a muted mic, or automatic restart being off.

1. **Do not touch UNIFY yet.** If UNIFY goes silent, a notification appears after about 15 seconds.
2. No notification? Right-click the tray icon (blue "i", near the clock) and choose **The bug is happening now: save snapshot**.
3. Wait for **Snapshot saved: You can fix UNIFY now** (about 5 seconds).
4. Remove and re-add the mic as usual. Recovery is logged automatically.

Once, while everything works and you are not in a call, choose **All is well: save healthy reference**. It gives the faulty snapshot something to be compared with.

## What is saved (in `logs`)

| File | Content |
|---|---|
| `events-*.log` | Device, power, lock, display, gain and process changes, and who uses UNIFY's output |
| `levels-*.csv` | Every 10 s: UNIFY output minimum and maximum, Sonar mic maximum |
| `snapshots\...\report.txt` | UNIFY's threads, all audio devices, Windows events, direct mic test |
| `snapshots\...\unify.dmp` | What each UNIFY thread was doing. Can contain fragments of UNIFY's memory, so do not post it publicly |

Event and level files are deleted after 60 days. Snapshots are kept.

## Reading the direct mic test

| Result | Meaning |
|---|---|
| Held exclusively | Something, normally UNIFY, still holds the mic. Also the healthy result. During a stall it points to a stream that is open but dead |
| Mic delivers live audio | UNIFY lost its hold on the mic, while the mic and Windows are fine |
| No data, or pure silence | The problem is below UNIFY: mic, USB or driver |

## Limits

- Muting the mic in UNIFY may cause a harmless "gone silent" alert after 15 seconds, but not a restart.
- UNIFY's window appears for a moment during a restart.
- Nothing is restarted during the first 10 seconds after UNIFY starts.
- Automatic detection needs Sonar (or another app) to be listening to UNIFY's output.
- A snapshot pauses UNIFY for about 0.2 seconds.
- It only helps while it is running. Turn on **Start with Windows** in the tray menu to start it when you sign in.
- That setting points to this copy of the program. If you move the folder, turn it on again.

## Build and check

    dotnet publish src -c Release -o app
    app\UnifyWatch.exe --selftest <folder>
    app\UnifyWatch.exe --simulate <folder>
