# Hardware support

`ddcmux` should work with monitors that support DDC/CI, but monitor firmware varies and only a few models
have been tested.

## Tested monitors

| Monitor | Quantity | Result |
|---|---:|---|
| AOC Q27G2G4 | 2 | Switching, status, setup, and self-test worked. |
| Samsung Odyssey G95NC | 1 | Switching, status, setup, and self-test worked. |

These were tested together on one Windows 11 computer in July 2026.

## What has been tested

| Commands | Real monitors | Automated tests |
|---|---|---|
| `ddcmux`, `switch`, `status`, `list`, `doctor`, `setup`, `selftest` | Yes | Yes |
| `get`, `set` | Brightness only | Yes |
| `settings ...`, `power ...`, `identify` | **No** | Yes, with simulated monitors |

`profile`, `toggle`, and `reconcile` use the same switching code as `switch`, but have no separate
real-monitor record.

If you are first to try an untested command on your monitor:

- Start with one monitor rather than `--all`.
- Try `ddcmux settings inspect <monitor>` before changing anything. It only reads.
- Know how to restore brightness, input, and power with the monitor's own buttons.

Only brightness can be changed through `ddcmux settings`. The other settings are read-only until they have
been tested on real monitors. The per-setting record and the opt-in test for enabling one are in the
[characterization matrix](verification/phase2-vcp-characterization.md).

## Report your monitor

Reports for other models are welcome, whether or not they worked. Include the monitor model, how it is
connected, and the output of `ddcmux selftest`. The self-test changes brightness briefly and restores it.
**Remove serial numbers before posting output from `ddcmux list`, `ddcmux doctor`, or any `--json` command.**

## Measured speed

Measured in July 2026 with the three monitors above.

| Operation | Time |
|---|---|
| `ddcmux list` | 13 ms (607 ms on the first run after a build) |
| One brightness write, `--no-verify` | 108 ms average |
| One brightness write, verified | 230 ms average |
| `ddcmux switch` on three monitors, `--no-verify` | 244 ms |
| Full `ddcmux setup` walkthrough | About 8 minutes, including deliberate pauses |

DDC/CI is slow, and the graphics driver handles one request at a time, so time grows with the number of
monitors.
