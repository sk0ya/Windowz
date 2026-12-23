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
        var rc = button?.Current.BoundingRectangle ?? System.Windows.Rect.Empty;
        // ボタンが多いとあふれ領域に入り、画面上に出ていない
        if (button == null || rc.IsEmpty || rc.Width < 4 || rc.Height < 4 || button.Current.IsOffscreen)
            throw new SkipException($"タスクバーに '{appId}' のボタンが表示されていない (あふれ領域など)");
        Win32.Click((int)(rc.Left + rc.Width / 2), (int)(rc.Top + rc.Height / 2));
    }
}

internal sealed class SkipException(string message) : Exception(message)
{
}
