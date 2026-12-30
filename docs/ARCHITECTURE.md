# UNIFY replacement: Stage 1 research and architecture

Status: **on hold**. The cause of the UNIFY stall has been [found](STALL-FINDINGS.md), and [UNIFY Watch](../unify-watch/README.md) now restarts UNIFY automatically when it happens. The replacement has not been started. Date: 2026-12-30.

Labels: **[Measured]** was observed on the test PC. **[Documented]** comes from a cited source. **[Inferred]** is a conclusion that still needs a test.

## 1. Summary

1. **Your current sound is probably made inside the microphone, not by UNIFY.** RØDE describes UNIFY as unlocking DSP "built into your RØDE USB microphone". Whether that DSP keeps running without UNIFY is unknown, and it decides how much DSP we need to recreate. Stage 2 tests this first.
2. **A virtual microphone needs a kernel driver.** Writing our own is not realistic for this project because of signing. The proposal is to use VB-CABLE behind a replaceable interface.
3. **Engine in C++, interface in C#/WPF, as two processes.** The audio engine keeps running when the window is closed or crashes, and can restart itself if a Windows audio call hangs.
4. **The UNIFY stall is handled by a watchdog.** UNIFY gets stuck because it never notices that its reads succeed but contain no audio. Our engine would check that real audio keeps arriving, and rebuild the stream when it does not.

## 2. The test setup

### Live audio chain [Measured]

```
XDM-100 --> UNIFY --> "Stream Input (RØDE UNIFY)" --> SteelSeries Sonar
                                                         |-- "Sonar - Microphone" --> games
                                                         '-- "Sonar - Stream" ------> voice chat
```

### Facts that affect the design

| Finding [Measured] | Consequence |
|---|---|
| The XDM-100 uses Microsoft's standard USB audio driver, 48 kHz / 24-bit mono | Normal Windows audio APIs work; no RØDE driver is needed to capture |
| Its Windows volume is a hardware control, 0 to 36 dB in 1 dB steps, now at **32 dB** | This matches UNIFY's "Gain 32", so we can set the same gain through a standard API |
| The mic also has a vendor-specific HID interface, and UNIFY loads the HID library | Likely the DSP control channel [Inferred] |
| The mic is held in **exclusive mode** while UNIFY runs: opening it fails with `0x8889000A` | UNIFY holds it through kernel streaming, below the normal Windows audio path. Our app and UNIFY cannot use the mic at the same time |
| Shared-mode period on the mic is fixed at 10 ms (480 frames) | `IAudioClient3` low-latency mode gives no benefit on this mic |
| The mic endpoint sometimes disappears and returns, apart from boots | Reconnection must be routine. The Windows log does not say why it happens |
| Windows security features must stay enabled (design rule, not a measurement) | Any driver must be compatible with Memory Integrity (HVCI) and Secure Boot |
| Windows 11 Pro **N** | Avoid any dependency on Media Foundation |

### Build tools

- Present: Visual Studio 2026 with C++ tools, CMake, Windows SDK 26100 and 28000, Git.
- .NET SDK is 8.0 only, and **.NET 8 support ended on 10 November 2026**. The interface should target .NET 10 (LTS until November 2028), which must be installed before Stage 5.
- The driver kit (WDK) is absent, and this proposal does not need it.

## 3. The key unknown: where the sound is made

RØDE's guide says processing is in the microphone [Documented]. UNIFY's settings file agrees: it stores on/off flags for the gate, compressor, Aural Exciter and Big Bottom, but **none of their values** [Measured]. The values may be stored in the mic or in a place I did not find.

First test in Stage 2: record the mic directly in three states and compare.

| State | Question answered |
|---|---|
| UNIFY running: record UNIFY's output, since the mic itself is locked | What is the reference sound? |
| UNIFY closed: record the mic directly | Does the DSP keep running? |
| Mic replugged, UNIFY still closed | Do the settings survive power loss? |

| Outcome | What we do |
|---|---|
| **A.** Processing survives a replug | Your exact sound comes from the mic. Our modules start bypassed, to avoid processing twice |
| **B.** Processing survives until a replug | Choose between software emulation and investigating the undocumented HID protocol |
| **C.** Direct signal is unprocessed | Recreate the chain in software, fitted against separate recordings of the same text. Simultaneous before/after recordings are not possible, so the match will be less exact |

**In outcome A you may not need a replacement for basic use:** Sonar could take the XDM-100 directly, with no virtual cable. The app would then be worth building for its extra control, profiles and recovery, not to preserve the sound.

**Keep UNIFY installed until Stage 3 is finished.** It is the only reference for your sound and the only known way to change the mic's DSP.

## 4. Reference settings

Read from your screenshots. The on/off flags, gain and high-pass state also agree with UNIFY's settings file.

| Module | Settings |
|---|---|
| Input | Gain 32 dB, high-pass 75 Hz |
| Noise gate (on) | Threshold -45.0 dB, attack 30.20 ms, hold 0.15 s, release 0.20 s, range -8.0 dB, hysteresis 19% |
| Compressor (on) | Threshold -19.8 dB, ratio 2.0:1, attack 0.69 ms, release 20.94 ms, gain 2.0 dB |
| Big Bottom (on) | Tune 90.6 Hz, drive 54.9% |
| Aural Exciter (on) | Tune 3498.8 Hz, harmonics 54.9% |

Not visible, so not assumed:

- What "19%" hysteresis means in dB. The two lines on the gate graph look roughly 5 dB apart, but that is a pixel estimate.
- Compressor knee. The curve is clearly soft, but no value is shown.
- Level detection (peak or RMS), high-pass slope, and processing order.
- What "drive" and "harmonics" percentages do internally.
- Equaliser: neither the screenshots nor the settings file show one for this mic, so EQ would start flat.

**Limit:** Aural Exciter and Big Bottom are proprietary APHEX designs. In software we can build a similar effect and tune it against recordings, but not promise an identical one. The high-pass, gate and compressor can be matched much more closely.

## 5. Proposed architecture

```
 ENGINE PROCESS (C++20, also owns the tray icon)
 +-------------------------------------------------------------------+
 |  XDM-100                                                          |
 |    | WASAPI shared, event-driven                                  |
 |    v                                                              |
 |  [Capture thread] -> DSP chain -> ring buffer                     |
 |                                       |                           |
 |                                       v                           |
 |  [Render thread]  <- drift-correcting resampler                   |
 |    |                                                              |
 |    v                                                              |
 |  "CABLE Input" ==driver==> "CABLE Output" (virtual mic) --> Sonar |
 |                                                                   |
 |  [Supervisor] device events, watchdog, recovery                   |
 |  [Logger]     writes the log outside the audio threads            |
 +-------------------------------------------------------------------+
        ^ named pipe: commands        | shared memory: meters, status
        |                             v
 UI PROCESS (C# / WPF, .NET 10), opened only when needed
```

### Technology choices

| Area | Choice | Why | Rejected |
|---|---|---|---|
| Engine | C++20 | Direct WASAPI access, no garbage-collector pauses, tools already installed | C#: collector pauses can stop audio threads. Rust: sound choice, but adds a toolchain with no decisive gain here |
| Interface | WPF on .NET 10 | Mature, includes a Windows 11 style theme | WinUI 3: more deployment overhead. Electron: too heavy |
| Capture | WASAPI shared mode | Coexists with Sonar and games | Exclusive mode: a 3 ms period, but locks other apps out of the mic. Possible later option |
| Settings | Local JSON, saved atomically | Easy to read, back up and export | Database: unnecessary |

No Windows service, cloud access or telemetry.

### Real-time rules

- Audio threads never allocate, lock, log, or touch files.
- Parameter changes reach the DSP as complete snapshots and are smoothed to prevent clicks.
- The mic and the virtual cable run on different clocks. Without correction the buffer slowly fills or empties and clicks, so the resampler continuously compensates.

### DSP modules

Default order: high-pass, noise reduction, gate/expander, EQ, compressor, exciter/bass, low-pass, output gain, limiter. The middle modules can be reordered; the limiter stays last. Every module has its own bypass and meters. UNIFY's order is unknown, so Stage 3 checks this one against recordings.

Noise reduction would use RNNoise. It is off by default and adds about 10 ms.

## 6. Preventing the UNIFY stall

### What goes wrong in UNIFY

The cause was found on 2026-12-30. Details are in [STALL-FINDINGS.md](STALL-FINDINGS.md).

- UNIFY reads the mic through kernel streaming, directly from the driver [Measured].
- During the fault, the driver completes every read as successful, with 0 bytes of audio and a "data discontinuity" flag [Measured].
- UNIFY checks neither the size nor the flag. It asks again at once, forever, and never reopens the stream [Measured].
- Restarting UNIFY, which opens a new stream, brought the audio back in about 2 seconds [Measured, one real fault].

The earlier hypothesis, that UNIFY loses its exclusive hold on the mic, was wrong. It keeps the mic locked on a dead stream. What breaks the stream first (mic, USB or driver) is still unknown.

### What this means for our engine

- **No error code is reported**, so checking only for errors would miss this fault.
- **Comparing our stream with the Windows meter is not enough.** If the driver delivers nothing, the meter should be silent too [Inferred]. Lack of real audio has to be a trigger in itself.
- We would capture through WASAPI, not kernel streaming. How this fault looks through WASAPI is unknown: it could be missing packets, or packets of pure silence. The engine must handle both.
- In shared mode, Windows may keep the same driver stream open while another app uses the mic. Reopening only our side might then not clear the fault [Inferred, to be tested in Stage 2].

| Check | Catches |
|---|---|
| Error codes and Windows device notifications | Unplugging, format changes, audio service restart |
| Audio frames keep arriving, counted in frames and not in wake-ups or successful calls | **The UNIFY fault**, if it appears as missing packets |
| Samples are not exactly zero for 1 s while the mic is not muted | **The UNIFY fault**, if it appears as silence. UNIFY's healthy output never read exactly zero in 22 minutes of logging [Measured]; the mic's direct signal still has to be checked |
| Our stream is pure zeros while the Windows meter for the mic shows signal | A fault on our side only |
| A capture loop that runs far more often than the audio period | A busy loop like UNIFY's |
| Output buffer keeps draining | A stalled virtual cable |
| Time limit on every Windows audio call | A call that never returns |

Recovery, in order:

1. Discard the stream and rebuild it from a freshly looked-up device.
2. Retry with increasing delays, from 0.25 s up to 5 s, and immediately when the device reappears.
3. If a Windows call hangs, or rebuilding does not bring audio back, the engine starts a replacement of itself and exits. A hung call cannot be cancelled safely inside one process.
4. After 3 failed recoveries in 10 minutes, stop and tell the user to replug the mic.

Silence alone never triggers endless restarts, because a muted mic may also be silent. Every detection and recovery attempt is logged with its reason.

### Until then

[UNIFY Watch](../unify-watch/README.md) works around the fault: it recognises it in about 1 second and restarts UNIFY. This makes the replacement less urgent.

## 7. Virtual microphone options

WASAPI can use audio devices but cannot create them.

| Option | Verdict |
|---|---|
| **VB-CABLE** | **Recommended.** Updated November 2026, supports Windows 11, free for home use as donationware, one cable by default. **Closed source** |
| Own driver from Microsoft's sample | Rejected for now. Needs an EV certificate and Microsoft's hardware program. Microsoft describes attestation signing as "for testing purposes only"; general release needs HLK testing |
| Own driver in Windows test-signing mode | Rejected. Weakens system security, and anti-cheat systems commonly refuse to run in this mode |
| Virtual-Audio-Driver / DeckX (open source, MIT) | Not relied on. Both mention only SignPath signing, while Microsoft says new kernel drivers must be signed through its portal. Loading on a normal Windows 11 PC is doubtful |
| Steam Streaming Microphone (already installed) | Rejected. Belongs to Steam Remote Play and could change at any time |
| UNIFY's own driver | Rejected. Proprietary, and tied to the software being replaced |
| Audio effect (APO) attached to the mic | Fallback. No virtual device, but it runs inside Windows' audio process, where a fault affects all sound |

- VB-CABLE conflicts with your open-source preference. I found no open-source driver with signing I would trust here.
- The engine only needs "a playback device linked to a recording device", so another driver can replace VB-CABLE through configuration.
- VB-Audio's page does not mention signing or Memory Integrity. Before installing, I would check the driver file's Microsoft signature.
- A second independent virtual mic needs another cable. VB-Audio's A+B and C+D packs cannot be bundled with other software.

## 8. Administrator rights

| Component | Administrator needed? |
|---|---|
| Engine, interface, profiles, logs, start with Windows | No |
| VB-CABLE installation | **Yes, once**, and probably a restart |
| .NET 10 SDK installation | Yes, once |

## 9. Dependencies

| Dependency | Licence | Needed from |
|---|---|---|
| Windows SDK, MSVC runtime | Microsoft | Stage 2 |
| WIL (Windows helper library) | MIT | Stage 2 |
| doctest (tests) | MIT | Stage 2 |
| nlohmann/json | MIT | Stage 3 |
| RNNoise | BSD 3-clause | Stage 3, optional |
| VB-CABLE | Proprietary donationware | Stage 4 |
| .NET 10 / WPF | MIT | Stage 5 |

## 10. Known limitations

- **Latency:** two 10 ms Windows buffers plus a safety margin suggest roughly 25 to 40 ms before Sonar. This is an estimate, to be measured in Stage 4.
- **Mic DSP control:** changing it without UNIFY would require undocumented commands. Not planned unless outcome B makes it worthwhile and you agree.
- **UNIFY features not covered:** sound pads, recording, and the system/chat/game/music mixer. You did not list them, and Sonar already handles app mixing.
- **Driver faults:** we can detect and reopen a failed cable, but cannot fix a bug inside a third-party driver.

## 11. Stages and exit criteria

| Stage | Finished when |
|---|---|
| 2. Capture prototype | The section 3 test is answered. Live meter works. 10 unplug/replug cycles, an audio service restart, a format change and sleep/wake all recover without a restart. Two injected faults are detected and repaired: reads that succeed with no data, and a stream of pure zeros. We know whether reopening works while another app is using the mic. |
| 3. DSP | Every module has automated tests. Your settings are compared with UNIFY recordings, with differences reported. |
| 4. Virtual mic | Sonar, Discord, OBS and a game receive audio. Latency is measured. A 2-hour run has no buffer drift or dropouts. |
| 5. Full application | All five sections work, with profile import/export. |
| 6. Hardening | A 24-hour run alongside SteelSeries GG, with CPU and memory use reported. |

## 12. Sources

- [RØDE: UNIFY audio processing guide](https://rode.com/en-us/user-guides/unify/audio-processing)
- [ProVideo Coalition: XDM-100 review](https://www.provideocoalition.com/review-rode-xdm-100-studio-dynamic-microphone-with-internal-dsp-and-external-shockmount/)
- [Microsoft: driver signing options](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/driver-signing-offerings)
- [Microsoft: kernel driver signing policy](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/kernel-mode-code-signing-policy--windows-vista-and-later-)
- [Microsoft: recovering from an invalid-device error](https://learn.microsoft.com/en-us/windows/win32/coreaudio/recovering-from-an-invalid-device-error)
- [Microsoft: .NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [VB-Audio: VB-CABLE](https://vb-audio.com/Cable/) and [licensing](https://vb-audio.com/Services/licensing.htm)
- [Virtual-Audio-Driver](https://github.com/VirtualDrivers/Virtual-Audio-Driver) and [DeckX driver](https://github.com/Nactro-Development/DeckX-Virtual-Audio-Driver)
