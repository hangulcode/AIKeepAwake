# AI Keep Awake

AI Keep Awake is a small .NET 10 desktop app built with Avalonia. It checks for local Codex and Claude Code tasks at startup and every 10 seconds afterward. It requests that the computer stay awake while work is in progress and leaves the display timer and system power settings alone.

> **This app has not been tested on macOS.** The Apple Silicon and Intel builds were cross-compiled on Windows. Neither build has been launched on macOS. Session detection, sleep prevention, power readings, and window behavior still need verification on both architectures.

| Protection off (default) | Protection on |
| :---: | :---: |
| ![AI Keep Awake monitoring a Claude Code task on Windows without blocking sleep](docs/protection-off.png) | ![AI Keep Awake blocking automatic sleep on Windows while the same Claude Code task runs](docs/protection-on.png) |

Both screenshots use the same example task and power settings. Switch protection on to keep the computer awake until the task finishes.

| Platform | Build target | Verification |
| --- | --- | --- |
| Windows x64 | `win-x64` | Built and tested on Windows |
| Mac with Apple Silicon | `osx-arm64` | Cross-built only. Untested on macOS |
| Mac with Intel | `osx-x64` | Cross-built only. Untested on macOS |

## Run from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). From the project root, run

```sh
dotnet build AIKeepAwake.sln -c Release
dotnet run --project App -c Release
```

- Protection starts **Off** by default. Monitoring begins immediately, even when a task is already running. Use **Check now** for an immediate scan.
- Switch protection **Off** to release this app's request immediately and keep monitoring. Switching it back on also covers tasks already in progress.
- Minimize the window to keep monitoring. Close the window to release the request and quit. The app does not install a tray service, login item, or AI tool hook.

## Start with protection on

Pass `on` or `--on` to enable automatic protection for this launch. The app only blocks sleep while a task is running. The switch setting is not saved. If the app is already open, use its switch or close it before launching again.

| Launch method | Command |
| --- | --- |
| Windows PowerShell | `.\AIKeepAwake.exe on` |
| macOS Terminal | `open "AI Keep Awake.app" --args --on` |
| From source | `dotnet run --project App -c Release -- --on` |

## Read the sleep status

**At startup** records the state before this app makes its first request. **Current** shows the latest reading. The app reads settings for the current power source and never restores old settings over changes you make while it is running.

| Setting | Windows | macOS |
| --- | --- | --- |
| Sleep after | Active power plan's idle sleep timer | IOKit idle sleep timer |
| Second timer | Hibernate after | Display off after |
| Sleep blocked | System execution state | System-wide sleep assertions |

**Yes · this app** means this app holds a request and the system reports a block. Other requests may also be active. **Yes · external** means another source is blocking sleep. **No** means no matching request was detected. A timer set to **Never** can still keep the machine awake. **Unknown** means the setting or state could not be read.

Windows uses [PowerSetRequest](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-powersetrequest) and [CallNtPowerInformation](https://learn.microsoft.com/windows/win32/api/powerbase/nf-powerbase-callntpowerinformation). macOS uses [IOPMAssertionCreateWithName](https://developer.apple.com/documentation/iokit/1557134-iopmassertioncreatewithname) with `PreventUserIdleSystemSleep` and [IOPMCopyAssertionsStatus](https://developer.apple.com/documentation/iokit/1557072-iopmcopyassertionsstatus). The app only releases its own request. Manual sleep, lid closure, and low-battery behavior remain subject to system policy.

## How detection works

- **Codex** uses `CODEX_HOME` or `~/.codex`. The app checks `sessions/**/rollout-*.jsonl` for start, completion, cancellation, and explicit input or approval events. It reads recent records from the end and checks appended data on subsequent scans.
- **Claude Code** uses `CLAUDE_CONFIG_DIR` or `~/.claude`. The app checks `sessions/<pid>.json` for a task status and a live process. It compares process start times when available to reject reused process IDs.
- On Windows, Codex process checks use the current login session. The macOS implementation checks processes owned by the current user, including CLI executables for both CPU architectures. It supports local process start times in the format produced by `ps -o lstart`.
- Explicit waits pause protection if no other task is running. Asynchronous questions and waits without a recognizable signal can still count as work.

Here `~` means the current user's home directory. A Mac app launched from Finder may not inherit variables from your terminal. If you use custom session locations, launch the app from the same shell as your AI tools.

The app reads local files without modifying AI settings. It does not save or transmit conversation content or session paths. These session formats can change. Remote-only tasks, ordinary Claude chats, and tasks without local status records may go undetected. An interrupted Codex log can appear active if another Codex process is still running. Switch protection off to release the request in that case.

## Tests

```sh
dotnet run --project Tests -c Debug
dotnet run --project Tests -c Release -- --live
dotnet run --project Tests -c Release -- --preview App/bin/preview.png
dotnet run --project Tests -c Release -- --screenshots docs
```

The tests create temporary session files and briefly make real sleep requests on the host OS. Changes to other apps' sleep requests during a run can affect comparisons. The macOS logic also has simulated tests that run on Windows. Passing those tests does not verify IOKit or process access on a Mac.

- `--live` prints local task counts.
- `--preview` uses simulated task counts and actual power readings.
- `--screenshots` renders the two Windows examples above with simulated task counts and power readings.

## Build local packages

Run `python publish.py` with Python 3.10 or later and the .NET 10 SDK. The script builds self-contained packages in `bin/Release`. To build one target, run `python publish.py win-x64`, `python publish.py osx-arm64`, or `python publish.py osx-x64`.

- Windows produces `AIKeepAwake.exe`.
- Each Mac target produces an architecture-specific ZIP containing `AI Keep Awake.app`. The bundles have no Developer ID signature or Apple notarization. macOS may block the downloaded app. For local testing, build and run from source.

On each Mac architecture, check live session counts, run a task, pause for approval, toggle protection, minimize, and close the app. Compare `pmset -g assertions` before, during, and after the test. Confirm that only this app's assertion disappears and that `pmset -g live` shows unchanged sleep and display timers.
