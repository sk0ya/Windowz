using System.Collections.ObjectModel;
using System.Diagnostics;
using WindowzTabManager.Models;

namespace WindowzTabManager.Services;

public class WindowManager
{
    private readonly HashSet<IntPtr> _excludedHandles;
    private readonly Dictionary<IntPtr, ManagedWindowState> _managedWindowStates = new();
    // ドラッグ中の SWP_ASYNCWINDOWPOS 重複ポストを防ぐキャッシュ
    private readonly Dictionary<IntPtr, (int x, int y, int w, int h)> _lastAsyncPos = new();
    // DWM フレームインセットキャッシュ。インセットは物理ピクセルなので、ウィンドウの DPI
    // （別 DPI のモニターへ移ると変わる）と組で持ち、DPI が変わったら取り直す。
    private readonly Dictionary<IntPtr, (uint Dpi, int Left, int Top, int Right, int Bottom)> _frameInsetsCache = new();
    public string? LastEmbedFailureMessage { get; private set; }

    public ObservableCollection<WindowInfo> AvailableWindows { get; } = new();

    public WindowManager(SettingsManager settingsManager, IEnumerable<IntPtr>? excludedHandles = null)
    {
        _ = settingsManager;
        _excludedHandles = excludedHandles != null
            ? new HashSet<IntPtr>(excludedHandles)
            : new HashSet<IntPtr>();
    }

    public void RefreshWindowList()
    {
        AvailableWindows.Clear();
        var windows = EnumerateWindows(resolveIconAndElevation: true);
        foreach (var window in windows)
        {
            if (!_managedWindowStates.ContainsKey(window.Handle))
            {
                AvailableWindows.Add(window);
            }
        }
    }

    /// <summary>
    /// resolveIconAndElevation: false にすると各ウィンドウのアイコン抽出と昇格チェックを省略し、
    /// 起動時候補検出や既知ウィンドウの棚卸しなど表示を伴わない走査を大幅に高速化する。
    /// デフォルト値は用意しない: 呼び出し側に毎回明示させ、表示用途の呼び出しが
    /// うっかり軽量パスに倒れてアイコン/昇格情報を欠落させる事故を防ぐ。
    /// </summary>
    public List<WindowInfo> EnumerateWindows(bool resolveIconAndElevation)
    {
        var windows = new List<WindowInfo>();
        var currentProcessId = Environment.ProcessId;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (_excludedHandles.Contains(hWnd))
                return true;

            if (_managedWindowStates.ContainsKey(hWnd))
                return true;

            if (!IsValidWindow(hWnd, currentProcessId))
                return true;

            var windowInfo = WindowInfo.FromHandle(hWnd, resolveIconAndElevation);
            if (windowInfo != null)
            {
                windows.Add(windowInfo);
            }

            return true;
        }, IntPtr.Zero);

        return windows.OrderBy(w => w.ProcessName).ThenBy(w => w.Title).ToList();
    }

    private bool IsValidWindow(IntPtr hWnd, int currentProcessId)
    {
        // Must be visible
        if (!NativeMethods.IsWindowVisible(hWnd)) return false;

        // Get window style
        int style = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_STYLE);
        int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);

        // Skip child windows
        if ((style & (int)NativeMethods.WS_CHILD) != 0) return false;

        // Skip tool windows
        if ((exStyle & (int)NativeMethods.WS_EX_TOOLWINDOW) != 0) return false;

        // Must have a title
        string title = NativeMethods.GetWindowTitle(hWnd);
        if (string.IsNullOrWhiteSpace(title)) return false;

        // Skip our own window
        NativeMethods.GetWindowThreadProcessId(hWnd, out uint processId);
        if (processId == currentProcessId) return false;

        // Skip certain system windows
        string className = NativeMethods.GetWindowClassName(hWnd);
        if (IsSystemWindow(className)) return false;

        return true;
    }

    private bool IsSystemWindow(string className)
    {
        return className switch
        {
            "Progman" => true,
            "WorkerW" => true,
            "Shell_TrayWnd" => true,
            "Shell_SecondaryTrayWnd" => true,
            "Windows.UI.Core.CoreWindow" => true,
            "ApplicationFrameWindow" => true, // UWP host window
            _ => false
        };
    }

    public bool TryManageWindow(IntPtr handle)
    {
        LastEmbedFailureMessage = null;

        if (handle == IntPtr.Zero)
        {
            LastEmbedFailureMessage = "Failed to add window: invalid handle";
            return false;
        }

        if (_managedWindowStates.ContainsKey(handle))
        {
            LastEmbedFailureMessage = "Failed to add window: already managed";
            return false;
        }

        if (!IsWindowValid(handle))
        {
            LastEmbedFailureMessage = "Failed to add window: window is no longer valid";
            return false;
        }

        NativeMethods.GetWindowRect(handle, out var rect);

        // 最小化・最大化中の GetWindowRect は (-32000,-32000) や最大化サイズを返すため、
        // 解放時の復元には「元に戻したときの位置」を持つ WINDOWPLACEMENT を使う。
        var placement = new NativeMethods.WINDOWPLACEMENT
        {
            length = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>()
        };
        bool hasPlacement = NativeMethods.GetWindowPlacement(handle, ref placement);

        _managedWindowStates[handle] = new ManagedWindowState
        {
            OriginalRect = rect,
            OriginalPlacement = hasPlacement ? placement : null,
            WasVisible = NativeMethods.IsWindowVisible(handle),
            WasMinimized = NativeMethods.IsIconic(handle),
            WasMaximized = NativeMethods.IsZoomed(handle),
            OriginalExStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE)
        };

        // ドラッグ中の DWM クエリを避けるため、フレームインセットを先行キャッシュする。
        // 最小化・最大化中のインセットは通常表示と違うので、その場合は表示時に取る。
        TryCacheFrameInsets(handle);

        // タブ切替の表示・最小化は ShowWindowAsync で相手スレッドに任せるため、
        // その都度アニメーションを無効化して戻すことができない。管理中はずっと無効にしておく。
        SetTransitionsDisabled(handle, disabled: true);

        return true;
    }

    public bool IsManaged(IntPtr handle)
    {
        return _managedWindowStates.ContainsKey(handle);
    }

    /// <summary>
    /// managed window を (x, y, width, height) の可視領域に配置し、bringToFront なら前景にする。
    /// </summary>
    /// <returns>
    /// 前景化を見送ったとき true。最小化中のウィンドウは表示を非同期に依頼しただけで
    /// まだ最小化のままであり、その状態で前景にするとアプリがフォーカスを復元できない
    /// (最小化中のアクティブ化ではキーボードフォーカスが失われる)。呼び出し側は表示を
    /// 待ってから <see cref="NativeMethods.ForceForegroundWindow"/> する。
    /// </returns>
    public bool ActivateManagedWindow(
        IntPtr handle,
        int x,
        int y,
        int width,
        int height,
        bool bringToFront,
        IntPtr windWindowHandle = default,
        bool setZOrder = true)
    {
        if (!_managedWindowStates.ContainsKey(handle)) return false;
        if (!NativeMethods.IsWindow(handle))
        {
            ForgetManagedWindow(handle);
            return false;
        }

        // 所有ダイアログの表示中は親の Z-order を変更しない。
        // 遅延した前面化やレイアウト更新でもダイアログを背面に押し込まない。
        var activationTarget = NativeMethods.GetManagedActivationTarget(handle);
        if (activationTarget != handle)
            setZOrder = false;

        width = Math.Max(1, width);
        height = Math.Max(1, height);

        // ウィンドウがすでに表示済みかどうかを確認する。
        // ShowWindowNoAnimation (DwmSetWindowAttribute x2 + ShowWindow) は最小化または
        // 非表示の場合のみ必要。表示済みウィンドウへの SW_SHOWNOACTIVATE は実質 no-op だが、
        // クロスプロセス呼び出しコストが毎回かかるため、スキップする。
        bool alreadyVisible = !NativeMethods.IsIconic(handle) && NativeMethods.IsWindowVisible(handle);

        if (!alreadyVisible)
        {
            // 非同期: 相手がハングしていても Windowz は待たない。後続の SetWindowPos も
            // 同じスレッドのキューに積まれるので、復元 → 配置の順に処理される。
            if (bringToFront)
            {
                // 前景にする復元は、タスクバーから手で戻したときと同じく相手スレッド自身に
                // 「復元してアクティブ化」させる (SW_RESTORE)。最小化されたアプリはスレッド内で
                // 「アクティブだがフォーカスなし」のまま残っており、外から SetForegroundWindow
                // しても WM_ACTIVATE が来ないためフォーカスを戻せない (編集欄に入力できない)。
                NativeMethods.GetWindowThreadProcessId(handle, out uint pid);
                if (pid != 0)
                    NativeMethods.AllowSetForegroundWindow((int)pid);
                ShowWindowNoAnimation(handle, NativeMethods.SW_RESTORE);
            }
            else
            {
                // SW_SHOWNOACTIVATE: 最小化ウィンドウも復元するが、フォーカスは奪わない。
                ShowWindowNoAnimation(handle, NativeMethods.SW_SHOWNOACTIVATE);
            }
        }

        ConvertVisibleBoundsToWindowBounds(
            handle,
            x,
            y,
            width,
            height,
            out int windowX,
            out int windowY,
            out int windowWidth,
            out int windowHeight);

        // setZOrder=false のとき (タイル表示) は呼び出し元が RaiseTileWindowsAboveWindowz で
        // Z-order を一括設定するため、ここでは位置・サイズのみ更新する。
        uint flags = NativeMethods.SWP_NOACTIVATE;
        if (!setZOrder)
            flags |= NativeMethods.SWP_NOZORDER;

        if (!bringToFront && alreadyVisible)
        {
            // 位置・サイズ更新のみのパス (リサイズ・LocationChanged 等の高頻度呼び出し):
            // SWP_ASYNCWINDOWPOS でポストして UI スレッドをブロックしない。
            // _lastAsyncPos で重複ポストを抑制し、キュー蓄積を防ぐ。
            if (_lastAsyncPos.TryGetValue(handle, out var last) &&
                last.x == windowX && last.y == windowY && last.w == windowWidth && last.h == windowHeight)
            {
                if (setZOrder)
                    RepairManagedWindowZOrder(handle, windWindowHandle);
                return false;
            }

            _lastAsyncPos[handle] = (windowX, windowY, windowWidth, windowHeight);
            NativeMethods.SetWindowPos(
                handle,
                setZOrder ? NativeMethods.HWND_TOP : IntPtr.Zero,
                windowX, windowY, windowWidth, windowHeight,
                flags | NativeMethods.SWP_ASYNCWINDOWPOS);
            return false;
        }

        // アクティブ化・復元パス。
        // 他プロセスのウィンドウへの同期 SetWindowPos は相手の応答を待つため、ハング中の
        // アプリがあると Windowz ごと固まる。ここでも ASYNCWINDOWPOS でポストする。
        // 次回の MoveManagedWindowAsync が古い位置をキャッシュヒットしないよう _lastAsyncPos をクリア。
        _lastAsyncPos.Remove(handle);
        flags |= NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_ASYNCWINDOWPOS;

        bool positioned = NativeMethods.SetWindowPos(
            handle,
            setZOrder ? NativeMethods.HWND_TOP : IntPtr.Zero,
            windowX,
            windowY,
            windowWidth,
            windowHeight,
            flags);

        if (bringToFront && !alreadyVisible)
        {
            ActivationLog.Write("WinMgr",
                $"ActivateManagedWindow {ActivationLog.Describe(handle)} shown async; foreground deferred " +
                $"rect=({windowX},{windowY},{windowWidth}x{windowHeight})");
            return true;
        }

        bool foregroundActivated = false;
        List<IntPtr>? topmostWindowsBeforeActivation = null;
        if (bringToFront)
        {
            // タスクバーから非 Topmost の managed window を前面化すると、
            // Windows の一時的な Z-order 更新や直後の Windowz 再配置によって、
            // 画面上にある別アプリの Topmost window が隠れることがある。
            // 前面化前の Topmost ウィンドウを記録し、処理の最後に順序を再確認する。
            topmostWindowsBeforeActivation = CaptureVisibleTopmostWindows();

            var foregroundBefore = NativeMethods.GetForegroundWindow();
            foregroundActivated = NativeMethods.ForceForegroundWindow(
                NativeMethods.GetManagedActivationTarget(handle));
            ActivationLog.Write("WinMgr",
                $"ActivateManagedWindow {ActivationLog.Describe(handle)} bringToFront " +
                $"alreadyVisible={alreadyVisible} positioned={positioned} rect=({windowX},{windowY},{windowWidth}x{windowHeight}) flags=0x{flags:X} setZ={setZOrder} " +
                $"foregroundActivated={foregroundActivated} " +
                $"fgBefore={ActivationLog.Describe(foregroundBefore)} " +
                $"fgAfter={ActivationLog.Describe(NativeMethods.GetForegroundWindow())}");
        }

        // z-order を直す必要があるのは managed window を前面に出すときだけ。
        // bringToFront=false の位置更新パス (ドラッグ・LocationChanged 等) では
        // SetWindowPos がアクセシビリティイベントを再発火させてループになるため呼ばない。
        if (bringToFront && foregroundActivated &&
            windWindowHandle != default && NativeMethods.IsWindow(windWindowHandle) &&
            NativeMethods.GetWindow(handle, NativeMethods.GW_HWNDNEXT) != windWindowHandle)
        {
            PlaceWindowzBehindManagedWindow(handle, windWindowHandle);
        }

        if (bringToFront && foregroundActivated && topmostWindowsBeforeActivation is { Count: > 0 })
            RestoreTopmostWindowOrder(topmostWindowsBeforeActivation);

        return false;
    }

    private static void RepairManagedWindowZOrder(IntPtr handle, IntPtr windWindowHandle)
    {
        if (windWindowHandle != default &&
            NativeMethods.IsWindow(windWindowHandle) &&
            NativeMethods.GetWindow(handle, NativeMethods.GW_HWNDNEXT) == windWindowHandle)
            return;

        NativeMethods.SetWindowPos(
            handle,
            NativeMethods.HWND_TOP,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE |
            NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_ASYNCWINDOWPOS);

        if (windWindowHandle != default &&
            NativeMethods.IsWindow(windWindowHandle) &&
            NativeMethods.GetWindow(handle, NativeMethods.GW_HWNDNEXT) != windWindowHandle)
        {
            PlaceWindowzBehindManagedWindow(handle, windWindowHandle);
        }
    }

    /// <summary>
    /// Windowz を managed window の直後 (すぐ下) に挿入する。
    /// 動かすのは Windowz 自身のウィンドウだけなので同期でよく、相手スレッドへのアタッチも要らない
    /// (以前は対象スレッドにアタッチしており、対象がハングすると Windowz も止まっていた)。
    /// </summary>
    public static void PlaceWindowzBehindManagedWindow(IntPtr handle, IntPtr windWindowHandle)
    {
        if (handle == IntPtr.Zero || windWindowHandle == IntPtr.Zero ||
            !NativeMethods.IsWindow(handle) || !NativeMethods.IsWindow(windWindowHandle))
        {
            return;
        }

        bool managedWindowIsTopmost =
            (NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE) &
             (int)NativeMethods.WS_EX_TOPMOST) != 0;

        NativeMethods.SetWindowPos(
            windWindowHandle,
            managedWindowIsTopmost ? NativeMethods.HWND_NOTOPMOST : handle,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE |
            NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE);
    }

    private static List<IntPtr> CaptureVisibleTopmostWindows()
    {
        var windows = new List<IntPtr>();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                return true;

            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & (int)NativeMethods.WS_EX_TOPMOST) == 0)
                return true;

            windows.Add(hWnd);
            return true;
        }, IntPtr.Zero);

        return windows;
    }

    private static void RestoreTopmostWindowOrder(IReadOnlyList<IntPtr> windows)
    {
        // EnumWindows は上から下の順で返るため、下から HWND_TOPMOST に戻すと
        // Topmost 同士の相対順序を保ったまま、非 Topmost ウィンドウより上に戻せる。
        for (int i = windows.Count - 1; i >= 0; i--)
        {
            var handle = windows[i];
            if (!NativeMethods.IsWindow(handle) || !NativeMethods.IsWindowVisible(handle))
                continue;

            // キャプチャ後にアプリ自身が Topmost を解除する場合がある。
            // その意思を尊重し、HWND_TOPMOST で再昇格させない。
            int exStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & (int)NativeMethods.WS_EX_TOPMOST) == 0)
                continue;

            NativeMethods.SetWindowPos(
                handle,
                NativeMethods.HWND_TOPMOST,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE |
                NativeMethods.SWP_ASYNCWINDOWPOS);
        }
    }

    /// <summary>
    /// ドラッグ中の軽量追従用。SWP_ASYNCWINDOWPOS でポストするため UIスレッドをブロックしない。
    /// ShowWindow・bringToFront は行わず位置・サイズのみ更新する。
    /// </summary>
    public void MoveManagedWindowAsync(IntPtr handle, int x, int y, int width, int height)
    {
        if (!_managedWindowStates.ContainsKey(handle)) return;
        if (!NativeMethods.IsWindow(handle)) return;

        ConvertVisibleBoundsToWindowBounds(
            handle,
            x,
            y,
            width,
            height,
            out int windowX,
            out int windowY,
            out int windowWidth,
            out int windowHeight);

        // 直前と同一座標への重複ポストをスキップしてキュー蓄積を防ぐ（RDP 環境で効果的）
        if (_lastAsyncPos.TryGetValue(handle, out var last) &&
            last.x == windowX && last.y == windowY && last.w == windowWidth && last.h == windowHeight)
            return;

        _lastAsyncPos[handle] = (windowX, windowY, windowWidth, windowHeight);

        NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            windowX,
            windowY,
            windowWidth,
            windowHeight,
            NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_ASYNCWINDOWPOS);
    }

    public void MinimizeManagedWindow(IntPtr handle)
    {
        if (!_managedWindowStates.ContainsKey(handle)) return;
        if (!NativeMethods.IsWindow(handle))
        {
            ForgetManagedWindow(handle);
            return;
        }

        // タスクバー非表示のツールウィンドウを最小化すると、Windows がデスクトップ下端に
        // 小さな最小化ウィンドウを表示することがあるため、非アクティブ時は隠す。
        if (IsHiddenFromTaskbar(handle))
        {
            if (NativeMethods.IsWindowVisible(handle))
                ShowWindowNoAnimation(handle, NativeMethods.SW_HIDE);
            return;
        }

        // 非アクティブタブのウィンドウを最小化する。
        if (!NativeMethods.IsIconic(handle))
            ShowWindowNoAnimation(handle, ChooseMinimizeCommand(handle));
    }

    /// <summary>
    /// 最小化の命令を選ぶ。
    /// <list type="bullet">
    /// <item>SW_MINIMIZE は「最小化して Z 順で次のウィンドウをアクティブにする」。対象がまだ
    /// アクティブだと思っている間に処理されると (応答の遅いアプリ・ハング明け)、前景が
    /// 無関係なウィンドウ (裏にあるブラウザ等) へ飛ぶ。</item>
    /// <item>SW_SHOWMINNOACTIVE はアクティブ状態に触れない。ただし対象が前景のまま最小化すると、
    /// 見えないウィンドウが前景に残る。</item>
    /// </list>
    /// 呼び出し側は先に新しいタブへ前景を渡してから最小化する。それでも対象 (かそのダイアログ) が
    /// 前景のままのときだけ SW_MINIMIZE で手放させ、通常は SW_SHOWMINNOACTIVE を使う。
    /// </summary>
    private static int ChooseMinimizeCommand(IntPtr handle)
    {
        if (NativeMethods.IsHungAppWindow(handle))
            return NativeMethods.SW_SHOWMINNOACTIVE;

        var foreground = NativeMethods.GetForegroundWindow();
        bool isForeground =
            foreground != IntPtr.Zero &&
            (foreground == handle ||
             NativeMethods.GetAncestor(foreground, NativeMethods.GA_ROOTOWNER) == handle);

        return isForeground ? NativeMethods.SW_MINIMIZE : NativeMethods.SW_SHOWMINNOACTIVE;
    }

    public void MinimizeAllManagedWindowsExcept(IntPtr handleToKeep)
    {
        foreach (var handle in _managedWindowStates.Keys.ToList())
        {
            if (handle == handleToKeep) continue;
            MinimizeManagedWindow(handle);
        }
    }

    /// <summary>指定ハンドルセット以外の管理ウィンドウをすべて最小化する（タイル表示用）</summary>
    public void MinimizeAllManagedWindowsExcept(IReadOnlySet<IntPtr> handlesToKeep)
    {
        foreach (var handle in _managedWindowStates.Keys.ToList())
        {
            if (handlesToKeep.Contains(handle)) continue;
            MinimizeManagedWindow(handle);
        }
    }

    /// <summary>
    /// 管理ウィンドウの表示状態を変える。アニメーションは管理開始時に無効化済み。
    /// ShowWindow は相手スレッドの処理完了を待つため、ハング中のアプリがあると Windowz の
    /// UI スレッドまで止まる。必ず非同期で依頼する。
    /// </summary>
    private static void ShowWindowNoAnimation(IntPtr handle, int nCmdShow)
    {
        NativeMethods.ShowWindowAsync(handle, nCmdShow);
    }

    private static void SetTransitionsDisabled(IntPtr handle, bool disabled)
    {
        int value = disabled ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(handle, NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, ref value, sizeof(int));
    }

    private static bool IsHiddenFromTaskbar(IntPtr handle)
    {
        System.Runtime.InteropServices.Marshal.SetLastPInvokeError(0);
        int exStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        if (exStyle == 0 && System.Runtime.InteropServices.Marshal.GetLastWin32Error() != 0)
            return false;

        return (exStyle & (int)NativeMethods.WS_EX_TOOLWINDOW) != 0 &&
               (exStyle & (int)NativeMethods.WS_EX_APPWINDOW) == 0;
    }

    private void ConvertVisibleBoundsToWindowBounds(
        IntPtr handle,
        int visibleX,
        int visibleY,
        int visibleWidth,
        int visibleHeight,
        out int windowX,
        out int windowY,
        out int windowWidth,
        out int windowHeight)
    {
        int boundedWidth = Math.Max(1, visibleWidth);
        int boundedHeight = Math.Max(1, visibleHeight);

        windowX = visibleX;
        windowY = visibleY;
        windowWidth = boundedWidth;
        windowHeight = boundedHeight;

        uint dpi = NativeMethods.GetDpiForWindow(handle);
        if (!_frameInsetsCache.TryGetValue(handle, out var insets) || insets.Dpi != dpi)
        {
            if (!TryCacheFrameInsets(handle, out insets))
                return;
        }

        windowX -= insets.Left;
        windowY -= insets.Top;
        windowWidth += insets.Left + insets.Right;
        windowHeight += insets.Top + insets.Bottom;
    }

    private bool TryCacheFrameInsets(IntPtr handle) => TryCacheFrameInsets(handle, out _);

    private bool TryCacheFrameInsets(
        IntPtr handle,
        out (uint Dpi, int Left, int Top, int Right, int Bottom) insets)
    {
        insets = default;
        if (!NativeMethods.TryGetWindowFrameInsets(
                handle,
                out int leftInset,
                out int topInset,
                out int rightInset,
                out int bottomInset))
        {
            return false;
        }

        insets = (NativeMethods.GetDpiForWindow(handle), leftInset, topInset, rightInset, bottomInset);

        // 最小化・最大化中の値は通常表示のインセットと異なるため、使うが保存しない
        if (!NativeMethods.IsIconic(handle) && !NativeMethods.IsZoomed(handle))
            _frameInsetsCache[handle] = insets;

        return true;
    }

    public void ReleaseManagedWindow(IntPtr handle)
    {
        if (!_managedWindowStates.TryGetValue(handle, out var state))
            return;

        _managedWindowStates.Remove(handle);
        _lastAsyncPos.Remove(handle);
        _frameInsetsCache.Remove(handle);

        if (!NativeMethods.IsWindow(handle))
            return;

        SetTransitionsDisabled(handle, disabled: false);

        // 非アクティブなタブのウィンドウは最小化（タスクバー非表示なら SW_HIDE）されている。
        // 位置の復元が Explorer 等でも確実に効くよう、いったん通常状態に戻してから復元する。
        if (NativeMethods.IsIconic(handle) || NativeMethods.IsZoomed(handle))
        {
            NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);
        }

        // exStyle を元に戻す（HideFromTaskbar で変更した WS_EX_TOOLWINDOW / WS_EX_APPWINDOW を含む）
        int currentExStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        if (currentExStyle != state.OriginalExStyle)
            NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, state.OriginalExStyle);

        if (state.OriginalPlacement is { } originalPlacement)
        {
            NativeMethods.SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

            // 通常位置（rcNormalPosition）と元の表示状態をまとめて戻す。
            // 最小化・最大化していたウィンドウも、ユーザーが元に戻したとき取り込み前の位置に出る。
            var placement = originalPlacement;
            placement.length = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>();
            placement.showCmd = state.WasMinimized ? NativeMethods.SW_SHOWMINNOACTIVE
                : state.WasMaximized ? NativeMethods.SW_MAXIMIZE
                : state.WasVisible ? NativeMethods.SW_RESTORE
                : NativeMethods.SW_HIDE;

            if (NativeMethods.SetWindowPlacement(handle, ref placement))
            {
                RedrawReleasedWindow(handle, state);
                return;
            }
        }

        if (state.OriginalRect.Width > 0 && state.OriginalRect.Height > 0)
        {
            bool restored = NativeMethods.SetWindowPos(
                handle,
                IntPtr.Zero,
                state.OriginalRect.Left,
                state.OriginalRect.Top,
                state.OriginalRect.Width,
                state.OriginalRect.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

            if (!restored)
            {
                NativeMethods.MoveWindow(
                    handle,
                    state.OriginalRect.Left,
                    state.OriginalRect.Top,
                    state.OriginalRect.Width,
                    state.OriginalRect.Height,
                    true);
            }
        }

        if (state.WasMinimized)
            NativeMethods.ShowWindow(handle, NativeMethods.SW_MINIMIZE);
        else if (state.WasMaximized)
            NativeMethods.ShowWindow(handle, NativeMethods.SW_MAXIMIZE);
        else if (state.WasVisible)
            NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);
        else
            NativeMethods.ShowWindow(handle, NativeMethods.SW_HIDE);

        RedrawReleasedWindow(handle, state);
    }

    private static void RedrawReleasedWindow(IntPtr handle, ManagedWindowState state)
    {
        if (state.WasVisible)
        {
            NativeMethods.RedrawWindow(
                handle,
                IntPtr.Zero,
                IntPtr.Zero,
                NativeMethods.RDW_INVALIDATE |
                NativeMethods.RDW_ERASE |
                NativeMethods.RDW_FRAME |
                NativeMethods.RDW_ALLCHILDREN |
                NativeMethods.RDW_UPDATENOW);
            NativeMethods.UpdateWindow(handle);
        }
    }

    /// <summary>
    /// 管理ウィンドウのタスクバー表示を切り替える。
    /// hide=true で WS_EX_TOOLWINDOW を付与し WS_EX_APPWINDOW を除去（タスクバーから非表示）。
    /// hide=false で元の exStyle の WS_EX_APPWINDOW ビットを復元し WS_EX_TOOLWINDOW を除去。
    /// </summary>
    public void ApplyTaskbarVisibility(IntPtr handle, bool hide)
    {
        if (!NativeMethods.IsWindow(handle)) return;

        System.Runtime.InteropServices.Marshal.SetLastPInvokeError(0);
        int current = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        // GetWindowLong が失敗すると 0 を返す。GetLastWin32Error で判別する。
        if (current == 0 && System.Runtime.InteropServices.Marshal.GetLastWin32Error() != 0) return;

        int newStyle;
        if (hide)
        {
            newStyle = (current | (int)NativeMethods.WS_EX_TOOLWINDOW) & ~(int)NativeMethods.WS_EX_APPWINDOW;
        }
        else
        {
            // 元の exStyle から WS_EX_APPWINDOW ビットを復元する
            int originalAppWindow = _managedWindowStates.TryGetValue(handle, out var state)
                ? state.OriginalExStyle & (int)NativeMethods.WS_EX_APPWINDOW
                : (int)NativeMethods.WS_EX_APPWINDOW;
            newStyle = (current & ~(int)NativeMethods.WS_EX_TOOLWINDOW) | originalAppWindow;
        }

        if (newStyle == current) return;

        NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, newStyle);
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    /// <summary>次の配置要求を重複抑止キャッシュに関係なく必ず送らせる。</summary>
    public void InvalidatePositionCache(IntPtr handle)
    {
        _lastAsyncPos.Remove(handle);
    }

    public void ForgetManagedWindow(IntPtr handle)
    {
        _managedWindowStates.Remove(handle);
        _frameInsetsCache.Remove(handle);
        _lastAsyncPos.Remove(handle);
    }

    public bool IsWindowValid(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return false;

        try
        {
            NativeMethods.GetWindowThreadProcessId(handle, out uint processId);
            if (processId == 0) return false;

            // Try to get process - if it throws, the window is gone
            using var process = Process.GetProcessById((int)processId);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    public void ArrangeTopmostWindows()
    {
        var currentProcessId = Environment.ProcessId;
        var topmostWindows = new List<(IntPtr Handle, NativeMethods.RECT Rect, string Title)>();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd)) return true;

            int style = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_STYLE);
            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);

            if ((style & (int)NativeMethods.WS_CHILD) != 0) return true;
            if ((exStyle & (int)NativeMethods.WS_EX_TOPMOST) == 0) return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint processId);
            if (processId == currentProcessId) return true;

            string className = NativeMethods.GetWindowClassName(hWnd);
            if (IsSystemWindow(className)) return true;

            NativeMethods.GetWindowRect(hWnd, out var rect);
            // Skip tiny helper windows (e.g. WPF internal 1x1 windows)
            if (rect.Width < 10 || rect.Height < 10) return true;

            string windowTitle = NativeMethods.GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(windowTitle)) windowTitle = $"(0x{hWnd:X})";
            topmostWindows.Add((hWnd, rect, windowTitle));

            return true;
        }, IntPtr.Zero);

        if (topmostWindows.Count == 0)
        {
            Debug.WriteLine("[ArrangeTopmost] No topmost windows found.");
            return;
        }

        var workArea = new NativeMethods.RECT();
        NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETWORKAREA, 0, ref workArea, 0);
        Debug.WriteLine($"[ArrangeTopmost] WorkArea: L={workArea.Left} T={workArea.Top} R={workArea.Right} B={workArea.Bottom}");

        int x = workArea.Right;
        int y = workArea.Bottom;
        int columnMaxWidth = 0;

        foreach (var (handle, rect, windowTitle) in topmostWindows)
        {
            int w = rect.Width;
            int h = rect.Height;

            if (y - h < workArea.Top)
            {
                x -= columnMaxWidth;
                y = workArea.Bottom;
                columnMaxWidth = 0;
            }

            int posX = x - w;
            int posY = y - h;

            bool result = NativeMethods.SetWindowPos(handle, NativeMethods.HWND_TOPMOST,
                posX, posY, w, h, NativeMethods.SWP_NOACTIVATE);
            if (!result)
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                Debug.WriteLine($"[ArrangeTopmost] {windowTitle} (0x{handle:X}) -> ({posX},{posY}) {w}x{h} SetWindowPos FAILED error={error}");
                result = NativeMethods.MoveWindow(handle, posX, posY, w, h, true);
                if (!result)
                {
                    error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    Debug.WriteLine($"[ArrangeTopmost] {windowTitle} (0x{handle:X}) MoveWindow FAILED error={error}");
                }
            }
            else
            {
                Debug.WriteLine($"[ArrangeTopmost] {windowTitle} (0x{handle:X}) -> ({posX},{posY}) {w}x{h} OK");
            }

            y -= h;
            if (w > columnMaxWidth) columnMaxWidth = w;
        }
    }

    private sealed class ManagedWindowState
    {
        public NativeMethods.RECT OriginalRect { get; init; }
        public NativeMethods.WINDOWPLACEMENT? OriginalPlacement { get; init; }
        public bool WasVisible { get; init; }
        public bool WasMinimized { get; init; }
        public bool WasMaximized { get; init; }
        public int OriginalExStyle { get; init; }
    }
}
