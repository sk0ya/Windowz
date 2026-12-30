using System.Runtime.InteropServices;
using System.Text;

namespace WindowzTabManager.E2E;

internal static class Win32
{
    public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEX
    {
        public uint cbSize, style;
        public WndProc lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public override string ToString() => $"({Left},{Top})-({Right},{Bottom}) {Width}x{Height}";
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct GUITHREADINFO
    {
        public int cbSize, flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public MOUSEINPUT mi; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    public const uint WS_OVERLAPPEDWINDOW = 0x00CF0000, WS_VISIBLE = 0x10000000, WS_CHILD = 0x40000000,
        WS_POPUP = 0x80000000, WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x00080000, WS_BORDER = 0x00800000,
        ES_MULTILINE = 0x0004;
    public const uint WM_DESTROY = 0x0002, WM_SIZE = 0x0005, WM_ACTIVATE = 0x0006, WM_SETFOCUS = 0x0007,
        WM_CLOSE = 0x0010, WM_NULL = 0x0000, WM_SYSCOMMAND = 0x0112, WM_APP = 0x8000;
    public const int SC_MINIMIZE = 0xF020, SC_RESTORE = 0xF120;
    public const int SW_HIDE = 0, SW_SHOWNORMAL = 1, SW_MINIMIZE = 6, SW_RESTORE = 9, SW_SHOW = 5;
    public const uint GW_HWNDNEXT = 2, GW_OWNER = 4;
    public const uint GA_ROOTOWNER = 3;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowEx(int ex, string cls, string? title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr lp);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32")] public static extern void PostQuitMessage(int code);
    [DllImport("user32")] public static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint remove);
    [DllImport("user32")] public static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32")] public static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32")] public static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32")] public static extern bool IsDialogMessage(IntPtr h, ref MSG m);
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool repaint);
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32")] public static extern bool EnableWindow(IntPtr h, bool enable);
    [DllImport("user32")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32")] public static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32")] public static extern IntPtr GetFocus();
    [DllImport("user32")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] public static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32")] public static extern IntPtr GetTopWindow(IntPtr h);
    [DllImport("user32")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
    [DllImport("user32")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32")] public static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("user32")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32")] public static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [DllImport("user32")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);

    public static string Title(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static uint Pid(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        return pid;
    }

    public static string Describe(IntPtr h)
    {
        if (h == IntPtr.Zero) return "0x0";
        return $"0x{h.ToInt64():X}('{Title(h)}' {ClassName(h)} pid={Pid(h)})";
    }

    public static List<IntPtr> TopLevelWindows(uint? pid = null)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (pid == null || Pid(h) == pid) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static IntPtr FindTopLevelByTitle(string title)
    {
        foreach (var h in TopLevelWindows())
            if (Title(h) == title) return h;
        return IntPtr.Zero;
    }

    /// <summary>メッセージを処理しながら待つ (ハーネス自身のウィンドウを応答可能に保つ)。</summary>
    public static void Pump(int ms)
    {
        var until = Environment.TickCount64 + ms;
        do
        {
            while (PeekMessage(out var m, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref m);
                DispatchMessage(ref m);
            }
            Thread.Sleep(5);
        } while (Environment.TickCount64 < until);
    }

    public static bool WaitUntil(Func<bool> cond, int timeoutMs, int pollMs = 20)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (cond()) return true;
            if (Environment.TickCount64 >= until) return false;
            Pump(pollMs);
        }
    }

    /// <summary>
    /// シェル (タスクバー) と同じように、第三者プロセスから対象を前景化する。
    /// テスト実行プロセスは通常前景権限を持たないため、Alt キーの打鍵で前景ロックを解除する。
    /// </summary>
    public static bool ForceForeground(IntPtr h)
    {
        // 前景ロックで拒否されたときだけやり直す。前景が一度でも動いたら成功とみなす:
        // Windowz は前景になった直後に managed ウィンドウへ前景を渡すので、
        // 「h が前景か」で再試行すると Windowz と前景を取り合ってしまう (実際のクリックは 1 回)。
        var before = GetForegroundWindow();
        if (before == h) return true;
        for (int i = 0; i < 5; i++)
        {
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(h);
            if (WaitUntil(() => GetForegroundWindow() != before, 150, 5))
                return true;
        }
        return false;
    }

    public static void Click(int x, int y, bool right = false, int stayMs = 30)
    {
        GetCursorPos(out var saved);
        SetCursorPos(x, y);
        Pump(30);
        var down = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = right ? 0x0008u : 0x0002u } };
        var up = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = right ? 0x0010u : 0x0004u } };
        if (SendInput(1, [down], Marshal.SizeOf<INPUT>()) != 1)
            throw new InvalidOperationException($"SendInput 失敗: {Marshal.GetLastWin32Error()}");
        Pump(30);
        SendInput(1, [up], Marshal.SizeOf<INPUT>());
        Pump(stayMs);
        SetCursorPos(saved.X, saved.Y);
    }

    public static bool Responds(IntPtr h, uint timeoutMs, out long elapsedMs)
    {
        var start = Environment.TickCount64;
        var r = SendMessageTimeout(h, WM_NULL, IntPtr.Zero, IntPtr.Zero, 0x0002 /*ABORTIFHUNG*/, timeoutMs, out _);
        elapsedMs = Environment.TickCount64 - start;
        return r != IntPtr.Zero;
    }
}
