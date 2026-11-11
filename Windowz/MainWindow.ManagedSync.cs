using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WindowzTabManager;

public partial class MainWindow
{
    private delegate void ManagedWinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        ManagedWinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    private const uint EVENT_SYSTEM_FOREGROUND_M = 0x0003;
    private const uint EVENT_SYSTEM_MOVESIZESTART_M = 0x000A;
    private const uint EVENT_SYSTEM_MOVESIZEEND_M = 0x000B;
    private const uint EVENT_SYSTEM_MINIMIZESTART_M = 0x0016;
    private const uint EVENT_OBJECT_LOCATIONCHANGE_M = 0x800B;
    private const uint WINEVENT_OUTOFCONTEXT_M = 0x0000;
    private const int OBJID_WINDOW_M = 0;
    private const int ManagedWindowEventIgnoreDurationMs = 120;

    private IntPtr _managedWinEventHookMoveSize;
    private IntPtr _managedWinEventHookMinimize;
    private IntPtr _managedWinEventHookLocation;
    private ManagedWinEventDelegate? _managedWinEventProc;
    private IntPtr _managedSyncWindowHandle;
    private bool _managedWindowMoveOrSizeInProgress;
    private bool _isSyncingManagedWindowFromWind;
    private bool _isSyncingWindFromManagedWindow;
    private long _ignoreManagedWindowEventsUntilTick;

    private IntPtr _foregroundEventHook;
    private ManagedWinEventDelegate? _foregroundEventProc;
    // タスクバー系ウィンドウと Windowz 自プロセスを除いた最後のフォアグラウンドウィンドウ。
    // Shell_TrayWnd がタスクバークリック時に一瞬フォアグラウンドを取得する問題を回避するために使用。
    private IntPtr _lastNonTaskbarForegroundWindow;

    // タイル表示中: 非プライマリウィンドウのプロセスごとに追加したフックの一覧
    private readonly List<IntPtr> _tileExtraHooks = new();
    private readonly Dictionary<IntPtr, int> _tileWindowFractionIndex = new();
    // _tileExtraHooks を張ったときのプライマリウィンドウ（構成が変わったかの判定用）
    private IntPtr _tileExtraHooksPrimary;

    private void SetupForegroundActivationHook()
    {
        if (_foregroundEventHook != IntPtr.Zero)
            return;

        _foregroundEventProc = OnForegroundEventRaw;
        _foregroundEventHook = SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND_M,
            EVENT_SYSTEM_FOREGROUND_M,
            IntPtr.Zero,
            _foregroundEventProc,
            0,
            0,
            WINEVENT_OUTOFCONTEXT_M);
    }

    private void RemoveForegroundActivationHook()
    {
        if (_foregroundEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundEventHook);
            _foregroundEventHook = IntPtr.Zero;
        }
        _foregroundEventProc = null;
    }

    private void OnForegroundEventRaw(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero)
            return;

        UpdateHotkeyForegroundState(hwnd);

        if (hwnd != _mainWindowHandle &&
            !IsTaskbarClassName(NativeMethods.GetWindowClassName(hwnd)))
        {
            // Windowz 自プロセスのウィンドウ（コマンドパレット等）も除外する
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0 && pid != (uint)Environment.ProcessId)
                _lastNonTaskbarForegroundWindow = hwnd;
        }

        long eventTick = Environment.TickCount64;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => OnForegroundWindowChanged(hwnd, eventTick));
    }

    /// <summary>
    /// ホットキーは Windowz 自身か管理中のアプリ（そのダイアログを含む）が前面の間だけ有効にする。
    /// それ以外のアプリが前面のときに Ctrl+Tab 等を奪わないため。
    /// </summary>
    private void UpdateHotkeyForegroundState(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero)
            return;

        // タスクバーのクリックで一瞬だけ前面になる分は無視する（直後に本来の前面が来る）
        if (IsTaskbarClassName(NativeMethods.GetWindowClassName(foreground)))
            return;

        NativeMethods.GetWindowThreadProcessId(foreground, out uint pid);
        bool active =
            pid == (uint)Environment.ProcessId ||
            FindExternallyManagedTabForForegroundWindow(foreground) != null;

        _hotkeyManager.SetForegroundActive(active);
    }

    private void OnForegroundWindowChanged(IntPtr hwnd)
    {
        OnForegroundWindowChanged(hwnd, Environment.TickCount64);
    }

    private void OnForegroundWindowChanged(IntPtr hwnd, long eventTick)
    {
        if (_suppressManagedWindowPromotion || _isDragging)
            return;

        var matchingTab = FindExternallyManagedTabForForegroundWindow(hwnd);

        // OUTOFCONTEXT の WinEvent は Dispatcher に届くまでに古くなることがある。
        // 古いイベントで最小化中の Windowz を復元すると、タスクバー操作が反転する。
        // ただし managed タブのウィンドウについては、Windowz 自身の昇格処理が
        // 前景を奪い返しただけの場合があり、そこで破棄すると「非表示タブのアプリを
        // タスクバーからクリックしても切り替わらない」不具合になる。
        var currentForeground = NativeMethods.GetForegroundWindow();
        bool foregroundMatchesEvent =
            currentForeground == hwnd || IsInSameWindowGroup(currentForeground, hwnd);

        if (!ForegroundActivationPolicy.ShouldProcessForegroundEvent(
                foregroundMatchesEvent,
                matchingTab != null,
                hwnd == _mainWindowHandle,
                ForegroundActivationPolicy.FollowsRecentTaskbarClick(
                    eventTick,
                    _lastTaskbarClickTick),
                currentForeground == _mainWindowHandle,
                IsInSameWindowGroup(currentForeground, GetCurrentActiveManagedWindowHandle()),
                Environment.TickCount64 - eventTick))
        {
            ActivationLog.Write("ForegroundChg",
                $"skip stale event={ActivationLog.Describe(hwnd)} current={ActivationLog.Describe(currentForeground)}");
            return;
        }

        if (!foregroundMatchesEvent)
        {
            ActivationLog.Write("ForegroundChg",
                $"revive event={ActivationLog.Describe(hwnd)} current={ActivationLog.Describe(currentForeground)} " +
                $"ageMs={Environment.TickCount64 - eventTick}");
        }

        if (hwnd == _mainWindowHandle)
        {
            HandleWindowzForegroundEvent(allowForegroundOnActiveManagedWindow: !foregroundMatchesEvent);
            return;
        }

        if (matchingTab == null)
            return;

        ActivationLog.Write("ForegroundChg",
            $"fg={ActivationLog.Describe(hwnd)} matchedTab={matchingTab.DisplayTitle} " +
            $"isActiveTab={(matchingTab == _tabManager.ActiveTab)} windState={WindowState}");

        // ピン留め中: ピン留めタブのウィンドウがフォアグラウンドになっても
        // ActiveTab を変更しない。アクティブスロット(右/左半面)のアプリが
        // 最小化された際に OS がピン留めウィンドウへフォーカスを移すことがあり、
        // そのまま ActiveTab を上書きすると web/content タブ選択が失われる。
        if (_tabManager.PinnedHalf?.PinnedTab == matchingTab)
            return;

        bool isSameTab = matchingTab == _tabManager.ActiveTab;

        // フォアグラウンドになったのが managed window 本体ではなく、同プロセスの
        // ダイアログ・ポップアップかを判定する。ダイアログの場合は tab 切替も
        // activate も行わない。
        // タスクバー復帰や Alt+Tab では追跡している managed HWND ではなくその
        // root/owner 側が前景化されることがあり、これはダイアログではなく本体の
        // アクティブ化として扱う（ダイアログは owner から所有される側なので
        // IsRootOwnerOfManagedTabWindow には一致しない）。
        bool foregroundIsManagedWindow =
            FindExternallyManagedTabByHandle(hwnd) != null ||
            IsRootOwnerOfManagedTabWindow(hwnd, matchingTab);

        if (!isSameTab)
        {
            // ダイアログがフォアグラウンドになっても ActiveTab を切り替えない。
            // そうしないと ViewModel_PropertyChanged → UpdateManagedWindowLayout(activate:true)
            // でダイアログが managed window の裏に隠れてしまう。
            if (foregroundIsManagedWindow)
                _tabManager.ActiveTab = matchingTab;
        }

        RestoreWindowzForManagedForeground();

        if (!isSameTab)
            return;

        // フォアグラウンドになったのが managed window 本体ではなく、
        // 同プロセスのダイアログ・ポップアップの場合は activate をスキップする。
        // そうしないと SetWindowPos(HWND_TOP) でダイアログが managed window の裏に隠れ、
        // ForceForegroundWindow でフォーカスも奪われてボタン操作ができなくなる。
        if (!foregroundIsManagedWindow)
        {
            CancelManagedWindowPromotion();
            // _activeManagedWindowHandle を復元して次の位置更新で bringToFront=true
            // にならないよう防ぐ（MainWindow_Deactivated が IntPtr.Zero にリセット済み）
            if (_tabManager.TryGetExternallyManagedWindowHandle(matchingTab, out var mh) && mh != IntPtr.Zero)
                _activeManagedWindowHandle = mh;
            return;
        }

        // Same-tab foreground events include taskbar restores. Re-assert
        // activation after Windowz itself is restored because that restore
        // can otherwise steal foreground from the managed app.
        RequestManagedWindowPromotion("ForegroundChanged", DispatcherPriority.ApplicationIdle);
    }

    private Models.TabItem? FindExternallyManagedTabByHandle(IntPtr hwnd)
    {
        foreach (var tab in _tabManager.Tabs)
        {
            if (_tabManager.TryGetExternallyManagedWindowHandle(tab, out var handle) && handle == hwnd)
                return tab;
        }

        return null;
    }

    // 前景化した hwnd が、タブの managed window の root / root-owner ウィンドウ
    // 本体かを判定する。owner 側の前景化は managed window のアクティブ化と等価。
    // ダイアログ・ポップアップは所有される側 (owned window) であり root/owner
    // 自体とは一致しないため、ここでは false を返す。
    private bool IsRootOwnerOfManagedTabWindow(IntPtr hwnd, Models.TabItem tab)
    {
        if (hwnd == IntPtr.Zero)
            return false;

        if (!_tabManager.TryGetExternallyManagedWindowHandle(tab, out var managedHandle) ||
            managedHandle == IntPtr.Zero)
        {
            return false;
        }

        return hwnd == NormalizeRootWindowHandle(managedHandle) ||
               hwnd == NormalizeRootOwnerWindowHandle(managedHandle);
    }

    private Models.TabItem? FindExternallyManagedTabForForegroundWindow(IntPtr hwnd)
    {
        var exactMatch = FindExternallyManagedTabByHandle(hwnd);
        if (exactMatch != null)
            return exactMatch;

        // タスクバー復帰や Alt+Tab では、追跡しているトップレベル HWND ではなく
        // その owner/popup 側が前景化されることがある。root-owner で突き合わせて
        // どの管理タブに属する前景化かを判定する。
        var normalizedForegroundHandle = NormalizeRootOwnerWindowHandle(hwnd);
        if (normalizedForegroundHandle == IntPtr.Zero)
            return null;

        foreach (var tab in _tabManager.Tabs)
        {
            if (!_tabManager.TryGetExternallyManagedWindowHandle(tab, out var managedHandle) ||
                managedHandle == IntPtr.Zero)
            {
                continue;
            }

            if (managedHandle == normalizedForegroundHandle ||
                NormalizeRootOwnerWindowHandle(managedHandle) == normalizedForegroundHandle)
            {
                return tab;
            }
        }

        return null;
    }

    private void ScheduleForegroundWindowRecheck()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (_suppressManagedWindowPromotion || _isDragging)
                return;

            var foregroundWindow = NativeMethods.GetForegroundWindow();
            if (foregroundWindow == IntPtr.Zero || foregroundWindow == _mainWindowHandle)
                return;

            OnForegroundWindowChanged(foregroundWindow);
        });
    }

    private void EnsureManagedWindowSyncHooks(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
            return;

        if (_managedSyncWindowHandle == handle &&
            (_managedWinEventHookMoveSize != IntPtr.Zero ||
             _managedWinEventHookMinimize != IntPtr.Zero ||
             _managedWinEventHookLocation != IntPtr.Zero))
        {
            return;
        }

        RemoveManagedWindowSyncHooks();

        NativeMethods.GetWindowThreadProcessId(handle, out uint processId);
        if (processId == 0)
            return;

        _managedSyncWindowHandle = handle;
        _managedWinEventProc = ManagedWindowWinEventCallback;

        _managedWinEventHookMoveSize = SetWinEventHook(
            EVENT_SYSTEM_MOVESIZESTART_M,
            EVENT_SYSTEM_MOVESIZEEND_M,
            IntPtr.Zero,
            _managedWinEventProc,
            processId,
            0,
            WINEVENT_OUTOFCONTEXT_M);

        _managedWinEventHookMinimize = SetWinEventHook(
            EVENT_SYSTEM_MINIMIZESTART_M,
            EVENT_SYSTEM_MINIMIZESTART_M,
            IntPtr.Zero,
            _managedWinEventProc,
            processId,
            0,
            WINEVENT_OUTOFCONTEXT_M);

        _managedWinEventHookLocation = SetWinEventHook(
            EVENT_OBJECT_LOCATIONCHANGE_M,
            EVENT_OBJECT_LOCATIONCHANGE_M,
            IntPtr.Zero,
            _managedWinEventProc,
            processId,
            0,
            WINEVENT_OUTOFCONTEXT_M);
    }

    private void RemoveManagedWindowSyncHooks()
    {
        if (_managedWinEventHookMoveSize != IntPtr.Zero)
        {
            UnhookWinEvent(_managedWinEventHookMoveSize);
            _managedWinEventHookMoveSize = IntPtr.Zero;
        }

        if (_managedWinEventHookMinimize != IntPtr.Zero)
        {
            UnhookWinEvent(_managedWinEventHookMinimize);
            _managedWinEventHookMinimize = IntPtr.Zero;
        }

        if (_managedWinEventHookLocation != IntPtr.Zero)
        {
            UnhookWinEvent(_managedWinEventHookLocation);
            _managedWinEventHookLocation = IntPtr.Zero;
        }

        // タイル追加フックも解除してから null 化する
        RemoveTileExtraHooks();

        _managedWinEventProc = null;
        _managedSyncWindowHandle = IntPtr.Zero;
        _managedWindowMoveOrSizeInProgress = false;
    }

    private void SetupTileExtraHooks(IReadOnlyList<(IntPtr Handle, int FractionIndex)> tileWindows)
    {
        // レイアウト更新（ウィンドウの移動・リサイズ中は連続で来る）のたびにフックを
        // 外して付け直すと、その隙間のイベントを取りこぼすうえ無駄に重い。構成が同じなら何もしない。
        if (_tileExtraHooksPrimary == _managedSyncWindowHandle &&
            _tileWindowFractionIndex.Count == tileWindows.Count &&
            tileWindows.All(w =>
                _tileWindowFractionIndex.TryGetValue(w.Handle, out int index) && index == w.FractionIndex))
        {
            return;
        }

        RemoveTileExtraHooks();
        _tileExtraHooksPrimary = _managedSyncWindowHandle;
        foreach (var (h, idx) in tileWindows)
            _tileWindowFractionIndex[h] = idx;

        if (_managedWinEventProc == null) return;

        // プライマリウィンドウのプロセスは EnsureManagedWindowSyncHooks で既にカバー済み。
        // 異なるプロセスのウィンドウに対して MOVESIZESTART/END・LOCATIONCHANGE・MINIMIZESTART の
        // プロセス別フックを追加する。
        NativeMethods.GetWindowThreadProcessId(_managedSyncWindowHandle, out uint primaryPid);
        var hookedPids = new HashSet<uint> { primaryPid };

        foreach (var (handle, _) in tileWindows)
        {
            if (handle == _managedSyncWindowHandle) continue;

            NativeMethods.GetWindowThreadProcessId(handle, out uint pid);
            if (pid == 0 || !hookedPids.Add(pid)) continue;

            void AddHook(uint eMin, uint eMax)
            {
                var h = SetWinEventHook(eMin, eMax, IntPtr.Zero, _managedWinEventProc, pid, 0, WINEVENT_OUTOFCONTEXT_M);
                if (h != IntPtr.Zero) _tileExtraHooks.Add(h);
            }

            AddHook(EVENT_SYSTEM_MOVESIZESTART_M, EVENT_SYSTEM_MOVESIZEEND_M);
            AddHook(EVENT_SYSTEM_MINIMIZESTART_M, EVENT_SYSTEM_MINIMIZESTART_M);
            AddHook(EVENT_OBJECT_LOCATIONCHANGE_M, EVENT_OBJECT_LOCATIONCHANGE_M);
        }
    }

    private void RemoveTileExtraHooks()
    {
        foreach (var h in _tileExtraHooks)
            if (h != IntPtr.Zero) UnhookWinEvent(h);
        _tileExtraHooks.Clear();
        _tileWindowFractionIndex.Clear();
        _tileExtraHooksPrimary = IntPtr.Zero;
    }

    private void ManagedWindowWinEventCallback(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        bool isPrimary = _managedSyncWindowHandle != IntPtr.Zero && hwnd == _managedSyncWindowHandle;

        if (isPrimary)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Send, () => OnManagedWindowEvent(eventType, hwnd, idObject));
            return;
        }

        // 追加フック経由: プライマリ以外のタイルウィンドウのイベントを処理する
        if (_tileWindowFractionIndex.ContainsKey(hwnd))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Send, () => OnTileWindowEvent(eventType, hwnd, idObject));
        }
    }

    private void OnTileWindowEvent(uint eventType, IntPtr hwnd, int idObject)
    {
        if (!_tileWindowFractionIndex.ContainsKey(hwnd)) return;

        switch (eventType)
        {
            case EVENT_SYSTEM_MOVESIZESTART_M:
                if (_isSyncingManagedWindowFromWind ||
                    Environment.TickCount64 <= _ignoreManagedWindowEventsUntilTick)
                    return;
                _managedWindowMoveOrSizeInProgress = true;
                return;

            case EVENT_SYSTEM_MOVESIZEEND_M:
                if (_isSyncingManagedWindowFromWind ||
                    Environment.TickCount64 <= _ignoreManagedWindowEventsUntilTick)
                    return;
                _managedWindowMoveOrSizeInProgress = false;
                if (NativeMethods.IsZoomed(hwnd))
                {
                    HandleManagedWindowMaximize(hwnd);
                    return;
                }
                SyncWindFromTileWindow(hwnd);
                return;

            case EVENT_SYSTEM_MINIMIZESTART_M:
                if (_isSyncingManagedWindowFromWind) return;
                if (WindowState != WindowState.Minimized)
                {
                    _isSyncingWindFromManagedWindow = true;
                    try { WindowState = WindowState.Minimized; }
                    finally { _isSyncingWindFromManagedWindow = false; }
                }
                return;

            case EVENT_OBJECT_LOCATIONCHANGE_M:
                if (_isSyncingManagedWindowFromWind ||
                    Environment.TickCount64 <= _ignoreManagedWindowEventsUntilTick)
                    return;
                if (idObject != OBJID_WINDOW_M) return;
                if (NativeMethods.IsZoomed(hwnd))
                {
                    HandleManagedWindowMaximize(hwnd);
                    return;
                }
                if (!_managedWindowMoveOrSizeInProgress && !NativeMethods.IsIconic(hwnd))
                    SyncWindFromTileWindow(hwnd);
                return;

        }
    }

    private void OnManagedWindowEvent(uint eventType, IntPtr hwnd, int idObject)
    {
        if (_managedSyncWindowHandle == IntPtr.Zero || hwnd != _managedSyncWindowHandle)
            return;

        switch (eventType)
        {
            case EVENT_SYSTEM_MOVESIZESTART_M:
                if (_isSyncingManagedWindowFromWind ||
                    Environment.TickCount64 <= _ignoreManagedWindowEventsUntilTick)
                {
                    return;
                }

                _managedWindowMoveOrSizeInProgress = true;
                return;

            case EVENT_SYSTEM_MOVESIZEEND_M:
                if (_isSyncingManagedWindowFromWind ||
                    Environment.TickCount64 <= _ignoreManagedWindowEventsUntilTick)
                {
                    return;
                }

                _managedWindowMoveOrSizeInProgress = false;
                SyncWindFromManagedWindow();
                return;

            case EVENT_SYSTEM_MINIMIZESTART_M:
                if (_isSyncingManagedWindowFromWind)
                {
                    return;
                }

                // Mirror managed app minimize intent onto Windowz minimize.
                if (WindowState != WindowState.Minimized)
                {
                    _isSyncingWindFromManagedWindow = true;
                    try
                    {
                        WindowState = WindowState.Minimized;
                    }
                    finally
                    {
                        _isSyncingWindFromManagedWindow = false;
                    }
                }
                return;

            case EVENT_OBJECT_LOCATIONCHANGE_M:
                if (_isSyncingManagedWindowFromWind ||
                    Environment.TickCount64 <= _ignoreManagedWindowEventsUntilTick)
                {
                    return;
                }

                if (idObject != OBJID_WINDOW_M)
                    return;

                if (NativeMethods.IsZoomed(hwnd))
                {
                    HandleManagedWindowMaximize(hwnd);
                    return;
                }

                if (_managedWindowMoveOrSizeInProgress || !NativeMethods.IsIconic(_managedSyncWindowHandle))
                    SyncWindFromManagedWindow();
                return;
        }
    }

    private void HandleManagedWindowMaximize(IntPtr hwnd)
    {
        if (TryDetachMaximizedTileWindow(hwnd))
            return;

        // External managed windows must not remain maximized.
        // Immediately cancel their maximize, then toggle Windowz maximize state.
        RestoreManagedWindowSilently(hwnd, ManagedWindowEventIgnoreDurationMs * 3);

        _isSyncingWindFromManagedWindow = true;
        try
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }
        finally
        {
            _isSyncingWindFromManagedWindow = false;
        }

        // Re-apply once after maximize layout settles and once at idle to beat late Z-order updates.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            UpdateManagedWindowLayout(activate: false);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => UpdateManagedWindowLayout(activate: false));
        });
    }

    private bool TryDetachMaximizedTileWindow(IntPtr hwnd)
    {
        var tab = FindExternallyManagedTabByHandle(hwnd);
        if (tab?.TileLayout == null)
            return false;

        // タイル中は対象タブだけを外し、Windowz 最大化状態の単独表示に切り替える。
        RestoreManagedWindowSilently(hwnd, ManagedWindowEventIgnoreDurationMs * 3);

        if (!_tabManager.DetachTabFromTile(tab))
            return false;

        _managedWindowMoveOrSizeInProgress = false;
        RemoveTileExtraHooks();

        _tabManager.ActiveTab = tab;

        _isSyncingWindFromManagedWindow = true;
        try
        {
            if (WindowState != WindowState.Maximized)
                WindowState = WindowState.Maximized;
        }
        finally
        {
            _isSyncingWindFromManagedWindow = false;
        }

        _viewModel.StatusMessage = $"タイル表示を解除: {tab.DisplayTitle}";

        UpdateManagedWindowLayout(activate: true);
        Dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            () => UpdateManagedWindowLayout(activate: false));

        return true;
    }

    private void RestoreManagedWindowSilently(IntPtr hwnd, int ignoreDurationMs = ManagedWindowEventIgnoreDurationMs)
    {
        if (hwnd == IntPtr.Zero)
            return;

        RunManagedWindowSync(() => NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE), ignoreDurationMs);
    }

    private void RunManagedWindowSync(Action action, int ignoreDurationMs = 0)
    {
        if (ignoreDurationMs > 0)
        {
            _ignoreManagedWindowEventsUntilTick =
                Environment.TickCount64 + Math.Max(ignoreDurationMs, ManagedWindowEventIgnoreDurationMs);
        }

        _isSyncingManagedWindowFromWind = true;
        try
        {
            action();
        }
        finally
        {
            _isSyncingManagedWindowFromWind = false;
        }
    }

    private void SyncWindFromManagedWindow()
    {
        if (_managedSyncWindowHandle == IntPtr.Zero)
            return;

        if (_viewModel.IsWindowPickerOpen ||
            _viewModel.IsCommandPaletteOpen ||
            _viewModel.IsContentTabActive ||
            _viewModel.IsWebTabActive)
        {
            return;
        }

        // タイル・ピン留め半面: ドラッグ操作中はスキップ（MOVESIZEEND 後に同期する）
        var tile = _viewModel.SelectedTab?.TileLayout;
        if (tile != null && _managedWindowMoveOrSizeInProgress)
            return;

        var pinnedHalf = _tabManager.PinnedHalf;
        bool isPinnedHalfActive = pinnedHalf != null && _viewModel.SelectedTab != pinnedHalf.PinnedTab;
        if (isPinnedHalfActive && _managedWindowMoveOrSizeInProgress)
            return;

        if (!NativeMethods.IsWindow(_managedSyncWindowHandle))
        {
            RemoveManagedWindowSyncHooks();
            return;
        }

        bool isMinimized = NativeMethods.IsIconic(_managedSyncWindowHandle);
        bool isMaximized = NativeMethods.IsZoomed(_managedSyncWindowHandle);

        if (isMaximized)
        {
            HandleManagedWindowMaximize(_managedSyncWindowHandle);
            return;
        }

        _isSyncingWindFromManagedWindow = true;
        bool movedWindowz = false;
        bool resizedWindowz = false;
        try
        {
            if (isMinimized)
            {
                if (WindowState != WindowState.Minimized)
                    WindowState = WindowState.Minimized;
                return;
            }

            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;

            if (!NativeMethods.TryGetVisibleWindowRect(_managedSyncWindowHandle, out var managedRect))
                return;

            if (!TryGetManagedWindowOffsets(
                    out double dpiScaleX,
                    out double dpiScaleY,
                    out double offsetXPx,
                    out double offsetYPx,
                    out double frameExtraWidthDip,
                    out double frameExtraHeightDip))
            {
                return;
            }

            double nextLeft = managedRect.Left - offsetXPx;
            double nextTop  = managedRect.Top  - offsetYPx;

            const double epsilon = 0.5;

            if (tile != null &&
                _tileWindowFractionIndex.TryGetValue(_managedSyncWindowHandle, out int primaryFracIdx))
            {
                // タイル表示中: 監視ウィンドウの割合から Windowz の位置・サイズを逆算
                var fractions = tile.GetLayoutFractions();
                if (primaryFracIdx < fractions.Length)
                {
                    var f = fractions[primaryFracIdx];
                    GetTileSlotGapInsets(
                        f,
                        TileSplitterGapDip * dpiScaleX,
                        TileSplitterGapDip * dpiScaleY,
                        out double leftGap,
                        out double topGap,
                        out double rightGap,
                        out double bottomGap);

                    double nextContainerWidthPx = WindowHostContainer.ActualWidth * dpiScaleX;
                    double nextContainerHeightPx = WindowHostContainer.ActualHeight * dpiScaleY;

                    if (f.Width > 0)
                        nextContainerWidthPx = (managedRect.Width + leftGap + rightGap) / f.Width;

                    if (f.Height > 0)
                        nextContainerHeightPx = (managedRect.Height + topGap + bottomGap) / f.Height;

                    nextLeft -= leftGap + f.Left * nextContainerWidthPx;
                    nextTop  -= topGap  + f.Top  * nextContainerHeightPx;
                    if (Math.Abs(Left - nextLeft) > epsilon) { Left = nextLeft; movedWindowz = true; }
                    if (Math.Abs(Top  - nextTop)  > epsilon) { Top  = nextTop;  movedWindowz = true; }

                    if (f.Width > 0)
                    {
                        double nextW = Math.Max(MinWidth, nextContainerWidthPx / dpiScaleX + frameExtraWidthDip);
                        if (Math.Abs(Width - nextW) > epsilon) { Width = nextW; movedWindowz = true; resizedWindowz = true; }
                    }
                    if (f.Height > 0)
                    {
                        double nextH = Math.Max(MinHeight, nextContainerHeightPx / dpiScaleY + frameExtraHeightDip);
                        if (Math.Abs(Height - nextH) > epsilon) { Height = nextH; movedWindowz = true; resizedWindowz = true; }
                    }
                }
            }
            else if (isPinnedHalfActive)
            {
                // ピン留め半面: アクティブスロット (fractions[1]) の割合から Windowz の位置・サイズを逆算
                // else ブランチ (シングルウィンドウ想定) に落ちると、アクティブウィンドウの
                // 幅 = コンテンツエリア半分を全幅と誤認し Windowz が縮小・誤移動する。
                var pinnedFractions = pinnedHalf!.GetLayoutFractions();
                var f = pinnedFractions[1];
                GetTileSlotGapInsets(
                    f,
                    TileSplitterGapDip * dpiScaleX,
                    TileSplitterGapDip * dpiScaleY,
                    out double leftGap,
                    out double topGap,
                    out double rightGap,
                    out double bottomGap);

                double nextContainerWidthPx = WindowHostContainer.ActualWidth * dpiScaleX;
                double nextContainerHeightPx = WindowHostContainer.ActualHeight * dpiScaleY;

                if (f.Width > 0)
                    nextContainerWidthPx = (managedRect.Width + leftGap + rightGap) / f.Width;

                if (f.Height > 0)
                    nextContainerHeightPx = (managedRect.Height + topGap + bottomGap) / f.Height;

                nextLeft -= leftGap + f.Left * nextContainerWidthPx;
                nextTop  -= topGap  + f.Top  * nextContainerHeightPx;
                if (Math.Abs(Left - nextLeft) > epsilon) { Left = nextLeft; movedWindowz = true; }
                if (Math.Abs(Top  - nextTop)  > epsilon) { Top  = nextTop;  movedWindowz = true; }

                if (f.Width > 0)
                {
                    double nextW = Math.Max(MinWidth, nextContainerWidthPx / dpiScaleX + frameExtraWidthDip);
                    if (Math.Abs(Width - nextW) > epsilon) { Width = nextW; movedWindowz = true; resizedWindowz = true; }
                }
                if (f.Height > 0)
                {
                    double nextH = Math.Max(MinHeight, nextContainerHeightPx / dpiScaleY + frameExtraHeightDip);
                    if (Math.Abs(Height - nextH) > epsilon) { Height = nextH; movedWindowz = true; resizedWindowz = true; }
                }
            }
            else
            {
                if (Math.Abs(Left - nextLeft) > epsilon) { Left = nextLeft; movedWindowz = true; }
                if (Math.Abs(Top  - nextTop)  > epsilon) { Top  = nextTop;  movedWindowz = true; }

                double nextContainerWidthDip  = managedRect.Width  / dpiScaleX;
                double nextContainerHeightDip = managedRect.Height / dpiScaleY;
                double nextWidth  = Math.Max(MinWidth,  nextContainerWidthDip  + frameExtraWidthDip);
                double nextHeight = Math.Max(MinHeight, nextContainerHeightDip + frameExtraHeightDip);
                if (Math.Abs(Width  - nextWidth)  > epsilon) Width  = nextWidth;
                if (Math.Abs(Height - nextHeight) > epsilon) Height = nextHeight;
            }
        }
        finally
        {
            _isSyncingWindFromManagedWindow = false;
        }

        // タイル/ピン留め半面: Windowz が移動/リサイズした場合、他のウィンドウを再配置する
        if ((tile != null || isPinnedHalfActive) && movedWindowz)
        {
            UpdateManagedWindowLayout(activate: false, positionOnlyUpdate: !resizedWindowz);
        }
    }

    // グローバルフック経由で捕捉した非プライマリタイルウィンドウのドラッグ完了時に呼ぶ
    private void SyncWindFromTileWindow(IntPtr hwnd)
    {
        if (!_tileWindowFractionIndex.TryGetValue(hwnd, out int fractionIdx)) return;

        var tile = _viewModel.SelectedTab?.TileLayout;
        var pinnedHalf = _tabManager.PinnedHalf;
        bool isPinnedHalfContext = tile == null &&
            pinnedHalf != null &&
            _viewModel.SelectedTab != pinnedHalf.PinnedTab;

        if (tile == null && !isPinnedHalfContext) return;

        if (_viewModel.IsWindowPickerOpen || _viewModel.IsCommandPaletteOpen ||
            _viewModel.IsContentTabActive || _viewModel.IsWebTabActive)
            return;

        if (!NativeMethods.IsWindow(hwnd)) return;
        if (NativeMethods.IsZoomed(hwnd))
        {
            HandleManagedWindowMaximize(hwnd);
            return;
        }

        if (!NativeMethods.TryGetVisibleWindowRect(hwnd, out var rect)) return;

        var fractions = tile != null
            ? tile.GetLayoutFractions()
            : pinnedHalf!.GetLayoutFractions();
        if (fractionIdx >= fractions.Length) return;

        if (!TryGetManagedWindowOffsets(
                out double dpiScaleX, out double dpiScaleY,
                out double offsetXPx, out double offsetYPx,
                out double frameExtraWidthDip, out double frameExtraHeightDip))
            return;

        var f = fractions[fractionIdx];
        GetTileSlotGapInsets(
            f,
            TileSplitterGapDip * dpiScaleX,
            TileSplitterGapDip * dpiScaleY,
            out double leftGap,
            out double topGap,
            out double rightGap,
            out double bottomGap);

        double nextContainerWidthPx = f.Width > 0
            ? (rect.Width + leftGap + rightGap) / f.Width
            : WindowHostContainer.ActualWidth * dpiScaleX;
        double nextContainerHeightPx = f.Height > 0
            ? (rect.Height + topGap + bottomGap) / f.Height
            : WindowHostContainer.ActualHeight * dpiScaleY;

        double nextLeft = rect.Left - offsetXPx - leftGap - f.Left * nextContainerWidthPx;
        double nextTop  = rect.Top  - offsetYPx - topGap  - f.Top  * nextContainerHeightPx;

        const double epsilon = 0.5;
        bool moved = false;
        bool resized = false;
        _isSyncingWindFromManagedWindow = true;
        try
        {
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            if (Math.Abs(Left - nextLeft) > epsilon) { Left = nextLeft; moved = true; }
            if (Math.Abs(Top  - nextTop)  > epsilon) { Top  = nextTop;  moved = true; }

            // フラクションから Windowz サイズを逆算
            if (f.Width > 0)
            {
                double nextW = Math.Max(MinWidth, nextContainerWidthPx / dpiScaleX + frameExtraWidthDip);
                if (Math.Abs(Width - nextW) > epsilon) { Width = nextW; moved = true; resized = true; }
            }
            if (f.Height > 0)
            {
                double nextH = Math.Max(MinHeight, nextContainerHeightPx / dpiScaleY + frameExtraHeightDip);
                if (Math.Abs(Height - nextH) > epsilon) { Height = nextH; moved = true; resized = true; }
            }
        }
        finally
        {
            _isSyncingWindFromManagedWindow = false;
        }

        // サイズ変更時は positionOnlyUpdate: false にして Web タブも再計算させる
        if (moved)
            UpdateManagedWindowLayout(activate: false, positionOnlyUpdate: !resized);
    }

    private bool TryGetManagedWindowOffsets(
        out double dpiScaleX,
        out double dpiScaleY,
        out double offsetXPx,
        out double offsetYPx,
        out double frameExtraWidthDip,
        out double frameExtraHeightDip)
    {
        dpiScaleX = 1.0;
        dpiScaleY = 1.0;
        offsetXPx = 0;
        offsetYPx = 0;
        frameExtraWidthDip = 0;
        frameExtraHeightDip = 0;

        double containerWidthDip = WindowHostContainer.ActualWidth;
        double containerHeightDip = WindowHostContainer.ActualHeight;
        if (containerWidthDip <= 0 || containerHeightDip <= 0)
            return false;

        var source = PresentationSource.FromVisual(this);
        dpiScaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        dpiScaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        var containerOffsetDip = WindowHostContainer.TranslatePoint(new Point(0, 0), this);
        offsetXPx = containerOffsetDip.X * dpiScaleX;
        offsetYPx = containerOffsetDip.Y * dpiScaleY;

        frameExtraWidthDip = ActualWidth - containerWidthDip;
        frameExtraHeightDip = ActualHeight - containerHeightDip;
        return true;
    }
}
