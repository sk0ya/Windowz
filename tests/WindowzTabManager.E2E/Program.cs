using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using static WindowzTabManager.E2E.Win32;

namespace WindowzTabManager.E2E;

/// <summary>
/// 実プロセスの Windowz を使う E2E テスト。
/// <para>
/// 隔離インスタンス (WINDOWZ_DATA_DIR) の Windowz を起動し、テスト用アプリ A/B を起動時埋め込みさせる。
/// タスクバークリックはシェルと同じ「第三者プロセスからの復元＋前景化」で再現する。
/// </para>
/// 環境変数 WINDOWZ_EXE で Windowz の実行ファイルを指定する (未指定ならビルド出力を探す)。
/// </summary>
internal static class Program
{
    private const string AppA = "E2E-A";
    private const string AppB = "E2E-B";
    private const string AppOther = "E2E-Other";

    private static int _failed;
    private static int _passed;
    private static int _skipped;
    private static readonly List<string> FailedNames = [];

    [STAThread]
    private static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2: 座標を物理ピクセルで扱う

        if (args.Length >= 2 && args[0] == "app")
            return TestApp.Run(args[1]);

        if (args.Length >= 1 && args[0] == "taskbar")
        {
            Taskbar.Dump();
            if (args.Length >= 2 && args[1] == "overflow")
                Taskbar.DumpOverflow();
            return 0;
        }

        string? filter = args.Length > 0 ? args[0] : null;
        int repeat = args.Length > 1 && int.TryParse(args[1], out var n) ? n : 1;

        var scenarios = new (string Name, Action<Fixture> Body)[]
        {
            ("TabClick_SwitchesAndFocusesApp", TabClick_SwitchesAndFocusesApp),
            ("ClickWindowzChrome_FromOtherApp_RaisesActiveApp", ClickWindowzChrome_FromOtherApp_RaisesActiveApp),
            ("TaskbarClickWindowz_FromOtherApp_RaisesActiveApp", TaskbarClickWindowz_FromOtherApp_RaisesActiveApp),
            ("TaskbarClickActiveApp_FromOtherApp_BringsWindowzBehind", TaskbarClickActiveApp_FromOtherApp_BringsWindowzBehind),
            ("TaskbarClickInactiveApp_SwitchesTab", TaskbarClickInactiveApp_SwitchesTab),
            ("TaskbarClickInactiveApp_Repeated", TaskbarClickInactiveApp_Repeated),
            ("MinimizeWindowz_ThenTaskbarClickWindowz_Restores", MinimizeWindowz_ThenTaskbarClickWindowz_Restores),
            ("MaximizedWindowz_MinimizeThenTaskbarClickApp_StaysMaximized", MaximizedWindowz_MinimizeThenTaskbarClickApp_StaysMaximized),
            ("MinimizeWindowz_ThenTaskbarClickActiveApp_Restores", MinimizeWindowz_ThenTaskbarClickActiveApp_Restores),
            ("MinimizeWindowz_ThenTaskbarClickInactiveApp_RestoresAndSwitches", MinimizeWindowz_ThenTaskbarClickInactiveApp_RestoresAndSwitches),
            ("TaskbarReclickActiveApp_MinimizesWindowz", TaskbarReclickActiveApp_MinimizesWindowz),
            ("ModalDialog_StaysVisibleAndFocused", ModalDialog_StaysVisibleAndFocused),
            ("ModalDialog_SurvivesTabSwitchRoundTrip", ModalDialog_SurvivesTabSwitchRoundTrip),
            ("ModalDialog_TaskbarClickFromOtherApp", ModalDialog_TaskbarClickFromOtherApp),
            ("ModelessOwnedWindow_StaysAboveApp", ModelessOwnedWindow_StaysAboveApp),
            ("UnownedSubWindow_IsNotCoveredOrStolen", UnownedSubWindow_IsNotCoveredOrStolen),
            ("HungApp_DoesNotFreezeWindowz", HungApp_DoesNotFreezeWindowz),
            ("MoveWindowz_AppFollows", MoveWindowz_AppFollows),
            ("MoveApp_WindowzFollows", MoveApp_WindowzFollows),
            ("ClickIntoApp_KeepsWindowzBehind", ClickIntoApp_KeepsWindowzBehind),
            ("RapidSwitching_TaskbarAndTabs", RapidSwitching_TaskbarAndTabs),
            ("ModalDialogOnInactiveTab_TaskbarClick", ModalDialogOnInactiveTab_TaskbarClick),
            ("PinnedApp_SettingsItemsAreClickable", PinnedApp_SettingsItemsAreClickable),
            ("TabContextMenu_SubmenusStayOpenAndWork", TabContextMenu_SubmenusStayOpenAndWork),
            // ── 本物のタスクバーをクリックする ──
            ("RealTaskbar_ClickInactiveApp_SwitchesTab", RealTaskbar_ClickInactiveApp_SwitchesTab),
            ("RealTaskbar_ClickActiveApp_FromOtherApp", RealTaskbar_ClickActiveApp_FromOtherApp),
            ("RealTaskbar_ClickWindowz_FromOtherApp", RealTaskbar_ClickWindowz_FromOtherApp),
            ("RealTaskbar_ReclickActiveApp_MinimizesAndRestores", RealTaskbar_ReclickActiveApp_MinimizesAndRestores),
            ("RealTaskbar_ReclickWindowz_MinimizesAndRestores", RealTaskbar_ReclickWindowz_MinimizesAndRestores),
            ("RealTaskbar_WindowzMinimized_ClickInactiveApp", RealTaskbar_WindowzMinimized_ClickInactiveApp),
            ("RealTaskbar_ModalDialog_ClickApp", RealTaskbar_ModalDialog_ClickApp),
            ("RealTaskbar_RapidSwitching", RealTaskbar_RapidSwitching),
            ("Probe_TaskbarOverflow", _ => { Taskbar.Dump(); Taskbar.DumpOverflow(); }),
        };

        var exe = ResolveWindowzExe();
        Console.WriteLine($"Windowz: {exe}");

        for (int r = 0; r < repeat; r++)
        {
            foreach (var (name, body) in scenarios)
            {
                if (filter != null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                RunScenario(exe, name, body);
            }
        }

        Console.WriteLine();
        Console.WriteLine($"E2E: {_passed} passed, {_failed} failed, {_skipped} skipped");
        foreach (var f in FailedNames) Console.WriteLine($"  FAILED: {f}");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunScenario(string exe, string name, Action<Fixture> body)
    {
        Console.Write($"[E2E] {name} ... ");
        Fixture? fx = null;
        try
        {
            fx = Fixture.Start(exe);
            body(fx);
            _passed++;
            Console.WriteLine("PASS");
        }
        catch (SkipException ex)
        {
            _skipped++;
            Console.WriteLine("SKIP");
            Console.WriteLine("    " + ex.Message);
        }
        catch (Exception ex)
        {
            _failed++;
            FailedNames.Add(name);
            Console.WriteLine("FAIL");
            Console.WriteLine("    " + ex.Message.Replace("\n", "\n    "));
            if (fx != null) Console.WriteLine("    log: " + fx.LogPath);
        }
        finally
        {
            fx?.Dispose();
        }
    }

    // ─────────────────────────── シナリオ ───────────────────────────

    private static void TabClick_SwitchesAndFocusesApp(Fixture fx)
    {
        fx.ClickTab(AppA);
        fx.AssertGroup(fx.A, "タブ A クリック");
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "タブ B クリック");
        fx.ClickTab(AppA);
        fx.AssertGroup(fx.A, "タブ A 再クリック");
    }

    private static void ClickWindowzChrome_FromOtherApp_RaisesActiveApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.ActivateOther();
        fx.ClickChrome();
        fx.AssertGroup(fx.B, "他アプリ前面から Windowz の余白クリック");
    }

    private static void TaskbarClickWindowz_FromOtherApp_RaisesActiveApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.ActivateOther();
        fx.TaskbarActivate(fx.W);
        fx.AssertGroup(fx.B, "他アプリ前面から Windowz のタスクバーボタン");
    }

    private static void TaskbarClickActiveApp_FromOtherApp_BringsWindowzBehind(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.ActivateOther();
        fx.TaskbarActivate(fx.B);
        fx.AssertGroup(fx.B, "他アプリ前面から表示中アプリのタスクバーボタン");
    }

    private static void TaskbarClickInactiveApp_SwitchesTab(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.ActivateOther();
        fx.TaskbarActivate(fx.A);
        fx.AssertGroup(fx.A, "他アプリ前面から非表示タブのタスクバーボタン");
        fx.TaskbarActivate(fx.B);
        fx.AssertGroup(fx.B, "Windowz 前面から別の非表示タブのタスクバーボタン");
    }

    private static void TaskbarClickInactiveApp_Repeated(Fixture fx)
    {
        for (int i = 0; i < 4; i++)
        {
            fx.TaskbarActivate(fx.A);
            fx.AssertGroup(fx.A, $"#{i} A");
            fx.TaskbarActivate(fx.B);
            fx.AssertGroup(fx.B, $"#{i} B");
        }
    }

    private static void MinimizeWindowz_ThenTaskbarClickWindowz_Restores(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.TaskbarMinimize(fx.W);
        fx.AssertMinimized("Windowz 最小化");
        fx.TaskbarActivate(fx.W);
        fx.AssertGroup(fx.B, "Windowz のタスクバーボタンで復元");
    }

    private static void MaximizedWindowz_MinimizeThenTaskbarClickApp_StaysMaximized(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        PostMessage(fx.W, WM_SYSCOMMAND, new IntPtr(0xF030 /*SC_MAXIMIZE*/), IntPtr.Zero);
        if (!WaitUntil(() => IsZoomed(fx.W), 2000))
            throw new Exception("Windowz が最大化されない");
        fx.AssertGroup(fx.B, "最大化後");
        fx.TaskbarMinimize(fx.B);
        fx.AssertMinimized("最小化");
        fx.TaskbarActivate(fx.B);
        fx.AssertGroup(fx.B, "アプリのタスクバーボタンで復元");
        if (!IsZoomed(fx.W))
            throw new Exception("最大化していた Windowz が通常サイズで復元された");
    }

    private static void MinimizeWindowz_ThenTaskbarClickActiveApp_Restores(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.TaskbarMinimize(fx.W);
        fx.AssertMinimized("Windowz 最小化");
        fx.TaskbarActivate(fx.B);
        fx.AssertGroup(fx.B, "アクティブタブアプリのタスクバーボタンで復元");
    }

    private static void MinimizeWindowz_ThenTaskbarClickInactiveApp_RestoresAndSwitches(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.TaskbarMinimize(fx.W);
        fx.AssertMinimized("Windowz 最小化");
        fx.TaskbarActivate(fx.A);
        fx.AssertGroup(fx.A, "非表示タブアプリのタスクバーボタンで復元");
    }

    private static void TaskbarReclickActiveApp_MinimizesWindowz(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        // 前面のウィンドウのボタンを再クリックすると、シェルはそのウィンドウを最小化する
        fx.TaskbarMinimize(fx.B);
        fx.AssertMinimized("表示中アプリのボタン再クリック");
        fx.TaskbarActivate(fx.B);
        fx.AssertGroup(fx.B, "もう一度クリックで復元");
    }

    private static void ModalDialog_StaysVisibleAndFocused(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        var dlg = fx.OpenDialog(fx.B, TestApp.CmdOpenOwnedDialog, AppB + " dialog");
        fx.AssertGroup(fx.B, "ダイアログ表示", expectedForeground: dlg);
        fx.ClickChrome();
        fx.AssertGroup(fx.B, "Windowz 余白クリック後もダイアログが前面", expectedForeground: dlg);
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "表示中タブのクリック後もダイアログが前面", expectedForeground: dlg);
        fx.ClickCenterOf(dlg);
        fx.AssertGroup(fx.B, "ダイアログをクリック", expectedForeground: dlg);
        PostMessage(fx.B, TestApp.CmdCloseOwnedDialog, IntPtr.Zero, IntPtr.Zero);
        fx.AssertGroup(fx.B, "ダイアログを閉じた後");
    }

    private static void ModalDialog_SurvivesTabSwitchRoundTrip(Fixture fx)
    {
        fx.ClickTab(AppB);
        var dlg = fx.OpenDialog(fx.B, TestApp.CmdOpenOwnedDialog, AppB + " dialog");
        fx.AssertGroup(fx.B, "ダイアログ表示", expectedForeground: dlg);
        fx.ClickTab(AppA);
        fx.AssertGroup(fx.A, "別タブへ");
        if (IsWindowVisible(dlg) && !IsIconic(fx.B))
            throw new Exception("別タブ表示中に B のダイアログが残っている");
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "戻るとダイアログが前面", expectedForeground: dlg);
    }

    private static void ModalDialog_TaskbarClickFromOtherApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        var dlg = fx.OpenDialog(fx.B, TestApp.CmdOpenOwnedDialog, AppB + " dialog");
        fx.AssertGroup(fx.B, "ダイアログ表示", expectedForeground: dlg);
        fx.ActivateOther();
        // 無効化されたウィンドウのボタンを押すと、シェルは最後にアクティブだったポップアップを前景にする
        fx.TaskbarActivate(dlg);
        fx.AssertGroup(fx.B, "他アプリ前面からタスクバー", expectedForeground: dlg);
        fx.ActivateOther();
        fx.TaskbarActivate(fx.W);
        fx.AssertGroup(fx.B, "他アプリ前面から Windowz のボタン", expectedForeground: dlg);
    }

    private static void ModelessOwnedWindow_StaysAboveApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        var tool = fx.OpenDialog(fx.B, TestApp.CmdOpenModelessOwned, AppB + " modeless");
        fx.AssertGroup(fx.B, "モードレス表示", expectedForeground: tool);
        fx.ClickInsideApp(fx.B);
        fx.AssertGroup(fx.B, "本体をクリック");
        fx.AssertAbove(tool, fx.B, "モードレスは本体より上");
        fx.ClickCenterOf(tool);
        fx.AssertGroup(fx.B, "モードレスをクリック", expectedForeground: tool);
        fx.ClickChrome();
        fx.AssertGroup(fx.B, "Windowz 余白クリック", expectedForeground: null);
        fx.AssertAbove(tool, fx.B, "モードレスは本体より上 (余白クリック後)");
    }

    private static void UnownedSubWindow_IsNotCoveredOrStolen(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        var sub = fx.OpenDialog(fx.B, TestApp.CmdOpenUnownedWindow, AppB + " sub");
        fx.AssertForegroundStays(sub, "同プロセスの独立ウィンドウが前景のまま");
        fx.AssertNotMinimized("独立ウィンドウ表示後");
        fx.ClickTab(AppA);
        fx.AssertGroup(fx.A, "タブ A");
        fx.TaskbarActivate(sub);
        fx.AssertForegroundStays(sub, "独立ウィンドウのタスクバーボタン");
        fx.AssertNotMinimized("独立ウィンドウのタスクバーボタン後");
    }

    private static void HungApp_DoesNotFreezeWindowz(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        PostMessage(fx.B, TestApp.CmdHang, new IntPtr(4000), IntPtr.Zero);
        Pump(200);
        fx.ClickTab(AppA);
        // WM_NULL の応答では判定できない (他プロセスへの送信待ちの間も送信メッセージは処理される)。
        // 実際にタブ切替が終わるまでの時間で、Windowz が固まっていないことを確かめる。
        fx.AssertGroup(fx.A, "ハング中にタブ A へ切替", timeoutMs: 1500, tolerateVisible: fx.B);
        fx.ClickTab(AppB);
        Pump(300);
        fx.ClickTab(AppA);
        fx.AssertGroup(fx.A, "ハング中に B→A を往復", timeoutMs: 1500, tolerateVisible: fx.B);
        Pump(3500);
        fx.AssertGroup(fx.A, "B のハング解除後も A のまま");
    }

    private static void MoveWindowz_AppFollows(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        GetWindowRect(fx.W, out var r);
        SetWindowPos(fx.W, IntPtr.Zero, r.Left + 60, r.Top + 40, r.Width - 80, r.Height - 50, SWP_NOZORDER | SWP_NOACTIVATE);
        fx.AssertGroup(fx.B, "Windowz 移動・リサイズ後");
    }

    private static void MoveApp_WindowzFollows(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        GetWindowRect(fx.B, out var r);
        SetWindowPos(fx.B, IntPtr.Zero, r.Left - 50, r.Top + 30, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        fx.AssertGroup(fx.B, "アプリ側の移動に Windowz が追従");
    }

    private static void ClickIntoApp_KeepsWindowzBehind(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.ActivateOther();
        fx.ClickInsideApp(fx.B);
        fx.AssertGroup(fx.B, "他アプリ前面からアプリ本体を直接クリック");
    }

    private static void RapidSwitching_TaskbarAndTabs(Fixture fx)
    {
        // 応答を待たずに連続で切り替えても、最後に選んだアプリに落ち着くこと
        for (int i = 0; i < 4; i++)
        {
            fx.TaskbarActivate(fx.A);
            Pump(60);
            fx.TaskbarActivate(fx.B);
            Pump(60);
        }
        fx.TaskbarActivate(fx.A);
        fx.AssertGroup(fx.A, "タスクバー連続切替の最後に A");
        for (int i = 0; i < 3; i++)
        {
            fx.ClickTab(AppB);
            Pump(40);
            fx.ClickTab(AppA);
            Pump(40);
        }
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "タブ連続クリックの最後に B");
    }

    private static void ModalDialogOnInactiveTab_TaskbarClick(Fixture fx)
    {
        // 非表示タブのアプリがダイアログを出している状態で、そのアプリをタスクバーから選ぶ
        fx.ClickTab(AppA);
        var dlg = fx.OpenDialog(fx.A, TestApp.CmdOpenOwnedDialog, AppA + " dialog");
        fx.AssertGroup(fx.A, "A のダイアログ表示", expectedForeground: dlg);
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "B へ切替");
        // A は最小化され、所有ダイアログも一緒に隠れている。A のボタンを押す操作
        fx.TaskbarActivate(fx.A);
        fx.AssertGroup(fx.A, "A をタスクバーから選ぶとタブ A へ、前景はダイアログ", expectedForeground: dlg);
    }

    private static void PinnedApp_SettingsItemsAreClickable(Fixture fx)
    {
        // 右半分に設定を表示し、A を左半分に固定する
        fx.ClickElement("MenuButton", AutomationElement.AutomationIdProperty);
        fx.ClickElement("設定");
        if (!WaitUntil(() => fx.IsSettingsTabSelected("GeneralTab"), 3000))
            throw new Exception("設定が表示されない");
        fx.ClickElement(AppA, right: true);
        fx.ClickElement("レイアウト");
        fx.ClickElement("左半分に固定");
        if (!WaitUntil(() => !IsIconic(fx.A), 3000))
            throw new Exception("A が固定表示されない\n" + fx.DumpState());
        Pump(500);

        foreach (var id in new[] { "HotkeyTab", "StartupTab", "AppLaunchTab" })
        {
            // 固定したアプリを操作した後に設定の項目をクリックする
            fx.ClickInsideApp(fx.A);
            if (!WaitUntil(() => GetForegroundWindow() == fx.A, 2000))
                throw new Exception("固定したアプリが前景にならない\n" + fx.DumpState());
            Pump(400);
            fx.ClickElement(id, AutomationElement.AutomationIdProperty);
            Pump(800); // 遅れて来るレイアウト更新で選択が戻されないこと
            if (!fx.IsSettingsTabSelected(id))
                throw new Exception($"設定の {id} をクリックしても選択されない\n" + fx.DumpState());
        }
    }

    private static void TabContextMenu_SubmenusStayOpenAndWork(Fixture fx)
    {
        // アプリのタブを表示中に右クリックしても、前景の受け渡しでメニューが閉じないこと
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");

        fx.ClickElement(AppB, right: true);
        fx.ClickElement("アプリ");
        Pump(1000);
        if (fx.FindElement("ファイルパスをコピー") == null)
            throw new Exception("アプリのサブメニューが開いたままにならない\n" + fx.DumpState());
        fx.ClickElement("Quick Launch に登録");
        var settingsPath = Path.Combine(fx.DataDir, "settings.json");
        if (!WaitUntil(() => HasQuickLaunchApp(settingsPath), 5000, pollMs: 100))
            throw new Exception("Quick Launch に登録されない");
        fx.AssertGroup(fx.B, "メニューを閉じた後");

        fx.ClickElement(AppB, right: true);
        fx.ClickElement("レイアウト");
        Pump(1000);
        fx.ClickElement("左半分に固定");
        Pump(500);
        fx.ClickElement(AppB, right: true);
        fx.ClickElement("レイアウト");
        fx.ClickElement("固定を解除"); // 固定できていなければこの項目は出ない
        fx.AssertGroup(fx.B, "固定を解除した後");

        fx.ClickElement(AppB, right: true);
        fx.ClickElement("タブ名を変更");
        // 開いたダイアログが前景を保ち、キー入力を受けられること
        Pump(800);
        if (Pid(GetForegroundWindow()) != (uint)fx.WindowzProcess.Id || GetForegroundWindow() == fx.W)
            throw new Exception("タブ名の変更ダイアログが前景にならない\n" + fx.DumpState());
        fx.ClickElement("キャンセル");
        fx.AssertGroup(fx.B, "ダイアログを閉じた後");
    }

    private static bool HasQuickLaunchApp(string settingsPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            return doc.RootElement.EnumerateObject().Any(p =>
                p.Name.Equals("quickLaunchApps", StringComparison.OrdinalIgnoreCase) &&
                p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return false; // 書き込み途中
        }
    }

    // ─────────────────────────── 本物のタスクバー ───────────────────────────

    private static string AppIdOf(string testAppTitle) => "WindowzE2E." + testAppTitle;

    private static void RealTaskbar_ClickInactiveApp_SwitchesTab(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        Taskbar.Click(AppIdOf(AppA));
        fx.AssertGroup(fx.A, "非表示タブ A のボタン");
        Taskbar.Click(AppIdOf(AppB));
        fx.AssertGroup(fx.B, "非表示タブ B のボタン");
    }

    private static void RealTaskbar_ClickActiveApp_FromOtherApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.ActivateOther();
        Taskbar.Click(AppIdOf(AppB));
        fx.AssertGroup(fx.B, "他アプリ前面から表示中タブ B のボタン");
    }

    private static void RealTaskbar_ClickWindowz_FromOtherApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        fx.ActivateOther();
        Taskbar.Click(fx.WindowzAppId);
        fx.AssertGroup(fx.B, "他アプリ前面から Windowz のボタン");
    }

    private static void RealTaskbar_ReclickActiveApp_MinimizesAndRestores(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        Taskbar.Click(AppIdOf(AppB));
        fx.AssertMinimized("前面の B のボタンを再クリック");
        Taskbar.Click(AppIdOf(AppB));
        fx.AssertGroup(fx.B, "もう一度クリックで復元");
    }

    private static void RealTaskbar_ReclickWindowz_MinimizesAndRestores(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        Taskbar.Click(fx.WindowzAppId);
        fx.AssertMinimized("B が前面のとき Windowz のボタンをクリック");
        Taskbar.Click(fx.WindowzAppId);
        fx.AssertGroup(fx.B, "もう一度クリックで復元");
    }

    private static void RealTaskbar_WindowzMinimized_ClickInactiveApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "前提");
        Taskbar.Click(AppIdOf(AppB));
        fx.AssertMinimized("最小化");
        Taskbar.Click(AppIdOf(AppA));
        fx.AssertGroup(fx.A, "最小化中に非表示タブ A のボタン");
    }

    private static void RealTaskbar_ModalDialog_ClickApp(Fixture fx)
    {
        fx.ClickTab(AppB);
        var dlg = fx.OpenDialog(fx.B, TestApp.CmdOpenOwnedDialog, AppB + " dialog");
        fx.AssertGroup(fx.B, "ダイアログ表示", expectedForeground: dlg);
        fx.ActivateOther();
        Taskbar.Click(AppIdOf(AppB));
        fx.AssertGroup(fx.B, "他アプリ前面から B のボタン", expectedForeground: dlg);
        Taskbar.Click(AppIdOf(AppA));
        fx.AssertGroup(fx.A, "A のボタン");
        Taskbar.Click(AppIdOf(AppB));
        fx.AssertGroup(fx.B, "B のボタンで戻るとダイアログが前面", expectedForeground: dlg);
    }

    private static void RealTaskbar_RapidSwitching(Fixture fx)
    {
        // 応答を待たずに連続で切り替えても、最後に選んだアプリに落ち着くこと
        for (int i = 0; i < 3; i++)
        {
            Taskbar.Click(AppIdOf(AppA));
            Pump(120);
            Taskbar.Click(AppIdOf(AppB));
            Pump(120);
        }
        Taskbar.Click(AppIdOf(AppA));
        fx.AssertGroup(fx.A, "連続切替の最後に A");
        fx.ClickTab(AppB);
        Pump(80);
        fx.ClickTab(AppA);
        Pump(80);
        fx.ClickTab(AppB);
        fx.AssertGroup(fx.B, "タブの連続クリックの最後に B");
    }

    // ─────────────────────────── フィクスチャ ───────────────────────────

    private static string ResolveWindowzExe()
    {
        var env = Environment.GetEnvironmentVariable("WINDOWZ_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env))
            return env;

        var dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++, dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "Windowz", "bin", "Debug", "net8.0-windows", "WindowzTabManager.exe");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("WindowzTabManager.exe が見つからない。WINDOWZ_EXE を指定する。");
    }

    internal sealed class Fixture : IDisposable
    {
        public Process WindowzProcess = null!;
        public IntPtr W, A, B;
        public Process? Other;
        public IntPtr OtherWindow;
        public string DataDir = "";
        public string WindowzAppId = "";
        public string LogPath => Path.Combine(DataDir, "logs", "activation.log");
        private readonly HashSet<uint> _appPids = [];
        private IntPtr _tolerateVisible;

        public static Fixture Start(string exe)
        {
            var fx = new Fixture();
            fx.DataDir = Path.Combine(Path.GetTempPath(), "WindowzE2E", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(fx.DataDir);

            // dotnet xxx.dll で起動されても、テストアプリは apphost の exe で起動する
            var self = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
            var settings = new
            {
                startupApplications = new[]
                {
                    new { path = self, arguments = $"app {AppA}", name = AppA, group = (string?)null, hideFromTaskbar = false },
                    new { path = self, arguments = $"app {AppB}", name = AppB, group = (string?)null, hideFromTaskbar = false },
                },
                closeWindowsOnExit = "StartupOnly",
                tabHeaderPosition = "Left",
                embedCloseAction = "CloseApp",
                autoEmbedNewWindows = false,
            };
            File.WriteAllText(Path.Combine(fx.DataDir, "settings.json"), JsonSerializer.Serialize(settings));

            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            psi.Environment["WINDOWZ_DATA_DIR"] = fx.DataDir;
            fx.WindowzProcess = Process.Start(psi)!;
            fx.WindowzAppId = Path.GetFullPath(exe);
            try
            {
                fx.WaitForStartup(self);
            }
            catch
            {
                fx.Dispose();
                throw;
            }
            return fx;
        }

        private void WaitForStartup(string self)
        {
            var fx = this;

            if (!WaitUntil(() =>
                {
                    fx.W = TopLevelWindows((uint)fx.WindowzProcess.Id)
                        .FirstOrDefault(h => IsWindowVisible(h) && ClassName(h).StartsWith("HwndWrapper[WindowzTabManager"));
                    fx.A = FindTopLevelByTitle(AppA);
                    fx.B = FindTopLevelByTitle(AppB);
                    return fx.W != IntPtr.Zero && fx.A != IntPtr.Zero && fx.B != IntPtr.Zero &&
                           !IsIconic(fx.B) && IsIconic(fx.A) && fx.IsInsideWindowz(fx.B);
                }, 20000))
            {
                throw new Exception($"起動時埋め込みが完了しない W={Describe(fx.W)} A={Describe(fx.A)} B={Describe(fx.B)}");
            }

            fx._appPids.Add(Pid(fx.A));
            fx._appPids.Add(Pid(fx.B));

            // 他アプリ: Windowz の上に重なる、管理外のウィンドウ
            fx.Other = Process.Start(new ProcessStartInfo(self, $"app {AppOther}") { UseShellExecute = false });
            WaitUntil(() => (fx.OtherWindow = FindTopLevelByTitle(AppOther)) != IntPtr.Zero, 5000);
            GetWindowRect(fx.W, out var wr);
            // タブバー (左) を覆わない位置に重ねる
            SetWindowPos(fx.OtherWindow, IntPtr.Zero, wr.Left + 300, wr.Top + 100, 500, 350, SWP_NOZORDER | SWP_NOACTIVATE);
            // 起動直後はタブの並び替え (起動設定の順) が後から走り、タブの位置が変わる。
            // 位置が落ち着くまで待ってからクリックする。
            string? lastLayout = null;
            WaitUntil(() =>
            {
                string layout = fx.DescribeTabLayout();
                bool stable = layout.Length > 0 && layout == lastLayout;
                lastLayout = layout;
                return stable;
            }, 5000, pollMs: 250);
            Pump(500); // 起動直後の遅延処理を落ち着かせる
        }

        public void Dispose()
        {
            try { Other?.Kill(); } catch { }
            try
            {
                if (!WindowzProcess.HasExited)
                {
                    PostMessage(W, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    if (!WindowzProcess.WaitForExit(8000)) WindowzProcess.Kill();
                }
            }
            catch { }
            foreach (var title in new[] { AppA, AppB })
            {
                var h = FindTopLevelByTitle(title);
                if (h != IntPtr.Zero) _appPids.Add(Pid(h));
            }
            foreach (var pid in _appPids)
            {
                try { Process.GetProcessById((int)pid).Kill(); } catch { }
            }
            Pump(300);
        }

        // ── 操作 ──

        public void ActivateOther()
        {
            if (!ForceForeground(OtherWindow))
                throw new Exception("他アプリを前景にできない (前景ロック)");
            Pump(400);
            if (IsAbove(W, OtherWindow))
                throw new Exception("他アプリを前景にしたのに Windowz がその上にいる");
        }

        /// <summary>
        /// タスクバーボタンのクリック相当。シェルと同じく、まずタスクバー自身が前景になり、
        /// 続いて SwitchToThisWindow (最小化中なら復元してアクティブ化) する。
        /// </summary>
        public void TaskbarActivate(IntPtr h)
        {
            var tray = FindTopLevelByClass("Shell_TrayWnd");
            if (tray != IntPtr.Zero)
            {
                ForceForeground(tray);
                Pump(20);
            }
            var before = GetForegroundWindow();
            for (int i = 0; i < 5; i++)
            {
                keybd_event(0x12, 0, 0, UIntPtr.Zero);
                keybd_event(0x12, 0, 2, UIntPtr.Zero);
                SwitchToThisWindow(h, true);
                if (WaitUntil(() => GetForegroundWindow() != before, 200, 5))
                    return;
            }
        }

        /// <summary>前景のウィンドウのボタン再クリック相当 (シェルは SC_MINIMIZE を送る)。</summary>
        public void TaskbarMinimize(IntPtr h)
        {
            PostMessage(h, WM_SYSCOMMAND, new IntPtr(SC_MINIMIZE), IntPtr.Zero);
        }

        public void ClickTab(string title)
        {
            var root = AutomationElement.FromHandle(W);
            var el = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, title));
            if (el == null)
                throw new Exception($"タブ '{title}' が見つからない");
            var rc = el.Current.BoundingRectangle;
            if (Environment.GetEnvironmentVariable("E2E_TRACE") == "1")
            {
                foreach (var h in new[] { A, B })
                {
                    var gi = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
                    GetGUIThreadInfo(GetWindowThreadProcessId(h, out _), ref gi);
                    Console.WriteLine($"    before click: {Title(h)} iconic={IsIconic(h)} thrActive={Title(gi.hwndActive)} thrFocus={Describe(gi.hwndFocus)}");
                }
            }
            if (Environment.GetEnvironmentVariable("E2E_VERBOSE") == "1")
                Console.WriteLine($"    click tab '{title}' at {rc} ({el.Current.ControlType.ProgrammaticName})");
            ClickOwned((int)(rc.Left + rc.Width / 2), (int)(rc.Top + rc.Height / 2));
        }

        /// <summary>Windowz のウィンドウ (メニューのポップアップを含む) から要素を探す。</summary>
        public AutomationElement? FindElement(string value, AutomationProperty? property = null)
        {
            var condition = new PropertyCondition(property ?? AutomationElement.NameProperty, value);
            foreach (var h in TopLevelWindows((uint)WindowzProcess.Id).Where(IsWindowVisible))
            {
                try
                {
                    var el = AutomationElement.FromHandle(h).FindFirst(TreeScope.Subtree, condition);
                    if (el != null && !el.Current.BoundingRectangle.IsEmpty) return el;
                }
                catch (ElementNotAvailableException) { }
            }
            return null;
        }

        public void ClickElement(string value, AutomationProperty? property = null, bool right = false)
        {
            AutomationElement? el = null;
            if (!WaitUntil(() => (el = FindElement(value, property)) != null, 3000, pollMs: 100))
                throw new Exception($"要素 '{value}' が見つからない");
            Pump(200); // メニューの表示アニメーションを待つ
            var rc = el!.Current.BoundingRectangle;
            ClickOwned((int)(rc.Left + rc.Width / 2), (int)(rc.Top + rc.Height / 2), right);
        }

        /// <summary>テスト対象以外 (普段使いの Windowz など) を誤ってクリックしないよう、相手を確かめて押す。</summary>
        private void ClickOwned(int x, int y, bool right = false)
        {
            var target = WindowFromPoint(new POINT { X = x, Y = y });
            uint pid = Pid(target);
            if (pid != (uint)WindowzProcess.Id && !_appPids.Contains(pid))
                throw new Exception($"({x},{y}) にテスト対象外のウィンドウがある: {Describe(target)}\n" + DumpState());
            Click(x, y, right);
        }

        public bool IsSettingsTabSelected(string automationId) =>
            FindElement(automationId, AutomationElement.AutomationIdProperty) is { } el &&
            ((SelectionItemPattern)el.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected;

        public string DescribeTabLayout()
        {
            var root = AutomationElement.FromHandle(W);
            var parts = new List<string>();
            foreach (var title in new[] { AppA, AppB })
            {
                var el = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, title));
                if (el == null) return "";
                parts.Add($"{title}:{el.Current.BoundingRectangle}");
            }
            return string.Join("|", parts);
        }

        /// <summary>Windowz のタイトルバー余白をクリックする。</summary>
        public void ClickChrome()
        {
            GetWindowRect(W, out var r);
            ClickOwned(r.Left + r.Width / 2, r.Top + 12);
        }

        public void ClickInsideApp(IntPtr app)
        {
            GetWindowRect(app, out var r);
            ClickOwned(r.Left + r.Width / 2, r.Top + r.Height * 2 / 3);
        }

        public void ClickCenterOf(IntPtr h)
        {
            GetWindowRect(h, out var r);
            Click(r.Left + r.Width / 2, r.Top + r.Height / 2);
        }

        public IntPtr OpenDialog(IntPtr app, uint cmd, string title)
        {
            PostMessage(app, cmd, IntPtr.Zero, IntPtr.Zero);
            IntPtr dlg = IntPtr.Zero;
            if (!WaitUntil(() => (dlg = FindTopLevelByTitle(title)) != IntPtr.Zero && IsWindowVisible(dlg), 3000))
                throw new Exception($"'{title}' が開かない");
            return dlg;
        }

        // ── 検査 ──

        public bool IsInsideWindowz(IntPtr app)
        {
            if (!GetVisibleRect(W, out var w) || !GetVisibleRect(app, out var a)) return false;
            const int tol = 2;
            return a.Left >= w.Left - tol && a.Top >= w.Top - tol &&
                   a.Right <= w.Right + tol && a.Bottom <= w.Bottom + tol &&
                   a.Width > w.Width / 2 && a.Height > w.Height / 2;
        }

        /// <summary>
        /// 「Windowz + 表示中アプリ」が 1 つのウィンドウとして正しい状態かを、時間内に成立し、
        /// その後も崩れない (遅れて来る処理に壊されない) ことまで確認する。
        /// </summary>
        public void AssertGroup(IntPtr active, string step, IntPtr? expectedForeground = default, int timeoutMs = 2500,
            IntPtr tolerateVisible = default)
        {
            _tolerateVisible = tolerateVisible;
            // default(IntPtr?) は「アプリ本体が前景で、フォーカスが編集欄」を意味する
            bool checkFocus = expectedForeground == null || expectedForeground == IntPtr.Zero;
            string? last = null;
            bool trace = Environment.GetEnvironmentVariable("E2E_TRACE") == "1";
            long t0 = Environment.TickCount64;
            bool ok = WaitUntil(() =>
            {
                last = CheckGroup(active, expectedForeground, checkFocus);
                if (trace)
                {
                    GetWindowRect(active, out var ar);
                    var gi = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
                    GetGUIThreadInfo(GetWindowThreadProcessId(active, out _), ref gi);
                    Console.WriteLine($"      +{Environment.TickCount64 - t0}ms {Title(active)} {ar} iconic={IsIconic(active)} fg={Title(GetForegroundWindow())} " +
                        $"thrActive={Title(gi.hwndActive)} thrFocus={Describe(gi.hwndFocus)} capture={Describe(gi.hwndCapture)} flags=0x{gi.flags:X} -> {last ?? "OK"}");
                }
                return last == null;
            }, timeoutMs, pollMs: trace ? 50 : 20);
            if (ok)
            {
                Pump(700);
                last = CheckGroup(active, expectedForeground, checkFocus);
                if (last != null) last = "一度成立した後に崩れた: " + last;
            }
            if (last != null)
                throw new Exception($"[{step}] {last}\n{DumpState()}");
        }

        private string? CheckGroup(IntPtr active, IntPtr? expectedForeground, bool checkFocus)
        {
            if (IsIconic(W) || !IsWindowVisible(W)) return "Windowz が最小化/非表示";
            if (!IsWindowVisible(active) || IsIconic(active)) return $"{Title(active)} が表示されていない";
            if (!IsInsideWindowz(active)) return $"{Title(active)} が Windowz の領域に収まっていない";
            foreach (var other in new[] { A, B })
            {
                if (other == active || !IsWindowVisible(other) || IsIconic(other)) continue;
                // ハング中のアプリは最小化要求を処理できない。表示中アプリより下にあればよい
                if (other == _tolerateVisible && IsAbove(active, other)) continue;
                return $"非アクティブの {Title(other)} が表示されたまま";
            }

            var fg = GetForegroundWindow();
            if (expectedForeground is { } ef && ef != IntPtr.Zero)
            {
                if (fg != ef) return $"前景が {Describe(fg)} (期待: {Describe(ef)})";
                if (!IsAbove(ef, active)) return "ダイアログがアプリ本体より下";
            }
            else if (expectedForeground == null && checkFocus)
            {
                if (fg != active) return $"前景が {Describe(fg)} (期待: {Describe(active)})";
                var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
                GetGUIThreadInfo(GetWindowThreadProcessId(active, out _), ref info);
                if (ClassName(info.hwndFocus) != "Edit")
                    return $"キーボードフォーカスが編集欄にない (focus={Describe(info.hwndFocus)})";
            }
            else
            {
                // 前景はアプリ本体かその所有ウィンドウであればよい
                if (fg != active && GetAncestor(fg, GA_ROOTOWNER) != active)
                    return $"前景が {Describe(fg)} (期待: {Title(active)} かその所有ウィンドウ)";
            }

            if (!IsAbove(active, W)) return $"{Title(active)} が Windowz より下";
            var between = WindowsBetween(active, W);
            if (between.Count > 0)
                return "Windowz とアプリの間に別ウィンドウ: " + string.Join(", ", between.Select(Describe));
            return null;
        }

        public void AssertMinimized(string step)
        {
            string? last = null;
            bool ok = WaitUntil(() => (last = CheckMinimized()) == null, 2500);
            if (ok) { Pump(1000); last = CheckMinimized(); if (last != null) last = "一度最小化した後に戻った: " + last; }
            if (last != null) throw new Exception($"[{step}] {last}\n{DumpState()}");
        }

        private string? CheckMinimized()
        {
            if (!IsIconic(W)) return "Windowz が最小化されていない";
            foreach (var h in new[] { A, B })
                if (IsWindowVisible(h) && !IsIconic(h)) return $"{Title(h)} が表示されたまま";
            return null;
        }

        public void AssertNotMinimized(string step)
        {
            if (IsIconic(W)) throw new Exception($"[{step}] Windowz が最小化された\n{DumpState()}");
        }

        public void AssertForegroundStays(IntPtr h, string step)
        {
            if (!WaitUntil(() => GetForegroundWindow() == h, 2000))
                throw new Exception($"[{step}] 前景にならない: fg={Describe(GetForegroundWindow())}\n{DumpState()}");
            Pump(1000);
            if (GetForegroundWindow() != h)
                throw new Exception($"[{step}] 前景を奪われた: fg={Describe(GetForegroundWindow())}\n{DumpState()}");
            if (!IsTopOfOverlaps(h))
                throw new Exception($"[{step}] {Title(h)} が他のウィンドウに覆われている\n{DumpState()}");
        }

        public void AssertAbove(IntPtr upper, IntPtr lower, string step)
        {
            if (!IsAbove(upper, lower))
                throw new Exception($"[{step}] {Title(upper)} が {Title(lower)} より下\n{DumpState()}");
        }

        private static bool IsAbove(IntPtr upper, IntPtr lower)
        {
            for (var h = GetWindow(upper, GW_HWNDNEXT); h != IntPtr.Zero; h = GetWindow(h, GW_HWNDNEXT))
                if (h == lower) return true;
            return false;
        }

        /// <summary>upper と lower の間にあって Windowz に重なる、無関係の可視ウィンドウ。</summary>
        private List<IntPtr> WindowsBetween(IntPtr upper, IntPtr lower)
        {
            var result = new List<IntPtr>();
            GetWindowRect(W, out var wr);
            uint wPid = Pid(W);
            for (var h = GetWindow(upper, GW_HWNDNEXT); h != IntPtr.Zero && h != lower; h = GetWindow(h, GW_HWNDNEXT))
            {
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                uint pid = Pid(h);
                if (pid == wPid || _appPids.Contains(pid)) continue;
                if (!GetVisibleRect(h, out var r) || r.Width <= 1 || r.Height <= 1) continue;
                if (r.Right <= wr.Left || r.Left >= wr.Right || r.Bottom <= wr.Top || r.Top >= wr.Bottom) continue;
                result.Add(h);
            }
            return result;
        }

        private static bool IsTopOfOverlaps(IntPtr target)
        {
            GetVisibleRect(target, out var t);
            foreach (var h in TopLevelWindows())
            {
                if (h == target) return true;
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                if (!GetVisibleRect(h, out var r) || r.Width <= 1 || r.Height <= 1) continue;
                if ((GetWindowLong(h, -20) & 0x8) != 0) continue; // TOPMOST (タスクバー等) は除外
                if (Pid(h) != Pid(target) &&
                    !(r.Right <= t.Left || r.Left >= t.Right || r.Bottom <= t.Top || r.Top >= t.Bottom))
                    return false;
            }
            return true;
        }

        public string DumpState()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"    fg={Describe(GetForegroundWindow())}");
            bool responds = Responds(W, 1000, out long respondMs);
            sb.AppendLine($"    Windowz responds={responds} ({respondMs}ms) hung={IsHungAppWindow(W)}");
            sb.AppendLine($"    W iconic={IsIconic(W)} A iconic={IsIconic(A)} vis={IsWindowVisible(A)} B iconic={IsIconic(B)} vis={IsWindowVisible(B)}");
            sb.AppendLine("    z-order (上から, 可視のみ, 先頭 12 件):");
            int n = 0;
            foreach (var h in TopLevelWindows())
            {
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                GetVisibleRect(h, out var r);
                if (r.Width <= 1 || r.Height <= 1) continue;
                sb.AppendLine($"      {Describe(h)} {r}");
                if (++n >= 12) break;
            }
            return sb.ToString().TrimEnd();
        }
    }

    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("user32")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32")] private static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32")] private static extern void SwitchToThisWindow(IntPtr h, bool altTab);

    private static IntPtr FindTopLevelByClass(string className) =>
        TopLevelWindows().FirstOrDefault(h => ClassName(h) == className);

    private static bool GetVisibleRect(IntPtr h, out RECT r)
    {
        if (DwmGetWindowAttribute(h, 9 /*EXTENDED_FRAME_BOUNDS*/, out r, Marshal.SizeOf<RECT>()) == 0)
            return true;
        return GetWindowRect(h, out r);
    }
}
