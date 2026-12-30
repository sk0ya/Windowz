using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WindowzTabManager.Models;

namespace WindowzTabManager;

public partial class MainWindow
{
    private enum ManagedWindowLayoutMode
    {
        None,
        SingleWindow,
        Tile,
        PinnedHalf
    }

    private readonly record struct ManagedWindowLayoutTarget(
        ManagedWindowLayoutMode Mode,
        TileLayout? Tile,
        PinnedHalfLayout? PinnedHalf,
        IntPtr Handle)
    {
        public static ManagedWindowLayoutTarget None => new(ManagedWindowLayoutMode.None, null, null, IntPtr.Zero);

        public static ManagedWindowLayoutTarget ForSingleWindow(IntPtr handle) =>
            new(ManagedWindowLayoutMode.SingleWindow, null, null, handle);

        public static ManagedWindowLayoutTarget ForTile(TileLayout tile) =>
            new(ManagedWindowLayoutMode.Tile, tile, null, IntPtr.Zero);

        public static ManagedWindowLayoutTarget ForPinnedHalf(PinnedHalfLayout pinnedHalf) =>
            new(ManagedWindowLayoutMode.PinnedHalf, null, pinnedHalf, IntPtr.Zero);
    }

    private sealed class TileLayoutMembers
    {
        public List<(TabItem Tab, IntPtr Handle, int Index)> WindowMembers { get; } = [];
        public List<(TabItem Tab, int Index)> WebMembers { get; } = [];
        public List<(TabItem Tab, int Index)> ContentMembers { get; } = [];

        public int Count => WindowMembers.Count + WebMembers.Count + ContentMembers.Count;

        public IReadOnlySet<IntPtr> CreateWindowHandleSet() =>
            new HashSet<IntPtr>(WindowMembers.Select(member => member.Handle));
    }

    private void UpdateManagedWindowLayout(bool activate, bool positionOnlyUpdate = false)
    {
        if (_isSyncingWindFromManagedWindow)
            return;

        var target = ResolveManagedWindowLayoutTarget();

        switch (target.Mode)
        {
            case ManagedWindowLayoutMode.Tile:
                _isTileModeActive = true;
                UpdateTileLayout(target.Tile!, activate, positionOnlyUpdate);
                UpdateManagedSurfaceRegion(target);
                return;

            case ManagedWindowLayoutMode.PinnedHalf:
                ExitTileModeIfNeeded();
                UpdatePinnedHalfLayout(target.PinnedHalf!, activate, positionOnlyUpdate);
                UpdateManagedSurfaceRegion(target);
                return;

            case ManagedWindowLayoutMode.SingleWindow:
                ExitTileModeIfNeeded();
                UpdateSingleManagedWindowLayout(target.Handle, activate);
                UpdateManagedSurfaceRegion(target);
                return;

            default:
                if (ShouldPreserveTileLayoutState())
                {
                    HideManagedWindows();
                    UpdateManagedSurfaceRegion(target);
                    return;
                }

                ExitTileModeIfNeeded();
                HideManagedWindows();
                UpdateManagedSurfaceRegion(target);
                return;
        }
    }

    private bool ShouldPreserveTileLayoutState()
    {
        return _isTileModeActive &&
               _viewModel.SelectedTab?.TileLayout != null &&
               _viewModel.IsWindowPickerOpen;
    }

    private ManagedWindowLayoutTarget ResolveManagedWindowLayoutTarget()
    {
        var selectedTab = _viewModel.SelectedTab;
        var tile = selectedTab?.TileLayout;

        if (tile != null &&
            tile.Tabs.Count >= 2 &&
            !_viewModel.IsWindowPickerOpen &&
            WindowState != WindowState.Minimized)
        {
            return ManagedWindowLayoutTarget.ForTile(tile);
        }

        // ピン留め表示: ウィンドウピッカー・最小化時は非アクティブ化
        var pinnedHalf = _tabManager.PinnedHalf;
        if (pinnedHalf != null &&
            !_viewModel.IsWindowPickerOpen &&
            WindowState != WindowState.Minimized)
        {
            // ピン留めタブ自身がアクティブな場合はシングルウィンドウとして扱う
            if (selectedTab != pinnedHalf.PinnedTab)
            {
                return ManagedWindowLayoutTarget.ForPinnedHalf(pinnedHalf);
            }
        }

        if (_viewModel.IsWindowPickerOpen ||
            _viewModel.IsContentTabActive ||
            _viewModel.IsWebTabActive ||
            WindowState == WindowState.Minimized ||
            selectedTab == null ||
            !_viewModel.TryGetExternallyManagedWindowHandle(selectedTab, out var targetHandle))
        {
            return ManagedWindowLayoutTarget.None;
        }

        return ManagedWindowLayoutTarget.ForSingleWindow(targetHandle);
    }

    private void ExitTileModeIfNeeded()
    {
        if (!_isTileModeActive)
            return;

        _isTileModeActive = false;
        ResetTileViewState();
    }

    private void HideManagedWindows()
    {
        MinimizeManagedWindowsExcept(IntPtr.Zero);
        RemoveManagedWindowSyncHooks();
        HideTileSplitterOverlay();
        _activeManagedWindowHandle = IntPtr.Zero;
    }

    private void UpdateSingleManagedWindowLayout(IntPtr targetHandle, bool activate)
    {
        ActivationLog.Write("SingleLayout",
            $"target={ActivationLog.Describe(targetHandle)} activate={activate} " +
            $"activeManaged={ActivationLog.Describe(_activeManagedWindowHandle)} " +
            $"bringToFront={activate || targetHandle != _activeManagedWindowHandle}");

        IntPtr previousHandle = IntPtr.Zero;
        bool deferPreviousWindowMinimize =
            activate &&
            TryGetManagedWindowSwitchSource(targetHandle, out previousHandle);

        // 他のタブのウィンドウは、表示中のウィンドウへ前景を渡した「後」で最小化する
        // (前景のまま最小化すると、Windows が無関係なウィンドウを前景にするか、
        // 見えないウィンドウが前景に残る)。前のタブのウィンドウは新しいウィンドウの表示を待つ。
        var keepUntilShown = deferPreviousWindowMinimize
            ? new HashSet<IntPtr> { targetHandle, previousHandle }
            : new HashSet<IntPtr> { targetHandle };

        if (targetHandle == IntPtr.Zero)
        {
            MinimizeManagedWindowsExcept(IntPtr.Zero);
            RemoveManagedWindowSyncHooks();
            _activeManagedWindowHandle = IntPtr.Zero;
            return;
        }

        EnsureManagedWindowSyncHooks(targetHandle);

        // 前景を取るのは、明示的なアクティブ化 (タブ選択・Windowz のクリック) のときか、
        // 論理ウィンドウ (Windowz か managed ウィンドウ) がすでに前景にあるときだけ。
        // 以前は「前回のハンドルと違えば前面化」だったが、_activeManagedWindowHandle は
        // Windowz の非アクティブ化でクリアされるため、別アプリを使っている最中に走った
        // レイアウト更新でも前景を奪っていた。
        bool bringToFront = activate ||
                            (targetHandle != _activeManagedWindowHandle && IsLogicalWindowForeground());
        if (!TryGetManagedWindowBounds(out var bounds))
        {
            bool deferredAtCurrentBounds = TryActivateManagedWindowAtCurrentBounds(targetHandle, bringToFront);
            _activeManagedWindowHandle = targetHandle;
            MinimizeManagedWindowsExcept(keepUntilShown);

            if (deferPreviousWindowMinimize || deferredAtCurrentBounds)
                CompleteSwitchWhenShown(targetHandle, minimizeOthers: deferPreviousWindowMinimize,
                    relayout: false, activate: deferredAtCurrentBounds);

            return;
        }

        bool targetWasShown = IsShownNormally(targetHandle);

        bool foregroundDeferred = ActivateManagedWindow(
            targetHandle,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            bringToFront);

        _activeManagedWindowHandle = targetHandle;
        MinimizeManagedWindowsExcept(keepUntilShown);

        if (deferPreviousWindowMinimize || !targetWasShown || foregroundDeferred)
        {
            CompleteSwitchWhenShown(targetHandle, minimizeOthers: deferPreviousWindowMinimize,
                relayout: !targetWasShown, activate: foregroundDeferred);
        }

        ScheduleLayoutVerification(targetHandle);
    }

    // ── 配置の確認 ──
    // 配置は相手スレッドへ非同期に依頼するため、アプリ側の状態遷移 (最小化からの復元直後など) と
    // 重なると反映されないことがある。少し後に実際の位置を確かめ、ずれていれば置き直す。
    private const int LayoutVerificationIntervalMs = 120;
    private const int LayoutVerificationMaxChecks = 5;
    private DispatcherTimer? _layoutVerificationTimer;
    private IntPtr _layoutVerificationTarget;
    private int _layoutVerificationChecks;

    private void ScheduleLayoutVerification(IntPtr targetHandle)
    {
        _layoutVerificationTarget = targetHandle;
        _layoutVerificationChecks = 0;
        if (_layoutVerificationTimer == null)
        {
            _layoutVerificationTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(LayoutVerificationIntervalMs)
            };
            _layoutVerificationTimer.Tick += (_, _) => VerifySingleWindowLayout();
        }
        _layoutVerificationTimer.Stop();
        _layoutVerificationTimer.Start();
    }

    private void VerifySingleWindowLayout()
    {
        var target = _layoutVerificationTarget;
        if (++_layoutVerificationChecks > LayoutVerificationMaxChecks ||
            target == IntPtr.Zero ||
            target != GetCurrentActiveManagedWindowHandle() ||
            ResolveManagedWindowLayoutTarget().Mode != ManagedWindowLayoutMode.SingleWindow ||
            _isDragging ||
            _managedWindowMoveOrSizeInProgress)
        {
            _layoutVerificationTimer?.Stop();
            return;
        }

        // 表示待ちの間は待つ (表示されたら CompleteSwitchWhenShown 側が置き直す)
        if (!IsShownNormally(target))
            return;

        if (!TryGetManagedWindowBounds(out var expected) ||
            !NativeMethods.TryGetVisibleWindowRect(target, out var actual))
        {
            return;
        }

        const int tolerancePx = 2;
        bool matches =
            Math.Abs(actual.Left - expected.Left) <= tolerancePx &&
            Math.Abs(actual.Top - expected.Top) <= tolerancePx &&
            Math.Abs(actual.Width - expected.Width) <= tolerancePx &&
            Math.Abs(actual.Height - expected.Height) <= tolerancePx;
        if (matches)
        {
            _layoutVerificationTimer?.Stop();
            return;
        }

        ActivationLog.Write("SingleLayout",
            $"verify: {ActivationLog.Describe(target)} is at ({actual.Left},{actual.Top},{actual.Width}x{actual.Height}), " +
            $"expected ({expected.Left},{expected.Top},{expected.Width}x{expected.Height}) -> re-apply " +
            $"#{_layoutVerificationChecks}");

        _windowManager.InvalidatePositionCache(target);
        RunManagedWindowSync(() =>
        {
            _windowManager.ActivateManagedWindow(
                target,
                expected.Left,
                expected.Top,
                expected.Width,
                expected.Height,
                bringToFront: false,
                _mainWindowHandle);
        }, ManagedWindowEventIgnoreDurationMs);
    }

    /// <summary>Windowz 本体か、いずれかの managed ウィンドウ (そのダイアログを含む) が前景か。</summary>
    private bool IsLogicalWindowForeground()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        return foreground != IntPtr.Zero &&
               (foreground == _mainWindowHandle ||
                FindExternallyManagedTabForForegroundWindow(foreground) != null);
    }

    private static bool IsShownNormally(IntPtr handle) =>
        NativeMethods.IsWindow(handle) &&
        NativeMethods.IsWindowVisible(handle) &&
        !NativeMethods.IsIconic(handle);

    // ── タブ切替の後始末 ──
    // 表示・配置は相手スレッドへ非同期に依頼するので、呼んだ直後にはまだ最小化のままのことがある。
    // ・前のタブのウィンドウを先に最小化すると一瞬デスクトップが透けるため、新しいウィンドウが
    //   表示されるまで (最大 SwitchCompletionTimeoutMs) UI スレッドを止めずに待ってから最小化する。
    // ・最小化中は正しいフレーム寸法が取れないので、表示後にもう一度配置し直す。
    // ・最小化中に前景にするとアプリがフォーカスを復元できないので、前景化も表示後に行う。
    private const int SwitchCompletionTimeoutMs = 600;
    private DispatcherTimer? _switchCompletionTimer;
    private IntPtr _switchCompletionTarget;
    private long _switchCompletionDeadline;
    private bool _switchCompletionMinimizeOthers;
    private bool _switchCompletionRelayout;
    private bool _switchCompletionActivate;

    private void CompleteSwitchWhenShown(IntPtr targetHandle, bool minimizeOthers, bool relayout, bool activate)
    {
        if (_switchCompletionTarget == targetHandle && _switchCompletionTimer?.IsEnabled == true)
        {
            _switchCompletionMinimizeOthers |= minimizeOthers;
            _switchCompletionRelayout |= relayout;
            _switchCompletionActivate |= activate;
        }
        else
        {
            _switchCompletionTarget = targetHandle;
            _switchCompletionMinimizeOthers = minimizeOthers;
            _switchCompletionRelayout = relayout;
            _switchCompletionActivate = activate;
        }
        _switchCompletionDeadline = Environment.TickCount64 + SwitchCompletionTimeoutMs;

        if (IsShownNormally(targetHandle))
        {
            FinishSwitchCompletion();
            return;
        }

        _switchCompletionTimer ??= CreateSwitchCompletionTimer();
        _switchCompletionTimer.Start();
    }

    private DispatcherTimer CreateSwitchCompletionTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(15)
        };
        timer.Tick += (_, _) =>
        {
            if (IsShownNormally(_switchCompletionTarget) ||
                Environment.TickCount64 >= _switchCompletionDeadline ||
                !NativeMethods.IsWindow(_switchCompletionTarget))
            {
                FinishSwitchCompletion();
            }
        };
        return timer;
    }

    private void FinishSwitchCompletion()
    {
        _switchCompletionTimer?.Stop();
        var target = _switchCompletionTarget;
        bool minimizeOthers = _switchCompletionMinimizeOthers;
        bool relayout = _switchCompletionRelayout;
        bool activate = _switchCompletionActivate;
        _switchCompletionTarget = IntPtr.Zero;

        // 待っている間に別のタブへ切り替わっていたら、その切替側に任せる。
        // _activeManagedWindowHandle は Windowz の非アクティブ化でクリアされるので使わない。
        if (target == IntPtr.Zero || target != GetCurrentActiveManagedWindowHandle() ||
            WindowState == WindowState.Minimized)
        {
            ActivationLog.Write("Switch",
                $"completion dropped target={ActivationLog.Describe(target)} " +
                $"current={ActivationLog.Describe(GetCurrentActiveManagedWindowHandle())} state={WindowState}");
            return;
        }

        ActivationLog.Write("Switch",
            $"completion target={ActivationLog.Describe(target)} shown={IsShownNormally(target)} " +
            $"minimizeOthers={minimizeOthers} relayout={relayout} activate={activate} " +
            $"fg={ActivationLog.Describe(NativeMethods.GetForegroundWindow())}");

        if (relayout && IsShownNormally(target))
        {
            // 表示前に算出した位置はフレーム寸法が不正確なことがある。前景は動かさずに置き直す。
            _activeManagedWindowHandle = target;
            UpdateManagedWindowLayout(activate: false);
        }

        // 待っている間にユーザーが別のアプリへ移っていたら前景を奪わない
        if (activate && IsLogicalWindowForeground())
        {
            var activationTarget = NativeMethods.GetManagedActivationTarget(target);
            bool ok = NativeMethods.ForceForegroundWindow(activationTarget);
            ActivationLog.Write("Switch",
                $"deferred foreground {ActivationLog.Describe(activationTarget)} ok={ok}");
            if (ok)
                Services.WindowManager.PlaceWindowzBehindManagedWindow(target, _mainWindowHandle);
            _activeManagedWindowHandle = target;
        }

        // 前景を渡した後で前のタブのウィンドウを最小化する
        if (minimizeOthers && ResolveManagedWindowLayoutTarget().Mode == ManagedWindowLayoutMode.SingleWindow)
            MinimizeManagedWindowsExcept(target);
    }

    private void CancelSwitchCompletion()
    {
        _switchCompletionTimer?.Stop();
        _switchCompletionTarget = IntPtr.Zero;
    }

    private bool TryGetManagedWindowSwitchSource(IntPtr targetHandle, out IntPtr previousHandle)
    {
        previousHandle = IntPtr.Zero;

        if (targetHandle == IntPtr.Zero ||
            _activeManagedWindowHandle == IntPtr.Zero ||
            _activeManagedWindowHandle == targetHandle ||
            !_windowManager.IsManaged(_activeManagedWindowHandle) ||
            !NativeMethods.IsWindow(_activeManagedWindowHandle))
        {
            return false;
        }

        var previousTab = FindExternallyManagedTabByHandle(_activeManagedWindowHandle);
        if (previousTab?.TileLayout != null)
            return false;

        previousHandle = _activeManagedWindowHandle;
        return true;
    }

    /// <returns>前景化を表示後まで見送ったとき true。</returns>
    private bool TryActivateManagedWindowAtCurrentBounds(IntPtr targetHandle, bool bringToFront)
    {
        if (!NativeMethods.TryGetVisibleWindowRect(targetHandle, out var currentRect))
            return false;

        return ActivateManagedWindow(
            targetHandle,
            currentRect.Left,
            currentRect.Top,
            Math.Max(1, currentRect.Width),
            Math.Max(1, currentRect.Height),
            bringToFront);
    }

    private bool ActivateManagedWindow(
        IntPtr handle,
        int left,
        int top,
        int width,
        int height,
        bool bringToFront)
    {
        bool foregroundDeferred = false;
        RunManagedWindowSync(() =>
        {
            foregroundDeferred = _windowManager.ActivateManagedWindow(
                handle,
                left,
                top,
                width,
                height,
                bringToFront,
                _mainWindowHandle);
        }, ManagedWindowEventIgnoreDurationMs);
        return foregroundDeferred;
    }

    private void MinimizeManagedWindowsExcept(IntPtr targetHandle)
    {
        RunManagedWindowSync(() => _windowManager.MinimizeAllManagedWindowsExcept(targetHandle));
    }

    private void MinimizeManagedWindowsExcept(IReadOnlySet<IntPtr> targetHandles)
    {
        RunManagedWindowSync(() => _windowManager.MinimizeAllManagedWindowsExcept(targetHandles));
    }

    private void UpdatePinnedHalfLayout(PinnedHalfLayout pinnedHalf, bool activate, bool positionOnlyUpdate = false)
    {
        var fractions = pinnedHalf.GetLayoutFractions();
        // fractions[0] = ピン留め側, fractions[1] = アクティブタブ側

        var pinnedTab = pinnedHalf.PinnedTab;
        var activeTab = _viewModel.SelectedTab;
        bool hasActiveTab = activeTab != null && activeTab != pinnedTab;

        WindowHostContainer.Visibility = Visibility.Visible;

        // 表示を維持するウィンドウハンドルセットを決定して他を最小化
        var keepHandles = BuildPinnedHalfKeepSet(pinnedHalf, activeTab, hasActiveTab);
        if (keepHandles.Count > 0)
            MinimizeManagedWindowsExcept(keepHandles);
        else
            MinimizeManagedWindowsExcept(IntPtr.Zero);

        if (!TryGetManagedWindowBounds(out var totalBounds))
            return;

        var windHwnd = _mainWindowHandle;

        ApplyPinnedHalfInAppLayout(pinnedTab, activeTab, hasActiveTab, fractions, positionOnlyUpdate);

        // ピン留め側を配置
        PlacePinnedWindowSlot(pinnedTab, fractions[0], totalBounds);

        // アクティブタブ側を配置
        if (hasActiveTab && activeTab != null)
        {
            PlaceActiveHalfSlot(activeTab, fractions[1], totalBounds, activate);

            // ピン留め側ウィンドウの移動にも Windowz が追従できるよう extra hook を設定する
            if (!pinnedTab.IsContentTab && !pinnedTab.IsWebTab &&
                _tabManager.TryGetExternallyManagedWindowHandle(pinnedTab, out var pinnedHandle) &&
                pinnedHandle != IntPtr.Zero)
            {
                SetupTileExtraHooks([(pinnedHandle, 0)]);
            }
        }
        else
        {
            RemoveManagedWindowSyncHooks();
            _activeManagedWindowHandle = IntPtr.Zero;
        }

        // ピン留め＋アクティブのウィンドウをWindowzより前面へ
        if (keepHandles.Count >= 2)
        {
            RunManagedWindowSync(() =>
            {
                _topManagedWindowHwnd = RaiseTileWindowsAboveWindowz(windHwnd, keepHandles);
            }, ManagedWindowEventIgnoreDurationMs);
        }
        else if (keepHandles.Count == 1)
        {
            PlacePinnedWindowBehindWindowz(keepHandles.First(), windHwnd);
        }

        UpdateTileSplitterOverlay(pinnedHalf, fractions);
    }

    /// <summary>
    /// ピン留め側だけがウィンドウで、もう半分が設定・Web タブのときの重なり順。
    /// ピン留めウィンドウは Windowz の穴越しに見えるので、Windowz のすぐ下に置く。
    /// 揃えないと間に挟まった無関係なアプリが穴から見え、クリックもそちらへ届く。
    /// </summary>
    private void PlacePinnedWindowBehindWindowz(IntPtr pinnedHandle, IntPtr windHwnd)
    {
        // ピン留めアプリ (かそのダイアログ) を操作中なら、すでに手前にあるので動かさない
        if (IsInSameWindowGroup(NativeMethods.GetForegroundWindow(), pinnedHandle) ||
            NativeMethods.GetWindow(windHwnd, NativeMethods.GW_HWNDNEXT) == pinnedHandle)
        {
            return;
        }

        RunManagedWindowSync(() =>
        {
            NativeMethods.SetWindowPos(
                pinnedHandle,
                windHwnd,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE |
                NativeMethods.SWP_ASYNCWINDOWPOS);
        }, ManagedWindowEventIgnoreDurationMs);
    }

    private void ApplyPinnedHalfInAppLayout(
        TabItem pinnedTab,
        TabItem? activeTab,
        bool hasActiveTab,
        (double Left, double Top, double Width, double Height)[] fractions,
        bool positionOnlyUpdate)
    {
        if (positionOnlyUpdate)
            return;

        ApplyPinnedHalfWebLayout(pinnedTab, activeTab, hasActiveTab, fractions);

        (TabItem Tab, (double Left, double Top, double Width, double Height) Fraction)? contentPlacement = null;
        if (pinnedTab.IsContentTab)
            contentPlacement = (pinnedTab, fractions[0]);

        if (hasActiveTab && activeTab?.IsContentTab == true)
            contentPlacement = (activeTab, fractions[1]);

        if (contentPlacement is null)
        {
            ContentTabContainer.Visibility = Visibility.Collapsed;
            ContentTabContent.Content = null;
            ContentTabContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            ContentTabContainer.VerticalAlignment = VerticalAlignment.Stretch;
            ContentTabContainer.Width = double.NaN;
            ContentTabContainer.Height = double.NaN;
            ContentTabContainer.Margin = new Thickness(0);
            return;
        }

        var (contentTab, fraction) = contentPlacement.Value;
        var bounds = GetTileSlotBoundsDip(fraction, WindowHostContainer.ActualWidth, WindowHostContainer.ActualHeight);
        ContentTabContainer.HorizontalAlignment = HorizontalAlignment.Left;
        ContentTabContainer.VerticalAlignment = VerticalAlignment.Top;
        ContentTabContainer.Width = Math.Max(1, bounds.Width);
        ContentTabContainer.Height = Math.Max(1, bounds.Height);
        ContentTabContainer.Margin = new Thickness(bounds.Left, bounds.Top, 0, 0);
        ShowContentTab(contentTab.ContentKey);
        ContentTabContainer.Visibility = Visibility.Visible;
    }

    private void ApplyPinnedHalfWebLayout(
        TabItem pinnedTab,
        TabItem? activeTab,
        bool hasActiveTab,
        (double Left, double Top, double Width, double Height)[] fractions)
    {
        foreach (var ctrl in _webTabControls.Values)
        {
            ctrl.Visibility = Visibility.Collapsed;
            ctrl.HorizontalAlignment = HorizontalAlignment.Stretch;
            ctrl.VerticalAlignment = VerticalAlignment.Stretch;
            ctrl.Width = double.NaN;
            ctrl.Height = double.NaN;
            ctrl.Margin = new Thickness(0);
        }

        var placements = new List<(TabItem Tab, (double Left, double Top, double Width, double Height) Fraction)>();
        if (pinnedTab.IsWebTab)
            placements.Add((pinnedTab, fractions[0]));

        if (hasActiveTab && activeTab?.IsWebTab == true)
            placements.Add((activeTab, fractions[1]));

        if (placements.Count == 0)
        {
            WebTabContainer.Visibility = Visibility.Collapsed;
            _currentWebTabId = null;
            return;
        }

        double containerWidth = WindowHostContainer.ActualWidth;
        double containerHeight = WindowHostContainer.ActualHeight;

        foreach (var (tab, fraction) in placements)
        {
            if (!_webTabControls.TryGetValue(tab.Id, out var control))
            {
                CreateWebTabControl(tab);
                continue;
            }

            var bounds = GetTileSlotBoundsDip(fraction, containerWidth, containerHeight);
            control.HorizontalAlignment = HorizontalAlignment.Left;
            control.VerticalAlignment = VerticalAlignment.Top;
            control.Width = Math.Max(1, bounds.Width);
            control.Height = Math.Max(1, bounds.Height);
            control.Margin = new Thickness(bounds.Left, bounds.Top, 0, 0);
            control.Visibility = Visibility.Visible;
        }

        WebTabContainer.Visibility = Visibility.Visible;
        _currentWebTabId = placements.Last().Tab.Id;
    }

    private HashSet<IntPtr> BuildPinnedHalfKeepSet(PinnedHalfLayout pinnedHalf, TabItem? activeTab, bool hasActiveTab)
    {
        var set = new HashSet<IntPtr>();
        if (!pinnedHalf.PinnedTab.IsContentTab && !pinnedHalf.PinnedTab.IsWebTab &&
            _tabManager.TryGetExternallyManagedWindowHandle(pinnedHalf.PinnedTab, out var ph) && ph != IntPtr.Zero)
            set.Add(ph);

        if (hasActiveTab && activeTab != null &&
            !activeTab.IsContentTab && !activeTab.IsWebTab &&
            _tabManager.TryGetExternallyManagedWindowHandle(activeTab, out var ah) && ah != IntPtr.Zero)
            set.Add(ah);

        return set;
    }

    private void PlacePinnedWindowSlot(
        TabItem pinnedTab,
        (double Left, double Top, double Width, double Height) fraction,
        NativeMethods.RECT totalBounds)
    {
        if (pinnedTab.IsContentTab || pinnedTab.IsWebTab) return;

        if (!_tabManager.TryGetExternallyManagedWindowHandle(pinnedTab, out var handle) || handle == IntPtr.Zero)
            return;

        var bounds = GetTileSlotBoundsPx(fraction, totalBounds);
        RunManagedWindowSync(() =>
        {
            _windowManager.ActivateManagedWindow(
                handle, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                bringToFront: false, setZOrder: false);
        }, ManagedWindowEventIgnoreDurationMs);
    }

    private void PlaceActiveHalfSlot(
        TabItem activeTab,
        (double Left, double Top, double Width, double Height) fraction,
        NativeMethods.RECT totalBounds,
        bool activate)
    {
        if (activeTab.IsContentTab || activeTab.IsWebTab)
        {
            RemoveManagedWindowSyncHooks();
            _activeManagedWindowHandle = IntPtr.Zero;
            return;
        }

        if (!_tabManager.TryGetExternallyManagedWindowHandle(activeTab, out var handle) || handle == IntPtr.Zero)
        {
            RemoveManagedWindowSyncHooks();
            _activeManagedWindowHandle = IntPtr.Zero;
            return;
        }

        var pxBounds = GetTileSlotBoundsPx(fraction, totalBounds);
        RunManagedWindowSync(() =>
        {
            _windowManager.ActivateManagedWindow(
                handle, pxBounds.Left, pxBounds.Top, pxBounds.Width, pxBounds.Height,
                bringToFront: activate, setZOrder: false);
        }, ManagedWindowEventIgnoreDurationMs);

        EnsureManagedWindowSyncHooks(handle);
        _activeManagedWindowHandle = handle;
    }

    private void UpdateTileLayout(TileLayout tile, bool activate, bool positionOnlyUpdate = false)
    {
        var fractions = tile.GetLayoutFractions();
        var members = ClassifyTileMembers(tile, fractions.Length);

        if (members.Count < 2)
        {
            _tabManager.ReleaseTile(tile);
            UpdateManagedWindowLayout(activate);
            return;
        }

        WindowHostContainer.Visibility = Visibility.Visible;
        MinimizeManagedWindowsExcept(members.CreateWindowHandleSet());

        ApplyTileWebLayout(members.WebMembers, fractions, positionOnlyUpdate);
        ApplyTileContentLayout(members.ContentMembers, fractions);
        ApplyTileWindowLayout(members, fractions, activate);
        UpdateTileSplitterOverlay(tile, fractions);
    }

    private TileLayoutMembers ClassifyTileMembers(TileLayout tile, int fractionCount)
    {
        var members = new TileLayoutMembers();

        for (int i = 0; i < tile.Tabs.Count && i < fractionCount; i++)
        {
            var tab = tile.Tabs[i];

            if (tab.IsContentTab)
            {
                members.ContentMembers.Add((tab, i));
                continue;
            }

            if (tab.IsWebTab)
            {
                members.WebMembers.Add((tab, i));
                continue;
            }

            if (_tabManager.TryGetExternallyManagedWindowHandle(tab, out var handle) && handle != IntPtr.Zero)
            {
                members.WindowMembers.Add((tab, handle, i));
            }
        }

        return members;
    }

    private void ApplyTileWebLayout(
        IReadOnlyList<(TabItem Tab, int Index)> webMembers,
        (double Left, double Top, double Width, double Height)[] fractions,
        bool positionOnlyUpdate)
    {
        if (webMembers.Count == 0)
        {
            HideAllWebTabs();
            WebTabContainer.Visibility = Visibility.Collapsed;
            return;
        }

        if (!positionOnlyUpdate)
        {
            foreach (var control in _webTabControls.Values)
            {
                control.Visibility = Visibility.Collapsed;
                control.HorizontalAlignment = HorizontalAlignment.Stretch;
                control.VerticalAlignment = VerticalAlignment.Stretch;
                control.Width = double.NaN;
                control.Height = double.NaN;
                control.Margin = new Thickness(0);
            }

            double containerWidth = WindowHostContainer.ActualWidth;
            double containerHeight = WindowHostContainer.ActualHeight;

            foreach (var (tab, index) in webMembers)
            {
                if (!_webTabControls.TryGetValue(tab.Id, out var control))
                {
                    CreateWebTabControl(tab);
                    continue;
                }

                var fraction = fractions[index];
                control.HorizontalAlignment = HorizontalAlignment.Left;
                control.VerticalAlignment = VerticalAlignment.Top;
                var bounds = GetTileSlotBoundsDip(fraction, containerWidth, containerHeight);
                control.Width = Math.Max(1, bounds.Width);
                control.Height = Math.Max(1, bounds.Height);
                control.Margin = new Thickness(bounds.Left, bounds.Top, 0, 0);
                control.Visibility = Visibility.Visible;
            }
        }

        WebTabContainer.Visibility = Visibility.Visible;
        _currentWebTabId = webMembers.Last().Tab.Id;
    }

    private void ApplyTileContentLayout(
        IReadOnlyList<(TabItem Tab, int Index)> contentMembers,
        (double Left, double Top, double Width, double Height)[] fractions)
    {
        if (contentMembers.Count == 0)
        {
            ContentTabContainer.Visibility = Visibility.Collapsed;
            ContentTabContent.Content = null;
            ContentTabContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            ContentTabContainer.VerticalAlignment = VerticalAlignment.Stretch;
            ContentTabContainer.Width = double.NaN;
            ContentTabContainer.Height = double.NaN;
            ContentTabContainer.Margin = new Thickness(0);
            return;
        }

        double containerWidth = WindowHostContainer.ActualWidth;
        double containerHeight = WindowHostContainer.ActualHeight;
        var (contentTab, contentIndex) = contentMembers[0];
        var fraction = fractions[contentIndex];

        ContentTabContainer.HorizontalAlignment = HorizontalAlignment.Left;
        ContentTabContainer.VerticalAlignment = VerticalAlignment.Top;
        var bounds = GetTileSlotBoundsDip(fraction, containerWidth, containerHeight);
        ContentTabContainer.Width = Math.Max(1, bounds.Width);
        ContentTabContainer.Height = Math.Max(1, bounds.Height);
        ContentTabContainer.Margin = new Thickness(bounds.Left, bounds.Top, 0, 0);
        ShowContentTab(contentTab.ContentKey);
        ContentTabContainer.Visibility = Visibility.Visible;
    }

    private void ApplyTileWindowLayout(
        TileLayoutMembers members,
        (double Left, double Top, double Width, double Height)[] fractions,
        bool activate)
    {
        if (members.WindowMembers.Count == 0)
        {
            RemoveManagedWindowSyncHooks();
            _activeManagedWindowHandle = IntPtr.Zero;
            return;
        }

        if (!TryGetManagedWindowBounds(out var totalBounds))
            return;

        var selectedTab = _viewModel.SelectedTab;
        var primaryHandle = ResolveTilePrimaryWindowHandle(members, selectedTab);
        bool bringSelectedWindowToFront =
            activate &&
            selectedTab != null &&
            !selectedTab.IsContentTab &&
            !selectedTab.IsWebTab;
        var orderedWindowMembers = members.WindowMembers
            .OrderBy(member => member.Handle == primaryHandle ? 1 : 0)
            .ToList();
        var windHwnd = _mainWindowHandle;

        RunManagedWindowSync(() =>
        {
            foreach (var (tab, handle, index) in orderedWindowMembers)
            {
                var fraction = fractions[index];
                var bounds = GetTileSlotBoundsPx(fraction, totalBounds);

                _windowManager.ActivateManagedWindow(
                    handle,
                    bounds.Left,
                    bounds.Top,
                    bounds.Width,
                    bounds.Height,
                    bringSelectedWindowToFront && selectedTab == tab && handle == primaryHandle,
                    setZOrder: false);
            }

            _topManagedWindowHwnd = RaiseTileWindowsAboveWindowz(
                windHwnd,
                orderedWindowMembers.Select(member => member.Handle));
        }, ManagedWindowEventIgnoreDurationMs);

        EnsureManagedWindowSyncHooks(primaryHandle);
        _activeManagedWindowHandle = primaryHandle;
        SetupTileExtraHooks(members.WindowMembers.Select(member => (member.Handle, member.Index)).ToList());
    }

    private static IntPtr ResolveTilePrimaryWindowHandle(TileLayoutMembers members, TabItem? selectedTab)
    {
        if (selectedTab != null)
        {
            var selectedMember = members.WindowMembers.FirstOrDefault(member => member.Tab == selectedTab);
            if (selectedMember.Handle != IntPtr.Zero)
                return selectedMember.Handle;
        }

        return members.WindowMembers[0].Handle;
    }

    private static IntPtr RaiseTileWindowsAboveWindowz(IntPtr windHwnd, IEnumerable<IntPtr> tileHandles)
    {
        if (windHwnd == IntPtr.Zero || !NativeMethods.IsWindow(windHwnd))
            return IntPtr.Zero;

        var validHandles = tileHandles
            .Where(handle =>
                handle != IntPtr.Zero &&
                handle != windHwnd &&
                NativeMethods.IsWindow(handle))
            .Distinct()
            .ToList();

        IntPtr insertAfter = NativeMethods.HWND_TOP;
        IntPtr topTileHwnd = IntPtr.Zero;
        IntPtr bottomTileHwnd = IntPtr.Zero;

        for (int i = validHandles.Count - 1; i >= 0; i--)
        {
            var handle = validHandles[i];

            NativeMethods.SetWindowPos(
                handle,
                insertAfter,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE |
                NativeMethods.SWP_ASYNCWINDOWPOS);

            if (topTileHwnd == IntPtr.Zero)
                topTileHwnd = handle;

            insertAfter = handle;
            bottomTileHwnd = handle;
        }

        if (bottomTileHwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                windHwnd,
                bottomTileHwnd,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE);
        }

        return topTileHwnd;
    }


    /// <summary>
    /// ドラッグ中に SWP_ASYNCWINDOWPOS で管理ウィンドウを非同期追従させる。
    /// UIスレッドをブロックしないため、ドラッグがスムーズになる。
    /// </summary>
    private void AsyncMoveManagedWindowsDuringDrag()
    {
        if (_isSyncingWindFromManagedWindow) return;
        if (_viewModel.IsWindowPickerOpen ||
            _viewModel.IsCommandPaletteOpen ||
            _viewModel.IsContentTabActive ||
            _viewModel.IsWebTabActive)
            return;

        var selectedTab = _viewModel.SelectedTab;
        if (selectedTab == null) return;

        if (!TryGetManagedWindowBounds(out var totalBounds)) return;

        var tile = selectedTab.TileLayout;
        if (tile != null && tile.Tabs.Count >= 2 && WindowState != WindowState.Minimized)
        {
            // タイル: 各スロットのウィンドウを非同期で移動
            var fractions = tile.GetLayoutFractions();
            for (int i = 0; i < tile.Tabs.Count && i < fractions.Length; i++)
            {
                var tab = tile.Tabs[i];
                if (!_tabManager.TryGetExternallyManagedWindowHandle(tab, out var tileHandle) ||
                    tileHandle == IntPtr.Zero)
                    continue;

                var bounds = GetTileSlotBoundsPx(fractions[i], totalBounds);
                _windowManager.MoveManagedWindowAsync(
                    tileHandle,
                    bounds.Left,
                    bounds.Top,
                    bounds.Width,
                    bounds.Height);
            }
            MoveFloatingTileSplitterOverlayDuringDrag();
            return;
        }

        // ピン留め半面: ピン側とアクティブ側を非同期移動
        var pinnedHalf = _tabManager.PinnedHalf;
        if (pinnedHalf != null &&
            selectedTab != pinnedHalf.PinnedTab &&
            WindowState != WindowState.Minimized)
        {
            var fractions = pinnedHalf.GetLayoutFractions();

            if (_tabManager.TryGetExternallyManagedWindowHandle(pinnedHalf.PinnedTab, out var pinnedHandle) &&
                pinnedHandle != IntPtr.Zero)
            {
                var pb = GetTileSlotBoundsPx(fractions[0], totalBounds);
                _windowManager.MoveManagedWindowAsync(pinnedHandle, pb.Left, pb.Top, pb.Width, pb.Height);
            }

            if (_tabManager.TryGetExternallyManagedWindowHandle(selectedTab, out var activeHandle) &&
                activeHandle != IntPtr.Zero)
            {
                var ab = GetTileSlotBoundsPx(fractions[1], totalBounds);
                _windowManager.MoveManagedWindowAsync(activeHandle, ab.Left, ab.Top, ab.Width, ab.Height);
            }

            MoveFloatingTileSplitterOverlayDuringDrag();
            return;
        }

        if (_viewModel.TryGetExternallyManagedWindowHandle(selectedTab, out var handle) &&
            handle != IntPtr.Zero)
        {
            // シングルウィンドウ: 非同期で移動
            _windowManager.MoveManagedWindowAsync(
                handle,
                totalBounds.Left,
                totalBounds.Top,
                totalBounds.Width,
                totalBounds.Height);
        }
    }

    private bool TryGetManagedWindowBounds(out NativeMethods.RECT bounds)
    {
        bounds = default;

        double widthDip = WindowHostContainer.ActualWidth;
        double heightDip = WindowHostContainer.ActualHeight;
        if (widthDip <= 0 || heightDip <= 0)
            return false;

        var hwnd = _mainWindowHandle;
        if (hwnd == IntPtr.Zero)
            return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var windRect))
            return false;

        var source = PresentationSource.FromVisual(this);
        double dpiScaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiScaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        Point contentOffsetDip = WindowHostContainer.TranslatePoint(new Point(0, 0), this);
        int left = windRect.Left + (int)Math.Round(contentOffsetDip.X * dpiScaleX);
        int top = windRect.Top + (int)Math.Round(contentOffsetDip.Y * dpiScaleY);
        int width = Math.Max(1, (int)Math.Round(widthDip * dpiScaleX));
        int height = Math.Max(1, (int)Math.Round(heightDip * dpiScaleY));

        bounds = new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = left + width,
            Bottom = top + height
        };
        return true;
    }

    private void UpdateManagedSurfaceRegion(ManagedWindowLayoutTarget target)
    {
        var hwnd = _mainWindowHandle != IntPtr.Zero
            ? _mainWindowHandle
            : new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return;

        if (!TryBuildManagedSurfaceRegion(target, out int windowWidth, out int windowHeight, out var holeRects) ||
            holeRects.Count == 0)
        {
            ClearManagedSurfaceRegion(hwnd);
            return;
        }

        string nextRegionKey = BuildManagedSurfaceRegionKey(windowWidth, windowHeight, holeRects);
        if (string.Equals(_managedSurfaceRegionKey, nextRegionKey, StringComparison.Ordinal))
            return;

        IntPtr region = NativeMethods.CreateRectRgn(0, 0, windowWidth, windowHeight);
        if (region == IntPtr.Zero)
        {
            ClearManagedSurfaceRegion(hwnd);
            return;
        }

        try
        {
            foreach (var holeRect in holeRects)
            {
                IntPtr holeRegion = NativeMethods.CreateRectRgn(
                    holeRect.Left,
                    holeRect.Top,
                    holeRect.Right,
                    holeRect.Bottom);
                if (holeRegion == IntPtr.Zero)
                    continue;

                try
                {
                    NativeMethods.CombineRgn(region, region, holeRegion, NativeMethods.RGN_DIFF);
                }
                finally
                {
                    NativeMethods.DeleteObject(holeRegion);
                }
            }

            if (NativeMethods.SetWindowRgn(hwnd, region, true) == 0)
            {
                NativeMethods.DeleteObject(region);
                ClearManagedSurfaceRegion(hwnd);
                return;
            }

            region = IntPtr.Zero;
            _managedSurfaceRegionKey = nextRegionKey;
        }
        finally
        {
            if (region != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(region);
            }
        }
    }

    private void ClearManagedSurfaceRegion(IntPtr hwnd)
    {
        if (_managedSurfaceRegionKey == null)
            return;

        NativeMethods.SetWindowRgn(hwnd, IntPtr.Zero, true);
        _managedSurfaceRegionKey = null;
    }

    private bool TryBuildManagedSurfaceRegion(
        ManagedWindowLayoutTarget target,
        out int windowWidth,
        out int windowHeight,
        out List<NativeMethods.RECT> holeRects)
    {
        windowWidth = 0;
        windowHeight = 0;
        holeRects = [];

        if (target.Mode == ManagedWindowLayoutMode.None)
            return false;

        var hwnd = _mainWindowHandle != IntPtr.Zero
            ? _mainWindowHandle
            : new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var windowRect))
            return false;

        windowWidth = Math.Max(1, windowRect.Width);
        windowHeight = Math.Max(1, windowRect.Height);

        if (!TryGetManagedSurfaceBoundsRelativeToWindow(out var hostBounds))
            return false;

        switch (target.Mode)
        {
            case ManagedWindowLayoutMode.SingleWindow:
                if (TryClipRegionRect(hostBounds, windowWidth, windowHeight, out var singleBounds))
                {
                    holeRects.Add(singleBounds);
                    return true;
                }

                return false;

            case ManagedWindowLayoutMode.Tile:
                var tile = target.Tile;
                if (tile == null)
                    return false;

                if (UsesFullHostManagedSurfaceHole(tile) &&
                    TryClipRegionRect(hostBounds, windowWidth, windowHeight, out var fullTileBounds))
                {
                    holeRects.Add(fullTileBounds);
                    return true;
                }

                var fractions = tile.GetLayoutFractions();
                var members = ClassifyTileMembers(tile, fractions.Length);
                foreach (var (_, _, index) in members.WindowMembers)
                {
                    if (index < 0 || index >= fractions.Length)
                        continue;

                    var slotBounds = GetTileSlotBoundsPx(fractions[index], hostBounds);
                    if (TryClipRegionRect(slotBounds, windowWidth, windowHeight, out var clippedSlotBounds))
                    {
                        holeRects.Add(clippedSlotBounds);
                    }
                }

                return holeRects.Count > 0;

            case ManagedWindowLayoutMode.PinnedHalf:
                var pinnedHalf = target.PinnedHalf;
                if (pinnedHalf == null)
                    return false;

                if (UsesFullHostManagedSurfaceHole(pinnedHalf) &&
                    TryClipRegionRect(hostBounds, windowWidth, windowHeight, out var fullPinnedBounds))
                {
                    holeRects.Add(fullPinnedBounds);
                    return true;
                }

                var pinnedFractions = pinnedHalf.GetLayoutFractions();
                var activeTab = _viewModel.SelectedTab;

                // [0] = ピン留め側
                if (!pinnedHalf.PinnedTab.IsContentTab && !pinnedHalf.PinnedTab.IsWebTab &&
                    _tabManager.TryGetExternallyManagedWindowHandle(pinnedHalf.PinnedTab, out _))
                {
                    var slotBounds = GetTileSlotBoundsPx(pinnedFractions[0], hostBounds);
                    if (TryClipRegionRect(slotBounds, windowWidth, windowHeight, out var clipped))
                        holeRects.Add(clipped);
                }

                // [1] = アクティブタブ側 (ウィンドウタブのみ)
                if (activeTab != null &&
                    activeTab != pinnedHalf.PinnedTab &&
                    !activeTab.IsContentTab &&
                    !activeTab.IsWebTab &&
                    _tabManager.TryGetExternallyManagedWindowHandle(activeTab, out _))
                {
                    var slotBounds = GetTileSlotBoundsPx(pinnedFractions[1], hostBounds);
                    if (TryClipRegionRect(slotBounds, windowWidth, windowHeight, out var clipped))
                        holeRects.Add(clipped);
                }

                return holeRects.Count > 0;

            default:
                return false;
        }
    }

    private bool TryGetManagedSurfaceBoundsRelativeToWindow(out NativeMethods.RECT bounds)
    {
        bounds = default;

        if (!IsLoaded ||
            WindowHostContainer.Visibility != Visibility.Visible ||
            WindowHostContainer.ActualWidth <= 0 ||
            WindowHostContainer.ActualHeight <= 0)
        {
            return false;
        }

        var (dpiScaleX, dpiScaleY) = GetCurrentDpiScale();
        Point hostOffsetDip = WindowHostContainer.TranslatePoint(new Point(0, 0), this);

        int left = (int)Math.Round(hostOffsetDip.X * dpiScaleX);
        int top = (int)Math.Round(hostOffsetDip.Y * dpiScaleY);
        int width = Math.Max(1, (int)Math.Round(WindowHostContainer.ActualWidth * dpiScaleX));
        int height = Math.Max(1, (int)Math.Round(WindowHostContainer.ActualHeight * dpiScaleY));

        bounds = new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = left + width,
            Bottom = top + height
        };
        return true;
    }

    private static bool TryClipRegionRect(
        NativeMethods.RECT bounds,
        int windowWidth,
        int windowHeight,
        out NativeMethods.RECT clippedBounds)
    {
        clippedBounds = default;

        int left = Math.Clamp(bounds.Left, 0, windowWidth);
        int top = Math.Clamp(bounds.Top, 0, windowHeight);
        int right = Math.Clamp(bounds.Right, 0, windowWidth);
        int bottom = Math.Clamp(bounds.Bottom, 0, windowHeight);
        if (right <= left || bottom <= top)
            return false;

        clippedBounds = new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = right,
            Bottom = bottom
        };
        return true;
    }

    private static string BuildManagedSurfaceRegionKey(
        int windowWidth,
        int windowHeight,
        IReadOnlyList<NativeMethods.RECT> holeRects)
    {
        return $"{windowWidth}x{windowHeight}:{string.Join(";", holeRects.Select(rect =>
            $"{rect.Left},{rect.Top},{rect.Right},{rect.Bottom}"))}";
    }

    private bool UsesFullHostManagedSurfaceHole(TileLayout tile)
    {
        var fractions = tile.GetLayoutFractions();
        var members = ClassifyTileMembers(tile, fractions.Length);
        return members.Count > 0 &&
               members.WindowMembers.Count == members.Count;
    }

    private bool UsesFullHostManagedSurfaceHole(PinnedHalfLayout pinnedHalf)
    {
        var activeTab = _viewModel.SelectedTab;
        return activeTab != null &&
               activeTab != pinnedHalf.PinnedTab &&
               IsExternallyManagedWindowTab(pinnedHalf.PinnedTab) &&
               IsExternallyManagedWindowTab(activeTab);
    }

    private bool IsExternallyManagedWindowTab(TabItem? tab)
    {
        return tab != null &&
               !tab.IsContentTab &&
               !tab.IsWebTab &&
               _tabManager.TryGetExternallyManagedWindowHandle(tab, out _);
    }
}
