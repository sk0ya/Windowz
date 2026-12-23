using System.Runtime.InteropServices;
using static WindowzTabManager.E2E.Win32;

namespace WindowzTabManager.E2E;

/// <summary>
/// Windowz に埋め込まれる側のテスト用アプリ (別プロセス)。
/// 一般的な Win32 アプリと同じく、アクティブ化時に直前のフォーカス (編集欄) を復元する。
/// ハーネスからは WM_APP 系メッセージで操作する。
/// </summary>
internal static class TestApp
{
    public const uint CmdOpenOwnedDialog = WM_APP + 1;   // 所有ダイアログを開く (owner を無効化 = モーダル)
    public const uint CmdCloseOwnedDialog = WM_APP + 2;
    public const uint CmdOpenUnownedWindow = WM_APP + 3; // 同プロセスの独立トップレベルウィンドウ
    public const uint CmdHang = WM_APP + 4;              // wParam ミリ秒ハング
    public const uint CmdActivateSelf = WM_APP + 5;      // アプリ自身が SetForegroundWindow
    public const uint CmdCloseUnownedWindow = WM_APP + 6;
    public const uint CmdOpenModelessOwned = WM_APP + 7; // 所有されたモードレスウィンドウ (検索ダイアログ等)

    private static IntPtr _main, _edit, _dialog, _unowned, _modeless, _savedFocus;
    private static string _title = "";
    private static readonly WndProc Proc = WindowProc;
    private static readonly WndProc SubProc = SubWindowProc;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    public static int Run(string title)
    {
        _title = title;
        // アプリごとに別のタスクバーボタンにする (同じ exe なのでそのままだとまとめられる)
        SetCurrentProcessExplicitAppUserModelID("WindowzE2E." + title);
        var hInst = Marshal.GetHINSTANCE(typeof(TestApp).Module);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Proc,
            hInstance = hInst,
            hbrBackground = (IntPtr)6,
            lpszClassName = "WindowzE2EApp",
        };
        RegisterClassEx(ref wc);
        var sub = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = SubProc,
            hInstance = hInst,
            hbrBackground = (IntPtr)16,
            lpszClassName = "WindowzE2ESub",
        };
        RegisterClassEx(ref sub);

        _main = CreateWindowEx(0, "WindowzE2EApp", title, WS_OVERLAPPEDWINDOW | WS_VISIBLE,
            300, 200, 640, 480, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
        _edit = CreateWindowEx(0x200, "EDIT", title + " edit", WS_CHILD | WS_VISIBLE | ES_MULTILINE,
            0, 0, 100, 100, _main, (IntPtr)1, hInst, IntPtr.Zero);
        SetFocus(_edit);

        while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref m);
            DispatchMessage(ref m);
        }
        return 0;
    }

    private static IntPtr CreateSub(string title, IntPtr owner, int x, int y)
    {
        return CreateWindowEx(0, "WindowzE2ESub", title,
            (owner != IntPtr.Zero ? WS_POPUP | WS_CAPTION | WS_SYSMENU : WS_OVERLAPPEDWINDOW) | WS_VISIBLE,
            x, y, 320, 200, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    private static IntPtr WindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        switch (msg)
        {
            case WM_SIZE:
                GetClientRect(h, out var rc);
                MoveWindow(_edit, 0, 0, rc.Width, rc.Height, true);
                return IntPtr.Zero;

            case WM_ACTIVATE:
                // 一般的な Win32 アプリのフォーカス保存・復元 (DefDlgProc や多くのアプリと同じ)
                if ((w.ToInt64() & 0xFFFF) == 0)
                {
                    var f = GetFocus();
                    if (f != IntPtr.Zero) _savedFocus = f;
                }
                else if (_savedFocus != IntPtr.Zero && IsWindowEnabled(h))
                {
                    SetFocus(_savedFocus);
                    return IntPtr.Zero;
                }
                break;

            case WM_SETFOCUS:
                SetFocus(_edit);
                return IntPtr.Zero;

            case CmdOpenOwnedDialog:
                if (_dialog == IntPtr.Zero)
                {
                    GetWindowRect(h, out var r);
                    _dialog = CreateSub(_title + " dialog", h, r.Left + 80, r.Top + 80);
                    EnableWindow(h, false);
                    SetForegroundWindow(_dialog);
                }
                return IntPtr.Zero;

            case CmdCloseOwnedDialog:
                if (_dialog != IntPtr.Zero)
                {
                    EnableWindow(h, true);
                    DestroyWindow(_dialog);
                    _dialog = IntPtr.Zero;
                }
                return IntPtr.Zero;

            case CmdOpenModelessOwned:
                if (_modeless == IntPtr.Zero)
                {
                    GetWindowRect(h, out var r);
                    _modeless = CreateSub(_title + " modeless", h, r.Left + 120, r.Top + 120);
                    SetForegroundWindow(_modeless);
                }
                return IntPtr.Zero;

            case CmdOpenUnownedWindow:
                if (_unowned == IntPtr.Zero)
                {
                    GetWindowRect(h, out var r);
                    _unowned = CreateSub(_title + " sub", IntPtr.Zero, r.Left + 160, r.Top + 40);
                    SetForegroundWindow(_unowned);
                }
                return IntPtr.Zero;

            case CmdCloseUnownedWindow:
                if (_unowned != IntPtr.Zero)
                {
                    DestroyWindow(_unowned);
                    _unowned = IntPtr.Zero;
                }
                return IntPtr.Zero;

            case CmdHang:
                Thread.Sleep((int)w.ToInt64());
                return IntPtr.Zero;

            case CmdActivateSelf:
                SetForegroundWindow(h);
                return IntPtr.Zero;

            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProc(h, msg, w, l);
    }

    private static IntPtr SubWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == WM_CLOSE)
        {
            if (h == _dialog)
            {
                EnableWindow(_main, true);
                _dialog = IntPtr.Zero;
            }
            else if (h == _modeless) _modeless = IntPtr.Zero;
            else if (h == _unowned) _unowned = IntPtr.Zero;
            DestroyWindow(h);
            return IntPtr.Zero;
        }
        return DefWindowProc(h, msg, w, l);
    }
}
