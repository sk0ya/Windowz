using System.Windows.Automation;
using static WindowzTabManager.E2E.Win32;

namespace WindowzTabManager.E2E;

/// <summary>本物のタスクバーのボタンを UI Automation で探してクリックする。</summary>
internal static class Taskbar
{
    public static IEnumerable<AutomationElement> Buttons()
    {
        var tray = AutomationElement.RootElement.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
        if (tray == null)
            yield break;

        var buttons = tray.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        foreach (AutomationElement b in buttons)
            yield return b;
    }

    public static void Dump()
    {
        foreach (var b in Buttons())
            Console.WriteLine($"{b.Current.Name} | {b.Current.AutomationId} | {b.Current.BoundingRectangle}");
    }

    public static void DumpOverflow()
    {
        var overflow = Buttons().FirstOrDefault(b => b.Current.AutomationId == "OverflowButton");
        Console.WriteLine($"overflow button: {overflow?.Current.BoundingRectangle}");
        if (overflow == null)
            return;
        var rc = overflow.Current.BoundingRectangle;
        Win32.Click((int)(rc.Left + rc.Width / 2), (int)(rc.Top + rc.Height / 2));
        Thread.Sleep(800);
        foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            string cls = w.Current.ClassName;
            if (!cls.Contains("Overflow", StringComparison.OrdinalIgnoreCase) && !cls.Contains("Xaml", StringComparison.OrdinalIgnoreCase))
                continue;
            Console.WriteLine($"window: {cls} '{w.Current.Name}' {w.Current.BoundingRectangle} hwnd=0x{w.Current.NativeWindowHandle:X}");
            foreach (AutomationElement b in w.FindAll(TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                Console.WriteLine($"  {b.Current.Name} | {b.Current.AutomationId} | {b.Current.BoundingRectangle} off={b.Current.IsOffscreen}");
        }
        Win32.keybd_event(0x1B, 0, 0, UIntPtr.Zero); // ESC で閉じる
        Win32.keybd_event(0x1B, 0, 2, UIntPtr.Zero);
    }

    /// <summary>
    /// AppUserModelID (明示指定がなければ exe のフルパス) でボタンを探す。
    /// ボタン名はアプリ名でウィンドウタイトルではないため、AutomationId ("Appid: ...") で照合する。
    /// </summary>
    public static AutomationElement? Find(string appId)
    {
        string expected = "Appid: " + appId;
        foreach (var b in Buttons())
        {
            if (string.Equals(b.Current.AutomationId, expected, StringComparison.OrdinalIgnoreCase))
                return b;
        }
        return null;
    }

    public static void Click(string appId)
    {
        var button = Find(appId);
        if (button != null && IsOnScreen(button))
        {
            ClickElement(button);
            return;
        }

        // ボタンが多いとあふれ領域 (「…」ボタンで開くフライアウト) に入る。そこから押すのもユーザー操作どおり
        var overflow = Buttons().FirstOrDefault(b => b.Current.AutomationId == "OverflowButton");
        if (overflow == null || !IsOnScreen(overflow))
            throw new SkipException($"タスクバーに '{appId}' のボタンが表示されていない");

        ClickElement(overflow);
        AutomationElement? inFlyout = null;
        Win32.WaitUntil(() => (inFlyout = FindInOverflow(appId)) != null, 2000, 50);
        if (inFlyout == null)
        {
            Win32.keybd_event(0x1B, 0, 0, UIntPtr.Zero);
            Win32.keybd_event(0x1B, 0, 2, UIntPtr.Zero);
            throw new SkipException($"あふれ領域にも '{appId}' のボタンがない");
        }
        ClickElement(inFlyout);
    }

    private static bool IsOnScreen(AutomationElement e)
    {
        var rc = e.Current.BoundingRectangle;
        return !rc.IsEmpty && rc.Width >= 4 && rc.Height >= 4 && !e.Current.IsOffscreen;
    }

    private static void ClickElement(AutomationElement e)
    {
        // ウィンドウの増減でボタンが並び替わっている最中に押すと別のボタンに当たるので、位置が落ち着くのを待つ
        var rc = e.Current.BoundingRectangle;
        for (int i = 0; i < 10; i++)
        {
            Win32.Pump(60);
            var now = e.Current.BoundingRectangle;
            if (now == rc)
                break;
            rc = now;
        }
        // Windowz は前景になった時点のカーソル位置で「タスクバーの再クリック」を判定する。
        // 実際の操作ではカーソルはタスクバー上に残るので、すぐには戻さない。
        Win32.Click((int)(rc.Left + rc.Width / 2), (int)(rc.Top + rc.Height / 2), stayMs: 400);

        // まれにクリックがジャンプリスト表示として扱われる。Windowz の動作とは無関係なので結果に数えない
        if (Win32.WaitUntil(IsJumpListForeground, 150, 15))
        {
            Win32.keybd_event(0x1B, 0, 0, UIntPtr.Zero);
            Win32.keybd_event(0x1B, 0, 2, UIntPtr.Zero);
            throw new SkipException("タスクバーのクリックでジャンプリストが開いた (テスト環境側の揺らぎ)");
        }
    }

    private static bool IsJumpListForeground()
    {
        var fg = Win32.GetForegroundWindow();
        return Win32.ClassName(fg) == "Windows.UI.Core.CoreWindow" &&
               Win32.Title(fg).Contains("ジャンプ リスト", StringComparison.Ordinal);
    }

    private static AutomationElement? FindInOverflow(string appId)
    {
        string expected = "Appid: " + appId;
        var tray = AutomationElement.RootElement.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
        if (tray == null)
            return null;
        int shellPid = tray.Current.ProcessId;
        foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children,
                     new PropertyCondition(AutomationElement.ProcessIdProperty, shellPid)))
        {
            if (w.Current.ClassName == "Shell_TrayWnd")
                continue;
            var b = w.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, expected));
            if (b != null && IsOnScreen(b))
                return b;
        }
        return null;
    }
}

internal sealed class SkipException(string message) : Exception(message)
{
}
