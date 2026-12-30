# RØDE UNIFY microphone stall: findings

UNIFY 1.3.49, RØDE XDM-100, Windows 11. Observed on 2026-12-30. Not affiliated with RØDE.

## Measured
- UNIFY's output became exactly 0 and stayed there for 90 minutes, until UNIFY was restarted.
- No Windows event was logged in the 50 seconds before the stall. The mic never disconnected; its device status is OK.
- One UNIFY thread went from sleeping to about 99% of a CPU core and stayed there.
- That thread is UNIFY's kernel-streaming capture loop (RODE UNIFY.exe 1.3.49, +0x8837A0; read function +0x882B30, IOCTL_KS_READ_STREAM). It bypasses the normal Windows audio path.
- Read from the live stuck process: all 4 read requests complete with Status=0 (success), DataUsed=0 (no audio), Options=0x4 (data discontinuity). Each buffer has room for 720 bytes (5 ms).
- The loop does not check the request status, the empty size or the discontinuity flag. It requests again at once, forever. It never reopens the stream.

## Conclusions
- UNIFY did not lose the mic (the earlier hypothesis is wrong). It holds a dead stream and keeps other apps locked out.
- UNIFY's missing recovery makes a dropout permanent.
- Restarting UNIFY fixes it: audio was live again 2.2 s after the restart began.

## Not known
- What broke the stream first: mic firmware, USB connection, or Microsoft's USB audio driver.

The snapshots and logs behind this are not published, because process dumps can contain private data.
