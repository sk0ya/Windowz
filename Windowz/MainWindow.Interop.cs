using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WindowzTabManager;

public partial class MainWindow
{
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_ACTIVATE = 0x0006;
        const int WM_WINDOWPOSCHANGED = 0x0047;
        const int WM_MOUSEACTIVATE = 0x0021;
        const int WM_NCHITTEST = 0x0084;
        const int WM_NCPAINT   = 0x0085;
        const int WM_GETMINMAXINFO = 0x0024;
        const int WM_WINDOWPOSCHANGING = 0x0046;
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_SETTINGCHANGE = 0x001A;
        const int WM_DPICHANGED = 0x02E0;
        const int HTCLIENT = 1;
        const int MA_ACTIVATE = 1;

        // 外部の managed HWND と Windowz の間を移動した場合、WPF Activated や
        // EVENT_SYSTEM_FOREGROUND が通知されないことがある。WM_ACTIVATE は HWND 自身に
        // 届くため、タスクバー前景化の最終フォールバックとして使用する。
        if (msg == WM_ACTIVATE && (wParam.ToInt64() & 0xFFFF) != 0)
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                () => HandleWindowzForegroundEvent());
        }

        // タスクバークリックで Z-order だけが変わる場合は WM_ACTIVATE と WinEvent の
        // どちらも来ないため、位置変更完了後にも同じ条件付きフォールバックを確認する。
        if (msg == WM_WINDOWPOSCHANGED)
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                () => HandleWindowzForegroundEvent());
        }

        // RDP connect/disconnect and display configuration changes can leave a
        // maximized borderless window using the previous monitor work area.
        // Let WPF process the notification first, then re-read rcWork.
        if (msg is WM_DISPLAYCHANGE or WM_SETTINGCHANGE or WM_DPICHANGED)
            ScheduleMaximizedWorkAreaCorrection();

        // When the window is not active and the user clicks anywhere on it,
        // return MA_ACTIVATE so that Windows both activates Windowz AND passes
        // the click through to WPF on the very first click.  This covers all
        // hit-test zones including the top/corner resize borders (HTTOP,
        // HTTOPRIGHT, …) that overlap with the title-bar control buttons.
        // Resize drags are unaffected: the resize begins via WM_NCLBUTTONDOWN
        // after activation regardless of this return value.
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)MA_ACTIVATE;
        }

        // Suppress non-client area painting. Without this, events such as
        // positioning a managed (embedded) window cause Windows to repaint
        // the NC area with a white background.
        if (msg == WM_NCPAINT)
        {
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_NCHITTEST)
        {
            handled = true;
            var hit = HitTestResizeBorder(hwnd, lParam);
            return hit != IntPtr.Zero ? hit : (IntPtr)HTCLIENT;
        }

        if (msg == WM_GETMINMAXINFO)
        {
            WmGetMinMaxInfo(hwnd, lParam);
            handled = true;
        }

        if (msg == WM_WINDOWPOSCHANGING)
            ClampMaximizedWindowPosToWorkArea(hwnd, lParam);

        return IntPtr.Zero;
    }

    /// <summary>
    /// 最大化中のウィンドウ位置が決まる直前に、移動先モニターの作業領域（タスクバーを除いた領域）へ合わせる。
    /// <para>
    /// WM_GETMINMAXINFO だけでは足りない。あれは最大化を始めた時点のモニターで計算され、
    /// しかも Windows は ptMaxSize をプライマリモニター基準として解釈し直す
    /// （別モニターへの最大化・解像度や DPI の違うモニター・リモート接続では、
    /// モニター全体の大きさに置き換えられてタスクバーの下まで広がる）。
    /// 最大化状態での位置変更はすべてここを通るので、ここで作業領域に揃える。
    /// </para>
    /// </summary>
    private static void ClampMaximizedWindowPosToWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        if (!NativeMethods.IsZoomed(hwnd) || NativeMethods.IsIconic(hwnd))
            return;

        var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
        bool noMove = (pos.flags & NativeMethods.SWP_NOMOVE) != 0;
        bool noSize = (pos.flags & NativeMethods.SWP_NOSIZE) != 0;
        if (noMove && noSize)
            return;

        // 移動先の矩形（指定されていない成分は現在の値）がどのモニターにあるかで判定する
        if (!NativeMethods.GetWindowRect(hwnd, out var current))
            return;

        var proposed = new RECT
        {
            Left = noMove ? current.Left : pos.x,
            Top = noMove ? current.Top : pos.y,
        };
        proposed.Right = proposed.Left + (noSize ? current.Width : pos.cx);
        proposed.Bottom = proposed.Top + (noSize ? current.Height : pos.cy);

        var monitor = MonitorFromRect(ref proposed, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            return;

        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return;

        var work = monitorInfo.rcWork;
        if (work.Right <= work.Left || work.Bottom <= work.Top)
            return;

        pos.x = work.Left;
        pos.y = work.Top;
        pos.cx = work.Right - work.Left;
        pos.cy = work.Bottom - work.Top;
        pos.flags &= ~(NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
        Marshal.StructureToPtr(pos, lParam, false);
    }

    private static IntPtr NormalizeRootWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return IntPtr.Zero;

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        return root == IntPtr.Zero ? hwnd : root;
    }

    private static IntPtr NormalizeRootOwnerWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return IntPtr.Zero;

        var rootOwner = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOTOWNER);
        return rootOwner != IntPtr.Zero
            ? rootOwner
            : NormalizeRootWindowHandle(hwnd);
    }

    private bool IsPointInsideElement(FrameworkElement element, Point windowPoint)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return false;

        var topLeft = element.TranslatePoint(new Point(0, 0), this);
        return windowPoint.X >= topLeft.X &&
               windowPoint.X < topLeft.X + element.ActualWidth &&
               windowPoint.Y >= topLeft.Y &&
               windowPoint.Y < topLeft.Y + element.ActualHeight;
    }

    private bool IsScreenPointInsideWindow(int screenX, int screenY)
    {
        if (!IsLoaded || _mainWindowHandle == IntPtr.Zero)
            return false;

        // 物理ピクセルの実ウィンドウ矩形で判定する。呼び出し元は GetCursorPos 由来の
        // 物理座標を渡すため、DIP を経由せずそのまま突き合わせられる。
        // PointToScreen (物理) に ActualWidth (DIP) を足すと、表示スケール 100% 以外で
        // 判定矩形が 1/スケールに縮み、ウィンドウ右側・下側がウィンドウ外と誤判定される。
        if (!NativeMethods.GetWindowRect(_mainWindowHandle, out var rect))
            return false;

        return WindowHitTest.IsScreenPointInsideRect(
            rect.Left,
            rect.Top,
            rect.Right,
            rect.Bottom,
            screenX,
            screenY);
    }

    private bool IsScreenPointInsideWindowControlButton(int screenX, int screenY)
    {
        if (!IsLoaded)
            return false;

        try
        {
            var windowPoint = PointFromScreen(new Point(screenX, screenY));
            FrameworkElement[] buttons =
            [
                AddWindowButton,
                MenuButton,
                MinimizeButton,
                MaximizeButton,
                CloseButton
            ];

            foreach (var button in buttons)
            {
                if (IsPointInsideElement(button, windowPoint))
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private IntPtr HitTestResizeBorder(IntPtr hwnd, IntPtr lParam)
    {
        const int SideResizeBorderThicknessPx = 8;
        const int TopResizeBorderThicknessPx = 8;
        const int BottomResizeBorderThicknessPx = 8;
        const int HTLEFT = 10;
        const int HTRIGHT = 11;
        const int HTTOP = 12;
        const int HTTOPLEFT = 13;
        const int HTTOPRIGHT = 14;
        const int HTBOTTOM = 15;
        const int HTBOTTOMLEFT = 16;
        const int HTBOTTOMRIGHT = 17;

        if (WindowState == WindowState.Maximized)
            return IntPtr.Zero;

        if (!NativeMethods.GetWindowRect(hwnd, out var windowRect))
            return IntPtr.Zero;

        long lParamValue = lParam.ToInt64();
        int mouseX = unchecked((short)(lParamValue & 0xFFFF));
        int mouseY = unchecked((short)((lParamValue >> 16) & 0xFFFF));

        if (mouseX < windowRect.Left || mouseX > windowRect.Right ||
            mouseY < windowRect.Top || mouseY > windowRect.Bottom)
        {
            return IntPtr.Zero;
        }

        // Keep title-bar buttons clickable even when they overlap the custom
        // resize border.
        if (IsScreenPointInsideWindowControlButton(mouseX, mouseY))
            return IntPtr.Zero;

        bool onLeft = mouseX - windowRect.Left <= SideResizeBorderThicknessPx;
        bool onRight = windowRect.Right - mouseX <= SideResizeBorderThicknessPx;
        bool onTop = TopResizeBorderThicknessPx > 0 &&
                     mouseY - windowRect.Top <= TopResizeBorderThicknessPx;
        bool onBottom = windowRect.Bottom - mouseY <= BottomResizeBorderThicknessPx;

        if (onTop && onLeft) return (IntPtr)HTTOPLEFT;
        if (onTop && onRight) return (IntPtr)HTTOPRIGHT;
        if (onBottom && onLeft) return (IntPtr)HTBOTTOMLEFT;
        if (onBottom && onRight) return (IntPtr)HTBOTTOMRIGHT;
        if (onLeft) return (IntPtr)HTLEFT;
        if (onRight) return (IntPtr)HTRIGHT;
        if (onTop) return (IntPtr)HTTOP;
        if (onBottom) return (IntPtr)HTBOTTOM;

        return IntPtr.Zero;
    }

    private static void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MONITORINFO
            {
                cbSize = Marshal.SizeOf(typeof(MONITORINFO))
            };

            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                var workArea = monitorInfo.rcWork;
                var monitorArea = monitorInfo.rcMonitor;

                mmi.ptMaxPosition.X = workArea.Left - monitorArea.Left;
                mmi.ptMaxPosition.Y = workArea.Top - monitorArea.Top;
                mmi.ptMaxSize.X = workArea.Right - workArea.Left;
                mmi.ptMaxSize.Y = workArea.Bottom - workArea.Top;
            }
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    private const int MONITOR_DEFAULTTONEAREST = 2;

    /// <summary>
    /// Re-applies the monitor work area after WPF finishes transitioning to
    /// Maximized. This is needed for borderless windows because WPF's state
    /// transition can apply a second native rectangle after WM_GETMINMAXINFO.
    /// </summary>
    private void ScheduleMaximizedWorkAreaCorrection()
    {
        if (_mainWindowHandle == IntPtr.Zero)
            return;

        void Correct()
        {
            if (WindowState == WindowState.Maximized)
                ApplyMaximizedWorkArea();
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Correct);
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Correct);
    }

    private void ApplyMaximizedWorkArea()
    {
        if (_mainWindowHandle == IntPtr.Zero ||
            !NativeMethods.IsWindow(_mainWindowHandle))
        {
            return;
        }

        var monitor = MonitorFromWindow(_mainWindowHandle, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            return;

        var monitorInfo = new MONITORINFO
        {
            cbSize = Marshal.SizeOf<MONITORINFO>()
        };

        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return;

        var workArea = monitorInfo.rcWork;
        if (workArea.Right <= workArea.Left || workArea.Bottom <= workArea.Top)
            return;

        if (NativeMethods.GetWindowRect(_mainWindowHandle, out var currentRect) &&
            currentRect.Left == workArea.Left &&
            currentRect.Top == workArea.Top &&
            currentRect.Right == workArea.Right &&
            currentRect.Bottom == workArea.Bottom)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _mainWindowHandle,
            IntPtr.Zero,
            workArea.Left,
            workArea.Top,
            workArea.Right - workArea.Left,
            workArea.Bottom - workArea.Top,
            NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_FRAMECHANGED);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT lprc, int dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }
}
