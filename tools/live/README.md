# Checks on a running copy

The unit tests stop at the planner: they never close a program, open a window or read a setting file a person wrote.
These scripts do, on a real copy of the build. Run them after `dotnet build VibeShift.sln -c Release`, with Windows
PowerShell 5.1 (`powershell.exe`; they compile small stand-in programs with `Add-Type`).

| Script | What it is for | Shows anything? | How long |
|---|---|---|---|
| `..\render-all.ps1` | Every page, every theme, drawn to PNG files. Fails on a page that can't be built or a binding that finds nothing. | No | 1.5 min |
| `quiet-check.ps1` | Switching for real: the command line, Auto mode from a game starting to its closing, Ask me, the pause, the welcome back, starting up after an update. | No: tray only, stand-ins with no window, notifications go to the log | about 10 min |
| `live-test.ps1` | Everything that needs a window: apps that ask before closing, the tray menus, the quit dialog, what a screen reader hears, Home's lines, the freed graphics memory. | Yes: small windows, tray menus, one dialog | about 13 min |

CI runs the first two on every push (`quiet-check.ps1` as a step that warns instead of failing the build).

## What keeps them away from your own things

- Every copy they start gets its own data folder (`VIBESHIFT_DATA`), which also gives it its own single-instance
  lock: it runs next to your VibeShift and never reads or writes `%APPDATA%\VibeShift`.
- In that folder every built-in row is switched off. The only programs closed and opened are stand-ins the script
  builds into its own temp folder, and Windows' Character Map. A row added to the catalog later is switched off too:
  `quiet-check.ps1` reads the rows from the catalog itself, and `live-test.ps1` stops before anything starts if the
  catalog has a row its own list doesn't.
- `live-test.ps1` refuses to run while a game is running, and looks again before every part: its windows must not
  come up over a game. `quiet-check.ps1` may run during a game; it leaves out the parts a real game would disturb.

## Rules for anyone adding a check

- **Never trigger Close all** (`--close-all`, the tray's "Close all AI apps", the Vibe page button). It closes every
  running AI app whatever the Close switches say: yours included, and the assistant that may be running the script.
- The tray's **AI apps** and **Play another game** menus list your real apps and games. Click nothing there except a
  menu item with a stand-in's exact name, found within the test copy's own process.
- Start a stand-in after the test copy, never before: a copy started from a terminal spares what was already in
  that terminal's job.
- Wait for the log line, not only for the process: VibeShift logs up to half a second after a program appears.
- A check that leaves a copy in gaming mode must reset before the next part, or the next copy starts in gaming mode.
- Windows blocks the clipboard and the foreground while the PC is locked. Parts that need either say so and are left
  out; they are not failures.
- A new part should be seen failing before the code it checks exists. If it is written afterwards, break the code
  once on purpose and watch it fail.

## Machines with no desktop

On a build machine VibeShift runs elevated and inside a job, which is when it opens apps through Explorer, and there
is no desktop shell for Explorer to do that with. `quiet-check.ps1` asks first (it has Explorer start one of its own
stand-ins) and leaves the open and reopen checks out there, with a note. Everything else runs.
