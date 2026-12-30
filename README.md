# UNIFY Watch

A small Windows tray tool that notices when RØDE UNIFY's microphone gets stuck, and restarts UNIFY automatically.

## The problem

UNIFY's microphone can suddenly go silent and stay silent, although the mic is still connected. Removing and re-adding the mic, or restarting UNIFY, brings it back.

In the case examined here, the audio driver was answering UNIFY's reads with "success" but no audio. UNIFY kept asking forever, using a full CPU core, and never reopened the mic. See [the findings](docs/STALL-FINDINGS.md).

## What it does

- Recognises the fault in about 1 second: UNIFY's output is exactly zero while one of its threads is busy. A muted mic should not trigger it.
- Asks UNIFY to quit normally, starts it again, and checks that the mic is live. In the two real faults handled so far, the mic was back about 2 seconds after the restart began.
- Stops after 3 restarts in 10 minutes and tells you.
- Saves a local snapshot of each fault for diagnosis.

It makes no network connections and records sound levels, never audio.

## Build and run

There is no ready-made download. You need Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). From the repository folder:

```powershell
dotnet publish unify-watch/src -c Release -o unify-watch/app
```

```powershell
.\unify-watch\app\UnifyWatch.exe
```

Look for the blue "i" icon near the clock. It only helps while it is running, so you may want to turn on **Start with Windows** in its menu.

The [full guide](unify-watch/README.md) covers the tray menu, saved files and limits.

## Tested with

UNIFY 1.3.49, a RØDE XDM-100 and SteelSeries Sonar, on one Windows 11 PC. Other UNIFY versions and microphones are untested.

Snapshots contain process dumps, which can include private data. Do not post them publicly.

## Documents

- [Stall findings](docs/STALL-FINDINGS.md)
- [Proposal for a UNIFY replacement](docs/ARCHITECTURE.md), on hold

## License

[MIT](LICENSE). This project is not affiliated with or endorsed by RØDE or SteelSeries.
