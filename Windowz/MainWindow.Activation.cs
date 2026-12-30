using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace WindowzTabManager;

/// <summary>
/// Windowz と管理対象ウィンドウを一つの論理ウィンドウとしてアクティブ化する処理。
/// <para>
/// 設計: 前景の「イベント」を解釈しない。前景が変わった可能性のある合図
/// (EVENT_SYSTEM_FOREGROUND / EVENT_SYSTEM_MINIMIZEEND / WM_ACTIVATE / Activated / 定期確認)
/// はすべて <see cref="RequestForegroundReconcile"/> に集め、処理時点の
/// <b>現在の前景ウィンドウ</b>だけを見て、あるべき状態へ寄せる (<see cref="ReconcileForeground"/>)。
/// </para>
/// <para>
/// 以前はイベントの発生時刻と到着時刻の差・タスクバークリックからの経過時間などの時間窓で
/// 「古いイベントか」「奪い返しか」を推測していた。推測が外れるとタブが切り替わらない・
/// 前景を奪い合うといった不安定さになり、しかも最小化から復元されたウィンドウでは
/// EVENT_SYSTEM_FOREGROUND 自体が届かないことがある。現在の状態を見る方式なら、合図を
/// 取りこぼしても次の定期確認で回復し、同じ状態に何度適用しても結果は変わらない。
/// </para>
/// </summary>
public partial class MainWindow
{
    // 前景が変わったのに合図が来なかった場合の保険。GetForegroundWindow は軽いので、
    // 前回処理した前景と変わったときだけ調停する。
    private const int ForegroundWatchIntervalMs = 150;

    // Windowz が前景になったのに managed ウィンドウへ前景を渡せなかったとき
    // (相手スレッドが応答していない等) の再試行回数。間隔は ForegroundWatchIntervalMs。
    private const int MaxForegroundHandoffAttempts = 6;

    private DispatcherTimer? _foregroundWatchTimer;
    private bool _foregroundReconcilePending;
    private IntPtr _lastReconciledForeground;
    private int _foregroundHandoffAttempts;
    // 前景が変わっていなくても次の定期確認で調停し直させる (やり直し・状態の見直し用)
    private bool _foregroundRecheckRequested;

    // WindowState の StateChanged は Activated より後に届く場合があるため、管理対象の
    // タスクバー操作で復元を開始する時点で先に記録する。
    // WPF は 1 回の復元で Activated を複数回発火するため、ワンショットのフラグではなく
    // 時間窓 (ForegroundActivationPolicy.RestoreGraceMs) で判定する。
    private long _restoredFromMinimizeTick;

    /// <summary>
    /// Windowz を最小化した直後、OS は z 順で次のウィンドウ (= 直下のアクティブなアプリ) を前景にする。
    /// それを「ユーザーがアプリを選んだ」と取り違えて Windowz を戻さないよう、この時刻まで無視する。
    /// アプリが本当にタスクバーから復元されたときは MINIMIZEEND が来るので解除する。
    /// </summary>
    private long _groupMinimizeUntilTick;
    private const int GroupMinimizeGraceMs = 600;
    private IntPtr _groupMinimizeHandoffWindow;
    private long _lastTaskbarClickTick;

    // タスクバーをクリックした瞬間にアクティブだったアプリ。
    // 再クリック最小化は「今表示しているアプリのボタンをもう一度押した」操作なので、
    // クリック時点でそのアプリがアクティブだったことが条件になる。
    // Activated 時点の _lastNonTaskbarForegroundWindow を見てはいけない。クリックで
    // 別アプリが引っ込むと、その裏の managed ウィンドウが前景に上がって
    // 「managed アプリがアクティブだった」ように見えてしまう。
    private IntPtr _taskbarClickPreviousForeground;

    private IntPtr _taskbarMouseHook;
    private NativeMethods.LowLevelMouseProc? _taskbarMouseHookProc;

    private void MainWindow_Activated(object? sender, EventArgs e)
    {
        if (_viewModel.IsCommandPaletteOpen && WindowState != WindowState.Minimized)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                _commandPaletteWindow?.RequestSearchBoxFocus();
            });
            return;
        }

        RequestForegroundReconcile("Activated");
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        _activeManagedWindowHandle = IntPtr.Zero;
    }

    // ─────────────────────────── 調停 ───────────────────────────

    private void StartForegroundWatch()
    {
        if (_foregroundWatchTimer != null)
            return;

        _foregroundWatchTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(ForegroundWatchIntervalMs)
        };
        _foregroundWatchTimer.Tick += (_, _) =>
        {
            if (_foregroundRecheckRequested ||
                NativeMethods.GetForegroundWindow() != _lastReconciledForeground)
            {
                RequestForegroundReconcile("watch");
            }
        };
        _foregroundWatchTimer.Start();
    }

    private void StopForegroundWatch()
    {
        _foregroundWatchTimer?.Stop();
        _foregroundWatchTimer = null;
    }

    /// <summary>
    /// 前景が変わった可能性があるときに呼ぶ。何度呼んでもよい (1 回の調停にまとめる)。
    /// </summary>
    private void RequestForegroundReconcile(string reason)
    {
        if (_foregroundReconcilePending || _isCleanupCompleted)
            return;

        _foregroundReconcilePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _foregroundReconcilePending = false;
            ReconcileForeground(reason);
        });
    }

    /// <summary>以前の API 名。抑止の解除後などに状態を見直させる。</summary>
    private void ScheduleForegroundWindowRecheck() => RequestForegroundReconcile("recheck");

    /// <summary>
    /// 現在の前景ウィンドウに合わせて Windowz と managed ウィンドウの状態を揃える。
    /// <list type="bullet">
    /// <item>前景が表示中タブのアプリ (かそのダイアログ): Windowz を最小化から戻し、そのすぐ下に置く。前景は動かさない。</item>
    /// <item>前景が非表示タブのアプリ (タスクバー・Alt+Tab・アプリ自身の前面化): そのタブへ切り替える。</item>
    /// <item>前景が Windowz 本体: 表示中タブのアプリ (ダイアログがあればダイアログ) へ前景を渡す。</item>
    /// <item>それ以外: 何もしない。</item>
    /// </list>
    /// </summary>
    private void ReconcileForeground(string reason)
    {
        if (_isCleanupCompleted || _mainWindowHandle == IntPtr.Zero)
            return;

        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
            return;

        // タスクバーはクリックの瞬間だけ前景になる。直後に本来の前景が来るので待つ。
        if (IsTaskbarClassName(NativeMethods.GetWindowClassName(foreground)))
            return;

        if (_suppressManagedWindowPromotion)
        {
            // Windowz のボタン操作 (メニュー・追加・最小化など) 中に Windowz が前景になった分は
            // 「処理済み」とする。操作後に前景を managed ウィンドウへ渡すと、開いたメニューが閉じる。
            _lastReconciledForeground = foreground;
            return;
        }

        if (IsForegroundReconcileSuppressed(foreground))
        {
            // _lastReconciledForeground を更新しないので、抑止が解けたら定期確認が拾う
            return;
        }

        bool changed = foreground != _lastReconciledForeground;
        bool recheck = _foregroundRecheckRequested;
        _foregroundRecheckRequested = false;
        _lastReconciledForeground = foreground;
        if (changed)
            _foregroundHandoffAttempts = 0;

        if (foreground == _mainWindowHandle)
        {
            ReconcileWindowzForeground(changed || recheck, reason);
            return;
        }

        if (!changed && !recheck)
            return;

        var tab = FindExternallyManagedTabForForegroundWindow(foreground);
        if (tab == null)
            return;

        if (IsForegroundLeftOverByWindowzMinimize(foreground, tab, reason))
        {
            // 処理済みにしないので、ユーザーが選び直したら (前景の変化・復元) 次の確認で拾う。
            _lastReconciledForeground = IntPtr.Zero;
            return;
        }

        ActivationLog.Write("Reconcile",
            $"({reason}) fg={ActivationLog.Describe(foreground)} tab={tab.DisplayTitle} " +
            $"isActiveTab={(tab == _tabManager.ActiveTab)} windState={WindowState}");

        // ピン留め中: ピン留めタブのウィンドウが前景になっても ActiveTab を変更しない。
        // アクティブスロットのアプリが最小化された際に OS がピン留めウィンドウへ
        // フォーカスを移すことがあり、そのまま ActiveTab を上書きすると
        // web/content タブ選択が失われる。
        bool isPinnedTab = _tabManager.PinnedHalf?.PinnedTab == tab;

        if (!isPinnedTab && tab != _tabManager.ActiveTab)
        {
            // 非表示タブのアプリ (またはそのダイアログ) が前景になった = ユーザーがタスクバー等で
            // そのアプリを選んだ。タブを切り替える。切替時のレイアウトは前景を取り直そうとするが、
            // 前景はすでにそのアプリ側にあるので動かない。
            _tabManager.ActiveTab = tab;
        }

        RestoreWindowzForManagedForeground();

        if (WindowState != WindowState.Minimized && tab == _tabManager.ActiveTab)
        {
            KeepWindowzDirectlyBehindActiveWindow();
            ForwardForegroundFromDisabledOwner(foreground);
        }
    }

    /// <summary>
    /// Windowz を最小化すると OS は z 順で次のウィンドウ (= 直下のアクティブなアプリ) を前景にする。
    /// そのアプリもすぐ最小化されるが、前景のまま最小化される (SW_SHOWMINNOACTIVE) ことがある。
    /// どちらも「ユーザーがアプリを選んだ」のではないので、Windowz を戻してはいけない。
    /// <list type="bullet">
    /// <item>最小化直後の猶予中に前景になったアクティブなアプリ → その前景の受け手として覚えて無視する。</item>
    /// <item>猶予後も、覚えたウィンドウが前景が動かないまま最小化状態なら無視し続ける。</item>
    /// </list>
    /// ユーザーがタスクバー等で選び直すと前景イベントか MINIMIZEEND が来て、覚えたウィンドウは解除される。
    /// </summary>
    private bool IsForegroundLeftOverByWindowzMinimize(IntPtr foreground, Models.TabItem tab, string reason)
    {
        if (WindowState != WindowState.Minimized || tab != _tabManager.ActiveTab)
        {
            _groupMinimizeHandoffWindow = IntPtr.Zero;
            return false;
        }

        if (Environment.TickCount64 < _groupMinimizeUntilTick)
        {
            if (_groupMinimizeHandoffWindow != foreground)
            {
                _groupMinimizeHandoffWindow = foreground;
                ActivationLog.Write("Reconcile", $"({reason}) ignored: foreground handed to active app by Windowz minimize");
            }
            return true;
        }

        if (foreground == _groupMinimizeHandoffWindow &&
            NativeMethods.IsIconic(NativeMethods.GetAncestor(foreground, NativeMethods.GA_ROOTOWNER)))
        {
            return true;
        }

        // 最小化できずに見えたまま前景に残った (ハング等) → 通常どおり Windowz を戻す
        _groupMinimizeHandoffWindow = IntPtr.Zero;
        return false;
    }

    /// <summary>
    /// モーダルダイアログ表示中に無効化された本体が前景になったら、ダイアログへ前景を移す
    /// (Windows が無効なウィンドウをクリックされたときと同じ振る舞い)。
    /// 本体を最小化から戻した直後など、ダイアログの再表示より先に本体が前景になることがある。
    /// </summary>
    private void ForwardForegroundFromDisabledOwner(IntPtr foreground)
    {
        if (NativeMethods.IsWindowEnabled(foreground))
            return;

        var target = NativeMethods.GetManagedActivationTarget(foreground);
        ActivationLog.Write("Reconcile",
            $"foreground {ActivationLog.Describe(foreground)} is disabled; activation target " +
            $"{ActivationLog.Describe(target)} visible={NativeMethods.IsWindowVisible(target)}");
        if (target == foreground || !NativeMethods.IsWindowEnabled(target))
            return;

        if (!NativeMethods.IsWindowVisible(target))
        {
            // ダイアログの再表示を待ってからもう一度見る
            _foregroundRecheckRequested = true;
            return;
        }

        bool ok = NativeMethods.ForceForegroundWindow(target);
        ActivationLog.Write("Reconcile",
            $"forward foreground from disabled owner to {ActivationLog.Describe(target)} ok={ok}");
    }

    private bool IsForegroundReconcileSuppressed(IntPtr foreground)
    {
        if (_suppressManagedWindowPromotion || _isDragging || _isDraggingTab)
            return true;

        // Windowz 上でマウスボタンを押している間 (タブのドラッグ開始・ボタン操作の途中) は
        // 前景を managed ウィンドウへ渡さない。渡すとマウスキャプチャが外れてドラッグが壊れる。
        // 右クリックメニューも、開く前後に前景を渡すと閉じてしまう。
        // 離したあと・メニューを閉じたあとに定期確認が拾う。
        return foreground == _mainWindowHandle &&
               (_isTabBarMenuOpen ||
                (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0 ||
                (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON) & 0x8000) != 0);
    }

    private void ReconcileWindowzForeground(bool changed, string reason)
    {
        // WPF は最小化中にも Activated を通知することがある。この段階でレイアウトや
        // 前面化を行うと、最小化した管理対象を即座に復元してしまう。
        if (WindowState == WindowState.Minimized ||
            _viewModel.IsCommandPaletteOpen ||
            _viewModel.IsWindowPickerOpen)
        {
            return;
        }

        if (!changed && _foregroundHandoffAttempts == 0)
            return;

        if (changed)
        {
            ActivationLog.Write("Reconcile", $"({reason}) Windowz is foreground");

            if (TryMinimizeWindowzFromTaskbarActivation())
                return;
        }

        if (_viewModel.IsContentTabActive || _viewModel.IsWebTabActive)
        {
            if (changed)
                UpdateManagedWindowLayout(activate: false);
            return;
        }

        if (GetCurrentActiveManagedWindowHandle() == IntPtr.Zero)
            return;

        // 表示待ちのタブ切替があれば、表示完了時にそちらが前景を渡す
        if (_switchCompletionTimer?.IsEnabled == true)
            return;

        UpdateManagedWindowLayout(activate: true);

        if (NativeMethods.GetForegroundWindow() == _mainWindowHandle &&
            _switchCompletionTimer?.IsEnabled != true)
        {
            // 渡せなかった (相手が応答しない等)。定期確認で数回だけやり直す。
            if (++_foregroundHandoffAttempts <= MaxForegroundHandoffAttempts)
            {
                ActivationLog.Write("Reconcile",
                    $"handoff failed, retry {_foregroundHandoffAttempts}/{MaxForegroundHandoffAttempts}");
                _foregroundRecheckRequested = true;
            }
            else
            {
                _foregroundHandoffAttempts = 0;
            }
        }
        else
        {
            _foregroundHandoffAttempts = 0;
        }
    }

    /// <summary>
    /// 表示中タブのアプリ (かそのダイアログ) が前景のとき、Windowz をそのすぐ下へ置く。
    /// 前景は動かさないので、ダイアログやアプリのフォーカスを乱さない。
    /// </summary>
    private void KeepWindowzDirectlyBehindActiveWindow()
    {
        if (_viewModel.IsWindowPickerOpen || _viewModel.IsCommandPaletteOpen)
            return;

        var mode = ResolveManagedWindowLayoutTarget().Mode;
        if (mode is ManagedWindowLayoutMode.Tile or ManagedWindowLayoutMode.PinnedHalf)
        {
            // 複数ウィンドウの重なり順はレイアウト側がまとめて揃える
            UpdateManagedWindowLayout(activate: false);
            return;
        }

        var handle = GetCurrentActiveManagedWindowHandle();
        if (handle == IntPtr.Zero ||
            NativeMethods.GetWindow(handle, NativeMethods.GW_HWNDNEXT) == _mainWindowHandle)
        {
            return;
        }

        Services.WindowManager.PlaceWindowzBehindManagedWindow(handle, _mainWindowHandle);
    }

    /// <summary>
    /// managed ウィンドウが前景になったときに、最小化中の Windowz を戻す。
    /// WPF の WindowState 変更は Windowz をアクティブにして前景を奪うので、
    /// アクティブ化しない SW_SHOWNOACTIVATE で戻す (WPF は WM_SIZE で状態を追従する)。
    /// </summary>
    private void RestoreWindowzForManagedForeground()
    {
        if (WindowState != WindowState.Minimized)
            return;

        // StateChanged より先に Activated が発生しても、タスクバー再クリックの最小化と
        // 誤判定しないよう復元時刻を先に記録する。
        _restoredFromMinimizeTick = Environment.TickCount64;
        _activeManagedWindowHandle = IntPtr.Zero;

        // SW_SHOWNOACTIVATE は最大化していた Windowz を通常サイズで戻してしまう。
        // 最大化に戻るべきときは WPF に任せる (一瞬 Windowz が前景になるが、調停が managed へ戻す)。
        const int WPF_RESTORETOMAXIMIZED = 0x0002;
        var placement = new NativeMethods.WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>()
        };
        if (NativeMethods.GetWindowPlacement(_mainWindowHandle, ref placement) &&
            (placement.flags & WPF_RESTORETOMAXIMIZED) != 0)
        {
            WindowState = WindowState.Maximized;
            return;
        }

        NativeMethods.ShowWindow(_mainWindowHandle, NativeMethods.SW_SHOWNOACTIVATE);
    }

    // ─────────────────────────── タスクバー ───────────────────────────

    private void SetupTaskbarActivationHook()
    {
        if (_taskbarMouseHook != IntPtr.Zero)
            return;

        _taskbarMouseHookProc = OnTaskbarMouseHook;
        _taskbarMouseHook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_MOUSE_LL,
            _taskbarMouseHookProc,
            NativeMethods.GetModuleHandle(null),
            0);
    }

    private void RemoveTaskbarActivationHook()
    {
        if (_taskbarMouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_taskbarMouseHook);
            _taskbarMouseHook = IntPtr.Zero;
        }

        _taskbarMouseHookProc = null;
    }

    private IntPtr OnTaskbarMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // BUTTONUP だけを見る。タスクバーボタンは UP で動作し、LL フックは
        // シェルにメッセージが届く前に呼ばれるので、記録は必ず Activated に先行する。
        // BUTTONDOWN でも記録すると、消費済みのクリックが同じクリックの UP で
        // 再武装されてしまい、_lastTaskbarClickTick のクリアが無意味になる。
        if (nCode >= 0 && wParam.ToInt32() == NativeMethods.WM_LBUTTONUP)
        {
            var point = Marshal.PtrToStructure<NativeMethods.POINT>(lParam);
            if (IsTaskbarWindowAtScreenPoint(point.X, point.Y))
            {
                _lastTaskbarClickTick = Environment.TickCount64;

                // シェルがクリックを処理する前なので、ここでの値がクリック直前の
                // アクティブアプリ (タスクバー系は除外済み)。
                _taskbarClickPreviousForeground = _lastNonTaskbarForegroundWindow;

                // タスクバーのクリックでは Z 順だけが変わり、前景の合図が来ないことがある。
                // シェルの処理後に一度状態を見直す。
                Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
                {
                    await Task.Delay(100);
                    _foregroundRecheckRequested = true;
                    RequestForegroundReconcile("taskbar click");
                });
            }
        }

        return NativeMethods.CallNextHookEx(_taskbarMouseHook, nCode, wParam, lParam);
    }

    private bool TryMinimizeWindowzFromTaskbarActivation()
    {
        long now = Environment.TickCount64;
        var currentManagedHandle = GetCurrentActiveManagedWindowHandle();

        var reason = ForegroundActivationPolicy.EvaluateTaskbarMinimize(
            suppressed: _suppressManagedWindowPromotion ||
                        _viewModel.IsCommandPaletteOpen ||
                        _viewModel.IsWindowPickerOpen,
            contentOrWebTabActive: _viewModel.IsContentTabActive || _viewModel.IsWebTabActive,
            hasActiveManagedWindow: currentManagedHandle != IntPtr.Zero,
            visibleManagedAppWasActiveAtClick: WasVisibleManagedAppActiveAtTaskbarClick(),
            pointerOnTaskbar: IsTaskbarPointerActivation(),
            followsRecentTaskbarClick: ForegroundActivationPolicy.FollowsRecentTaskbarClick(
                now,
                _lastTaskbarClickTick),
            nowTick: now,
            restoredFromMinimizeTick: _restoredFromMinimizeTick);

        if (reason != ForegroundActivationPolicy.TaskbarMinimizeSkipReason.None)
        {
            ActivationLog.Write("TaskbarMin",
                $"skip ({reason}): activeAtClick={ActivationLog.Describe(_taskbarClickPreviousForeground)} " +
                $"lastNonTaskbarFg={ActivationLog.Describe(_lastNonTaskbarForegroundWindow)} " +
                $"managed={ActivationLog.Describe(currentManagedHandle)}");
            return false;
        }

        ActivationLog.Write("TaskbarMin", "MATCH -> minimizing Windowz (taskbar re-click on visible managed app)");

        // 同じクリックを 2 度消費しないよう相関を切る。
        _lastTaskbarClickTick = 0;
        _taskbarClickPreviousForeground = IntPtr.Zero;
        CancelSwitchCompletion();
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (WindowState != WindowState.Minimized)
                WindowState = WindowState.Minimized;
        });
        return true;
    }

    private static bool IsInSameWindowGroup(IntPtr hwnd, IntPtr managed)
    {
        if (hwnd == IntPtr.Zero || managed == IntPtr.Zero)
            return false;
        if (hwnd == managed)
            return true;

        // Owned dialogs/popups belong to the same window group through their
        // root owner. Do not use process identity here: an application can
        // legitimately create another independent top-level window in the
        // same process (and therefore with its own taskbar button). Treating
        // that window as the managed target causes a pending promotion to
        // ForceForegroundWindow the original window back to the front.
        var rootOwner1 = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOTOWNER);
        var rootOwner2 = NativeMethods.GetAncestor(managed, NativeMethods.GA_ROOTOWNER);
        if (rootOwner1 == IntPtr.Zero) rootOwner1 = hwnd;
        if (rootOwner2 == IntPtr.Zero) rootOwner2 = managed;
        return rootOwner1 == rootOwner2;
    }

    private IntPtr GetCurrentActiveManagedWindowHandle()
    {
        var selectedTab = _viewModel.SelectedTab;
        if (selectedTab == null ||
            !_viewModel.TryGetExternallyManagedWindowHandle(selectedTab, out var handle))
        {
            return IntPtr.Zero;
        }

        return handle;
    }

    /// <summary>
    /// タスクバーをクリックした瞬間にアクティブだったアプリが、今画面に見えている
    /// managed ウィンドウかを判定する。タイル・ピン留めで同時表示中のウィンドウも
    /// 含める (アクティブタブのウィンドウとだけ突き合わせると、タイルの別スロットを
    /// 触っていた場合に再クリック最小化が効かなくなる)。
    /// </summary>
    private bool WasVisibleManagedAppActiveAtTaskbarClick()
    {
        var activeAtClick = _taskbarClickPreviousForeground;
        if (activeAtClick == IntPtr.Zero)
            return false;

        if (IsInSameWindowGroup(activeAtClick, GetCurrentActiveManagedWindowHandle()))
            return true;

        var tab = FindExternallyManagedTabForForegroundWindow(activeAtClick);
        return tab != null && _tabManager.IsCoVisibleWithActiveTab(tab);
    }

    private bool IsTaskbarPointerActivation()
    {
        if (!NativeMethods.GetCursorPos(out var cursorPos))
            return false;

        // Windowz の矩形内かは見ない。自動非表示のタスクバーは Windowz に重なって
        // 手前に表示されるため、矩形で弾くと再クリック最小化が一切効かなくなる。
        // WindowFromPoint はその座標で最前面のウィンドウを返すので、
        // タスクバーが返るなら実際にタスクバーが手前にある。
        if (!TryGetPointedWindowClassNames(cursorPos.X, cursorPos.Y, out var className, out var rootClassName))
            return false;

        // サムネイルプレビューも Windowz の上に重なって表示されるが、そこでのクリックは
        // Windows の挙動としては「アクティブにする」であって最小化トグルではない。
        // 再クリック最小化の対象からは外す (クリック記録の側では従来どおり数える)。
        if (IsTaskbarThumbnailClassName(className) || IsTaskbarThumbnailClassName(rootClassName))
            return false;

        return IsTaskbarClassName(className) || IsTaskbarClassName(rootClassName);
    }

    private static bool IsTaskbarWindowAtScreenPoint(int screenX, int screenY)
    {
        return TryGetPointedWindowClassNames(screenX, screenY, out var className, out var rootClassName) &&
               (IsTaskbarClassName(className) || IsTaskbarClassName(rootClassName));
    }

    private static bool TryGetPointedWindowClassNames(
        int screenX,
        int screenY,
        out string className,
        out string rootClassName)
    {
        className = string.Empty;
        rootClassName = string.Empty;

        var pointedWindow = NativeMethods.WindowFromPoint(new NativeMethods.POINT
        {
            X = screenX,
            Y = screenY
        });
        if (pointedWindow == IntPtr.Zero)
            return false;

        var root = NativeMethods.GetAncestor(pointedWindow, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero)
            root = pointedWindow;

        className = NativeMethods.GetWindowClassName(pointedWindow);
        rootClassName = NativeMethods.GetWindowClassName(root);
        return true;
    }

    private static bool IsTaskbarThumbnailClassName(string className)
    {
        return className is "TaskListThumbnailWnd";
    }

    private static bool IsTaskbarClassName(string className)
    {
        return className is "Shell_TrayWnd" or
               "Shell_SecondaryTrayWnd" or
               "MSTaskListWClass" or
               "MSTaskSwWClass" or
               "TaskListThumbnailWnd";
    }
}
