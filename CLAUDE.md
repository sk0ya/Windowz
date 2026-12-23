# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build & Run

```bash
# Restore packages
dotnet restore Windowz/WindowzTabManager.csproj

# Build
dotnet build Windowz/WindowzTabManager.csproj

# Run
dotnet run --project Windowz/WindowzTabManager.csproj

# Tests (custom runner, not xUnit — Program.cs lists every test; add new ones there)
dotnet run --project tests/WindowzTabManager.Tests

# E2E tests: launch a real, isolated Windowz (WINDOWZ_DATA_DIR) with two out-of-process test apps and drive
# tab clicks, taskbar-equivalent activation, minimize/restore, owned dialogs and a hung app. Moves the mouse.
# Build Windowz to a separate folder first (bin/Debug is usually locked by the Windowz you are using).
dotnet build Windowz/WindowzTabManager.csproj -o <dir>
dotnet build tests/WindowzTabManager.E2E -c Release
WINDOWZ_EXE=<dir>/WindowzTabManager.exe tests/WindowzTabManager.E2E/bin/Release/net8.0-windows/WindowzTabManager.E2E.exe [name-filter] [repeat] > out.txt
```

The E2E harness is a WinExe (no console window to steal the foreground), so redirect its output to a file.
On failure it prints the z-order and the path of that run's `activation.log`. Don't run other window-creating
tests at the same time.

The integration tests create real Win32 windows. A few of them call `SetForegroundWindow`, which Windows refuses
while another process holds the foreground lock (e.g. when run from a background session), so a foreground-related
failure there is environmental. If a running Windowz locks `bin/`, build to another folder with `-o <dir>`.

All source lives under `Windowz/`. The `CodeSample/` directory is excluded from the build (see `.csproj`).

## Architecture Overview

Windowz is a WPF (.NET 8) tab manager that embeds arbitrary Windows applications as "tabs" **without** using `SetParent`. Instead it uses `SetWindowPos` to move and resize managed windows so they visually align with the content area of the Windowz container window.

### Dependency Injection

`App.xaml.cs` sets up a `Microsoft.Extensions.DependencyInjection` container. All services and view-models are registered as singletons. Use `App.GetService<T>()` to resolve from outside the DI graph.

Key singletons registered:

| Type | Role |
|---|---|
| `WindowManager` | Enumerate desktop windows; move/show/hide/restore managed windows via Win32 |
| `TabManager` | Owns `ObservableCollection<TabItem>` and `TabGroup` state; routes add/remove/close operations |
| `SettingsManager` | Reads and writes `AppSettings` (JSON on disk); raises change events |
| `HotkeyManager` | Registers/unregisters global hotkeys via `WM_HOTKEY` |
| `ProcessTracker` | Tracks PIDs launched by startup config for cleanup on exit |
| `WebViewEnvironmentService` | Shared WebView2 environment for all web tabs |
| `MainViewModel` | Bridge between `TabManager`/`HotkeyManager` and the UI; owns overlay open/close state |

### Tab Types

`TabItem` has three mutually exclusive modes, determined by its properties:

- **Embedded window tab** — `Window != null`, `ContentKey == null`, `WebUrl == null`. The real Win32 window is moved/shown over the `WindowHostContainer` area.
- **Content tab** — `ContentKey != null` (e.g. `"GeneralSettings"`). A WPF `Page` is displayed inside the container. Settings tab is the primary example.
- **Web tab** — `WebUrl != null`. A `WebTabControl` (WebView2 wrapper) is displayed.

### Window Embedding Strategy

`WindowManager.TryManageWindow` saves the target window's original rect and state. When a tab is activated, `MainWindow.UpdateManagedWindowLayout` calls `WindowManager.ActivateManagedWindow` with pixel-precise coordinates derived from `WindowHostContainer.TranslatePoint` + DPI scale. Inactive managed windows are minimized (not hidden) so the taskbar still shows them — except windows hidden from the taskbar (`HideFromTaskbar`), which are `SW_HIDE`d. `TryManageWindow` records the original `WINDOWPLACEMENT` (not `GetWindowRect`, which is meaningless while minimized/maximized) and `ReleaseManagedWindow` restores it.

### Exit and process termination

Closing windows on exit (`CloseWindowsOnExit`) posts `WM_CLOSE` and force-kills only processes that have **no other visible top-level window** (`TabManager.CanForceKillAfterClose`). Folder windows live in the shell's `explorer.exe`, and Chrome/Excel host many windows in one process — killing by PID took the taskbar or unrelated windows down with it. The exit wait watches the *windows* closing, not the process exiting. On sign-out/shutdown (`SessionEnding`; `Closing` is not raised) Windowz only releases windows and never kills. A startup app whose own window was not found and that adopted a pre-existing window is marked `IsAdoptedExistingWindow` and is not closed as a "startup" app.

### Activation (foreground) — reconcile, don't interpret events

Windowz and the active managed window must act as one logical window, but Windows treats them as two unrelated
top-level windows of different processes. `MainWindow.Activation.cs` keeps them together with one rule:

- Every hint that the foreground may have changed (`EVENT_SYSTEM_FOREGROUND`, `EVENT_SYSTEM_MINIMIZEEND`,
  `WM_ACTIVATE`, `Activated`, a taskbar click, a 150 ms watch timer) only calls `RequestForegroundReconcile`.
- `ReconcileForeground` looks at the **current** `GetForegroundWindow()` and moves the state toward the target:
  active tab's app (or its dialog) → restore Windowz without activating it and put it directly behind;
  an inactive tab's app → switch to that tab; Windowz itself → hand the foreground to the app (or its modal dialog).
- Do not reintroduce event-age / time-window heuristics. `EVENT_SYSTEM_FOREGROUND` is not raised at all for some
  restore-from-minimized activations; level-triggered reconciliation recovers from missed or stale events.
- Never hand the foreground away while the left button is held on Windowz (tab drag), or while `_isDragging` /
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

### Hotkeys

`RegisterHotKey` is system-wide, so `HotkeyManager` keeps hotkeys registered with the OS only while Windowz or a managed window (or its dialog) is foreground (`SetForegroundActive`, driven by the foreground WinEvent hook), and while not recording a key in settings (`SetSuspendedForRecording`).

`MainWindow` hooks `WndProc` via `HwndSource` to:
- Remove the DWM accent border (`WM_NCCALCSIZE`).
- Enable full 8-direction native resize hit-testing (`WM_NCHITTEST`).
- Detect when a managed window moves/resizes itself and sync Windowz's position back.

### MainWindow Partial Classes

`MainWindow` is split across several partial files to keep concerns separate:

| File | Contents |
|---|---|
| `MainWindow.xaml.cs` | Core lifecycle, shutdown logic, `UpdateManagedWindowLayout` |
| `MainWindow.Layout.cs` | `ApplyTabHeaderPosition` — dynamically rewires the Grid for Top/Bottom/Left/Right tab bar positions |
| `MainWindow.Interop.cs` | `WndProc` hook, `WM_NCHITTEST` resize logic |
| `MainWindow.ManagedSync.cs` | `WinEventHook` that detects when a managed window moves and re-syncs Windowz |
| `MainWindow.TabHandlers.cs` | Tab click, close, drag-drop handlers |
| `MainWindow.TabDrag.cs` | Tab drag-reorder logic |
| `MainWindow.Input.cs` | Mouse/keyboard input handlers |
| `MainWindow.Overlay.cs` | Window Picker and Command Palette overlay open/close |
| `MainWindow.ViewState.cs` | View state helpers (content tab display, web tab display) |
| `MainWindow.SettingsTab.cs` | Settings tab navigation |

### Services Partial Classes

`TabManager` is also split:
- `TabManager.cs` — core add/remove/close/select logic.
- `TabManager.Lifecycle.cs` — startup embedding, cleanup on exit.
- `TabManager.Groups.cs` — tab group management.
- `TabManager.GlobalHook.cs` — auto-embed new windows option.

### Settings

`AppSettings` (JSON, managed by `SettingsManager`) is the single settings model. Notable fields:
- `TabHeaderPosition` — `"Top"` / `"Bottom"` / `"Left"` / `"Right"`
- `EmbedCloseAction` — `"CloseApp"` / `"ReleaseEmbed"` / `"CloseWind"`
- `CloseWindowsOnExit` — `"None"` / `"All"` / `"StartupOnly"`
- `AutoEmbedNewWindows` — install a global `WinEventHook` to auto-capture new windows
- `StartupApplications` — list of executables to launch and embed at startup

### Coding Conventions

- File-scoped namespaces (`namespace WindowzTabManager;`).
- `_camelCase` for private fields; PascalCase for everything public.
- All Win32 P/Invoke centralized in `NativeMethods.cs`.
- CommunityToolkit.Mvvm `[ObservableProperty]` generates observable properties via source generators — avoid manually writing `INotifyPropertyChanged` boilerplate.
- WPF-UI (`Wpf.Ui`) provides the dark-theme controls and `SymbolRegular` icon enum.
- Preserve existing Japanese comments when editing files that contain them.
