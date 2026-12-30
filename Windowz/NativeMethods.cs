using System.Runtime.InteropServices;
using System.Text;

namespace WindowzTabManager;

internal static class NativeMethods
{
    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    public const int WH_MOUSE_LL = 14;
    public const int WM_LBUTTONUP = 0x0202;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(
        int idHook,
        LowLevelMouseProc lpfn,
        IntPtr hMod,
        uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;

    public const uint WS_CHILD = 0x40000000;
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_VISIBLE = 0x10000000;
    public const uint WS_CAPTION = 0x00C00000;
    public const uint WS_THICKFRAME = 0x00040000;
    public const uint WS_MINIMIZEBOX = 0x00020000;
    public const uint WS_MAXIMIZEBOX = 0x00010000;
    public const uint WS_SYSMENU = 0x00080000;
    public const uint WS_BORDER = 0x00800000;
    public const uint WS_DLGFRAME = 0x00400000;

    public const uint WS_EX_APPWINDOW = 0x00040000;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_TOPMOST = 0x00000008;
    public const uint WS_EX_LAYERED = 0x00080000;
    public const uint WS_EX_TRANSPARENT = 0x00000020;
    public const uint WS_EX_NOACTIVATE = 0x08000000;

    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);
    public static readonly IntPtr HWND_TOP = new(0);
    public static readonly IntPtr HWND_BOTTOM = new(1);

    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOREDRAW = 0x0008;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOCOPYBITS = 0x0100;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOSIZE = 0x0001;
    // 呼び出し元スレッドと対象ウィンドウのスレッドが異なる場合、
    // 位置変更メッセージを同期送信ではなくポストする。UIスレッドのブロックを防ぐ。
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;

    public const int SW_SHOW = 5;
    public const int SW_HIDE = 0;
    public const int SW_MINIMIZE = 6;
    public const int SW_RESTORE = 9;
    public const int SW_MAXIMIZE = 3;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_SHOWMINNOACTIVE = 7;

    public const uint RDW_INVALIDATE = 0x0001;
    public const uint RDW_ERASE = 0x0004;
    public const uint RDW_ALLCHILDREN = 0x0080;
    public const uint RDW_UPDATENOW = 0x0100;
    public const uint RDW_FRAME = 0x0400;

    public const int WM_CLOSE = 0x0010;
    public const int WM_HOTKEY = 0x0312;
    public const int VK_LBUTTON = 0x01;
    public const int VK_RBUTTON = 0x02;

    // Hotkey modifiers (MOD_*)
    public const uint MOD_NONE = 0x0000;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", SetLastError = true)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// 他プロセスのウィンドウには ShowWindow ではなくこちらを使う。ShowWindow は相手スレッドの
    /// 処理完了を待つため、相手がハングしていると Windowz の UI スレッドまで止まる。
    /// </summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsHungAppWindow(IntPtr hWnd);

    /// <summary>前景プロセスが、指定プロセスに前景化の権限を渡す。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AllowSetForegroundWindow(int dwProcessId);

    [StructLayout(LayoutKind.Sequential)]
    public struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    /// <summary>他スレッドのアクティブ/フォーカスウィンドウを、メッセージを送らずに取得する。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight,
        [MarshalAs(UnmanagedType.Bool)] bool bRepaint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass,
        string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo,
        [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    public const uint GA_ROOT = 2;
    public const uint GA_ROOTOWNER = 3;

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    public const uint GW_HWNDFIRST = 0;
    public const uint GW_HWNDNEXT  = 2;

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect);

    public const int RGN_DIFF = 4;

    [DllImport("gdi32.dll")]
    public static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int fnCombineMode);

    [DllImport("user32.dll")]
    public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, [MarshalAs(UnmanagedType.Bool)] bool bRedraw);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    public static string GetWindowTitle(IntPtr hWnd)
    {
        int length = GetWindowTextLength(hWnd);
        if (length == 0) return string.Empty;

        var sb = new StringBuilder(length + 1);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetWindowClassName(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        int length = GetClassName(hWnd, sb, sb.Capacity);
        return length > 0 ? sb.ToString() : string.Empty;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetLastActivePopup(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowEnabled(IntPtr hWnd);

    public static bool IsOwnedByWindow(IntPtr popup, IntPtr owner)
    {
        if (popup == IntPtr.Zero || owner == IntPtr.Zero || popup == owner)
            return false;

        var visited = new HashSet<IntPtr>();
        for (var current = GetWindow(popup, 4 /* GW_OWNER */);
             current != IntPtr.Zero && visited.Add(current);
             current = GetWindow(current, 4 /* GW_OWNER */))
        {
            if (current == owner)
                return true;
        }
        return false;
    }

    public static IntPtr GetManagedActivationTarget(IntPtr handle)
    {
        var foreground = GetForegroundWindow();
        if (IsOwnedByWindow(foreground, handle) && IsWindowVisible(foreground) && IsWindowEnabled(foreground))
            return foreground;

        var popup = GetLastActivePopup(GetAncestor(handle, GA_ROOTOWNER));
        if (IsOwnedByWindow(popup, handle) && IsWindowEnabled(popup))
        {
            if (IsWindowVisible(popup) && !IsIconic(popup))
                return popup;

            // モーダルダイアログ中 (本体が無効) は、本体を最小化から戻した直後でダイアログが
            // まだ再表示されていなくてもダイアログを対象にする。無効な本体を前景にすると
            // どこにもキーボードフォーカスが無くなる。
            if (!IsWindowEnabled(handle))
                return popup;
        }

        // 本体が無効なのに GetLastActivePopup がダイアログを返さないことがある
        // (最小化で一緒に隠れたダイアログなど)。本体に所有された有効なウィンドウを直接探す。
        if (!IsWindowEnabled(handle))
        {
            var owned = FindEnabledOwnedWindow(handle);
            if (owned != IntPtr.Zero)
                return owned;
        }

        return handle;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumThreadWindows(uint dwThreadId, EnumWindowsProc lpfn, IntPtr lParam);

    /// <summary>
    /// owner と同じスレッドのトップレベルウィンドウから、owner に所有された有効なウィンドウを探す。
    /// 表示中のものを優先する。メッセージは送らない。
    /// </summary>
    public static IntPtr FindEnabledOwnedWindow(IntPtr owner)
    {
        var thread = GetWindowThreadProcessId(owner, out _);
        if (thread == 0)
            return IntPtr.Zero;

        IntPtr visible = IntPtr.Zero;
        IntPtr hidden = IntPtr.Zero;
        EnumThreadWindows(thread, (hWnd, _) =>
        {
            if (hWnd != owner && IsWindowEnabled(hWnd) && IsOwnedByWindow(hWnd, owner))
            {
                if (IsWindowVisible(hWnd))
                {
                    visible = hWnd;
                    return false;
                }
                if (hidden == IntPtr.Zero)
                    hidden = hWnd;
            }
            return true;
        }, IntPtr.Zero);

        return visible != IntPtr.Zero ? visible : hidden;
    }

    /// <summary>
    /// 指定ウィンドウを前景にする。
    /// <para>
    /// Windowz 自身が前景なら SetForegroundWindow はそのまま許可される。そうでないときだけ、
    /// 現在の前景スレッドに一時的に入力をアタッチして前景ロックを越える。
    /// </para>
    /// <para>
    /// 対象スレッドにはアタッチしない。アタッチ中に対象がハングしていると Windowz まで止まる。
    /// また以前ここで呼んでいた SetFocus(対象) は、アプリ自身のフォーカス復元 (WM_ACTIVATE) を
    /// 上書きして編集欄などからフォーカスを奪っていた。フォーカスの復元はアプリに任せる。
    /// </para>
    /// </summary>
    public static bool ForceForegroundWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return false;

        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == hWnd) return true;

        var currentThread = GetCurrentThreadId();
        var foregroundThread = foregroundWindow != IntPtr.Zero
            ? GetWindowThreadProcessId(foregroundWindow, out _)
            : 0;

        // まず素直に頼む。Windowz が前景ならたいていこれで通り、他スレッドへのアタッチも要らない。
        if (SetForegroundWindow(hWnd) && GetForegroundWindow() == hWnd)
            return true;

        // 拒否された (前景ロック・起動直後でユーザー入力がまだ無い等)。
        // 前景スレッドと対象スレッドに一時的に入力をアタッチして、同じ入力状態の中で切り替える。
        // 応答しないスレッドにはアタッチしない (アタッチ中の呼び出しがハングに巻き込まれる)。
        var targetThread = GetWindowThreadProcessId(hWnd, out _);
        bool attachedForeground =
            foregroundThread != 0 && foregroundThread != currentThread &&
            !IsHungAppWindow(foregroundWindow) &&
            AttachThreadInput(currentThread, foregroundThread, true);
        bool attachedTarget =
            targetThread != 0 && targetThread != currentThread && targetThread != foregroundThread &&
            !IsHungAppWindow(hWnd) &&
            AttachThreadInput(currentThread, targetThread, true);
        try
        {
            SetForegroundWindow(hWnd);
            return GetForegroundWindow() == hWnd;
        }
        finally
        {
            if (attachedTarget)
                AttachThreadInput(currentThread, targetThread, false);
            if (attachedForeground)
                AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    public const uint SPI_GETWORKAREA = 0x0030;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);

    // マルチモニター DPI 取得
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const int MDT_EFFECTIVE_DPI = 0;

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    // --- DWM border color ---

    public const int DWMWA_BORDER_COLOR = 34;
    public const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
    public const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    // --- Process elevation check ---

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr TokenHandle, int TokenInformationClass,
        out int TokenInformation, int TokenInformationLength, out int ReturnLength);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenElevation = 20;

    /// <summary>
    /// Returns true if the process that owns the given window is running elevated (admin).
    /// </summary>
    public static bool IsProcessElevated(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint processId);
        if (processId == 0) return false;

        IntPtr hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (hProcess == IntPtr.Zero)
            return true; // Cannot open process — assume elevated

        try
        {
            if (!OpenProcessToken(hProcess, TOKEN_QUERY, out IntPtr hToken))
                return true; // Cannot get token — assume elevated

            try
            {
                if (GetTokenInformation(hToken, TokenElevation, out int elevation, sizeof(int), out _))
                    return elevation != 0;
                return true; // Query failed — assume elevated
            }
            finally
            {
                CloseHandle(hToken);
            }
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    public static bool TryGetVisibleWindowRect(IntPtr hwnd, out RECT rect)
    {
        rect = default;

        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            return false;

        int hr = DwmGetWindowAttribute(
            hwnd,
            DWMWA_EXTENDED_FRAME_BOUNDS,
            out rect,
            Marshal.SizeOf<RECT>());

        if (hr == 0 && rect.Width > 0 && rect.Height > 0)
            return true;

        return GetWindowRect(hwnd, out rect);
    }

    public static bool TryGetWindowFrameInsets(
        IntPtr hwnd,
        out int leftInset,
        out int topInset,
        out int rightInset,
        out int bottomInset)
    {
        leftInset = 0;
        topInset = 0;
        rightInset = 0;
        bottomInset = 0;

        if (!GetWindowRect(hwnd, out var windowRect))
            return false;

        if (!TryGetVisibleWindowRect(hwnd, out var visibleRect))
            return true;

        leftInset = Math.Max(0, visibleRect.Left - windowRect.Left);
        topInset = Math.Max(0, visibleRect.Top - windowRect.Top);
        rightInset = Math.Max(0, windowRect.Right - visibleRect.Right);
        bottomInset = Math.Max(0, windowRect.Bottom - visibleRect.Bottom);
        return true;
    }

    public const uint GW_OWNER = 4;

    /// <summary>
    /// 可視のオーナーウィンドウを持つか（ダイアログ・ポップアップの判定）。
    /// 非表示のオーナー（Delphi の TApplication や WinForms の駐車ウィンドウ等）を持つだけの
    /// メインウィンドウはダイアログ扱いしない。
    /// </summary>
    public static bool HasVisibleOwner(IntPtr hwnd)
    {
        var owner = GetWindow(hwnd, GW_OWNER);
        return owner != IntPtr.Zero && IsWindowVisible(owner);
    }

    /// <summary>
    /// processId のプロセスが excludedHandles 以外に可視のトップレベルウィンドウを持っているか。
    /// シェルの explorer.exe（タスクバー）や、他のウィンドウを開いている Chrome / Excel 等は true になる。
    /// </summary>
    public static bool ProcessHasOtherVisibleTopLevelWindows(int processId, IReadOnlySet<IntPtr> excludedHandles)
    {
        if (processId == 0)
            return false;

        bool found = false;
        EnumWindows((hWnd, _) =>
        {
            if (excludedHandles.Contains(hWnd) || !IsWindowVisible(hWnd))
                return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if ((int)pid != processId)
                return true;

            found = true;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }


    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);
}
