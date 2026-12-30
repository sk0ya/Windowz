# Repository Guidelines

## Project Structure & Module Organization
This repository contains a single WPF desktop app: `WindowzTabManager.csproj` (`net8.0-windows`) at the root.

- `MainWindow.xaml` + `MainWindow.xaml.cs`: main tab-host window and interaction logic.
- `TabItemControl.xaml` + `TabItemControl.xaml.cs`: reusable tab UI component.
- `WindowPickerWindow.xaml` + `WindowPickerWindow.xaml.cs`: picker dialog for external windows.
- `ManagedWindow.cs`: tracked window state.
- `NativeMethods.cs`: Win32 P/Invoke declarations and constants.
- Generated output is in `bin/` and `obj/` (do not edit/commit manually).

## Build, Test, and Development Commands
- `dotnet restore`: restore NuGet packages.
- `dotnet build WindowzTabManager.csproj`: compile the app (verified in this repo).
- `dotnet run --project WindowzTabManager.csproj`: launch locally for manual verification.
- `dotnet run --project tests/WindowzTabManager.Tests`: run the tests (custom runner, not `dotnet test`). Opens real windows: run it in Windows Sandbox, see below.

## Coding Style & Naming Conventions
- Use 4-space indentation and standard C# brace style consistent with existing files.
- Keep file-scoped namespace style (`namespace WindowzTabManager;`).
- Use PascalCase for types/methods/properties/events.
- Use camelCase for locals/parameters.
- Use `_camelCase` for private fields (for example, `_tabs`, `_activeIndex`).
- Keep Win32 interop centralized in `NativeMethods.cs`; keep UI behavior in the related XAML code-behind file.
- Prefer concise comments; preserve nearby Japanese comments when editing those areas.

## Activation (foreground) — reconcile, don't interpret events

Windowz and the active managed window must act as one logical window, but Windows treats them as two unrelated
top-level windows of different processes. `MainWindow.Activation.cs` keeps them together with one rule:

- Every hint that the foreground may have changed (`EVENT_SYSTEM_FOREGROUND`, `EVENT_SYSTEM_MINIMIZEEND`,
  `WM_ACTIVATE`, `Activated`, a taskbar click, a 150 ms watch timer) only calls `RequestForegroundReconcile`.
- `ReconcileForeground` looks at the **current** `GetForegroundWindow()` and moves the state toward the target:
  active tab's app (or its dialog) → restore Windowz without activating it and put it directly behind;
  an inactive tab's app → switch to that tab; Windowz itself → hand the foreground to the app (or its modal dialog).
- Do not reintroduce event-age / time-window heuristics. `EVENT_SYSTEM_FOREGROUND` is not raised at all for some
  restore-from-minimized activations; level-triggered reconciliation recovers from missed or stale events.
- Never hand the foreground away while a mouse button is held on Windowz (tab drag, right-click), while a tab bar
  context menu is open (`_isTabBarMenuOpen`; it would close the menu), or while `_isDragging` /
  `_suppressManagedWindowPromotion`.

Rules for touching other processes' windows (each was a real bug):

- Never make synchronous cross-process calls from the UI thread: use `ShowWindowAsync` and `SWP_ASYNCWINDOWPOS`.
  `ShowWindow`/`SetWindowPos` wait for the target thread, so one hung app froze Windowz. Do not attach to the
  target thread except as the fallback in `ForceForegroundWindow`, and never to a hung one. A cross-process
  owner (`GWLP_HWNDPARENT`) was tried and rejected: it attaches the input queues, so a hung app freezes Windowz.
- Minimize inactive tabs only after the new tab has the foreground, with `SW_SHOWMINNOACTIVE`. `SW_MINIMIZE`
  activates "the next window", which sent the foreground to unrelated apps; it is used only if the window is
  still foreground. A minimized app stays "active without focus" in its own thread, so restoring it to the
  foreground must be `SW_RESTORE` done by the app's thread (`AllowSetForegroundWindow` + `ShowWindowAsync`),
  not `SetForegroundWindow` on an iconic window — otherwise its edit box never gets the keyboard focus.
- Do not `SetFocus` another process's window; the app restores its own focus on `WM_ACTIVATE`.
- Only take the foreground on an explicit activation or when the logical window is already foreground.
- Because placement is async, `CompleteSwitchWhenShown` finishes a tab switch when the new window is visible and
  `ScheduleLayoutVerification` re-applies the position if the app dropped it.

## Testing Guidelines
- `tests/WindowzTabManager.Tests` holds unit and integration tests; `Program.cs` lists every test, so add new ones there.
- `tests/WindowzTabManager.E2E` drives a real, isolated Windowz (`WINDOWZ_DATA_DIR`). Build with
  `dotnet build Windowz/WindowzTabManager.csproj -o <dir>` and `dotnet build tests/WindowzTabManager.E2E -c Release`, set
  `WINDOWZ_EXE=<dir>/WindowzTabManager.exe`, then run `WindowzTabManager.E2E.exe [name-filter] [repeat] > out.txt`.
- Suggested test naming: `MethodOrScenario_Condition_ExpectedResult`.
- For UI/interop changes, include manual test notes covering attach/switch/minimize/restore/close flows.

### Run window tests in Windows Sandbox

Always run anything that opens windows, moves the mouse or takes the foreground (the E2E harness, the integration
tests, launching Windowz to look at it, screenshots) inside Windows Sandbox, never on the user's desktop. On the
desktop it steals the mouse and focus from the user, and other programs taking the foreground make tests fail.
Building on the host is fine.

- Write a `.wsb` in a temporary folder. Map read-only: the Windowz build folder, the test build folder and
  `C:\Program Files\dotnet`. Map one writable folder for results. Disable networking and clipboard redirection.
- Its `LogonCommand` runs a script that sets `DOTNET_ROOT` and `WINDOWZ_EXE` to the mapped paths, writes test output,
  screenshots and `%TEMP%\WindowzE2E` logs to the results folder, creates a "done" file last and shuts the sandbox down.
- Only one sandbox can run at a time. If one is already running (`WindowsSandbox.exe`, `vmmemSandbox`), it belongs to
  other work: do not close it, wait for it to finish.
- If the sandbox is unavailable or a scenario cannot work in it, say so and ask the user before running on the desktop.

## Commit & Pull Request Guidelines
- Git history is not available in this workspace snapshot, so follow a clear imperative commit style (for example, `Fix tab activation after minimize`).
- Keep commits focused by concern and avoid mixing refactors with behavior changes.
- In each PR, include what changed and why.
- In each PR, include validation steps (`dotnet build`, manual checks).
- Include screenshot(s) for UI updates.
- Link the related issue/task when applicable.
