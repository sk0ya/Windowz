using System.IO;
using System.Runtime.InteropServices;
using WindowzTabManager.Models;
using WindowzTabManager.Services;

namespace WindowzTabManager.Tests;

/// <summary>
/// 2026-11 の不具合一斉修正の回帰テスト（実 Win32 ウィンドウを使うものは
/// WindowManagerIntegrationTests の TestWindowScope を使うため partial で同じクラスに置く）。
/// </summary>
internal static partial class WindowManagerIntegrationTests
{
    // ── アドレス欄の正規化（"http.cat" で Navigate が例外を投げて落ちていた） ──

    internal static void WebAddress_HostStartingWithHttp_IsTreatedAsSite()
    {
        AssertEqual("https://http.cat/", WebAddressInput.ToNavigableUrl("http.cat"), "http で始まるホスト名");
        AssertEqual("https://httpbin.org/get", WebAddressInput.ToNavigableUrl("httpbin.org/get"), "http で始まるホスト名＋パス");
    }

    internal static void WebAddress_LocalhostWithPort_UsesHttp()
    {
        AssertEqual("http://localhost:3000/", WebAddressInput.ToNavigableUrl("localhost:3000"), "localhost:ポート");
        AssertEqual("http://127.0.0.1:8080/api", WebAddressInput.ToNavigableUrl("127.0.0.1:8080/api"), "IPv4:ポート");
    }

    internal static void WebAddress_AbsoluteAndSearch_AreHandled()
    {
        AssertEqual("https://example.com/a?b=1", WebAddressInput.ToNavigableUrl(" https://example.com/a?b=1 "), "絶対 URL はそのまま");
        AssertEqual("https://example.com/", WebAddressInput.ToNavigableUrl("example.com"), "スキーム無しのドメイン");
        Assert(WebAddressInput.ToNavigableUrl("hello world").StartsWith("https://www.google.com/search?q=hello%20world"),
            "空白を含む入力は検索になるべき。");
        Assert(WebAddressInput.ToNavigableUrl("windowz").StartsWith("https://www.google.com/search?q="),
            "ドットの無い単語は検索になるべき。");
        Assert(WebAddressInput.ToNavigableUrl("javascript:alert(1)").StartsWith("https://www.google.com/search?q="),
            "javascript: などのスキームは開かず検索になるべき。");
        AssertEqual("about:blank", WebAddressInput.ToNavigableUrl("  "), "空入力");
    }

    // ── 終了時の強制終了の対象判定（explorer.exe や複数ウィンドウのアプリを巻き添えにしていた） ──

    internal static void ProcessWindows_OtherVisibleWindow_IsDetected()
    {
        using var first = new TestWindowScope(x: 30, y: 30);
        using var second = new TestWindowScope(x: 60, y: 60);
        int pid = Environment.ProcessId;

        Assert(NativeMethods.ProcessHasOtherVisibleTopLevelWindows(pid, new HashSet<IntPtr> { first.Handle }),
            "閉じるウィンドウ以外に可視ウィンドウがあれば true になるべき。");

        // テストプロセスがほかに可視ウィンドウを持たない環境でだけ、false 側も確かめる
        bool hasUnrelatedWindows =
            NativeMethods.ProcessHasOtherVisibleTopLevelWindows(pid, new HashSet<IntPtr> { first.Handle, second.Handle });
        if (hasUnrelatedWindows)
            return;

        DestroyWindow(second.Handle);
        Assert(!NativeMethods.ProcessHasOtherVisibleTopLevelWindows(pid, new HashSet<IntPtr> { first.Handle }),
            "閉じるウィンドウしか無ければ false になるべき。");
    }

    internal static void ForceKill_OwnProcessOrZero_IsNeverAllowed()
    {
        Assert(!TabManager.CanForceKillAfterClose(0, new HashSet<IntPtr>()), "PID 0 は殺さない。");
        Assert(!TabManager.CanForceKillAfterClose(Environment.ProcessId, new HashSet<IntPtr>()), "自プロセスは殺さない。");
    }

    internal static void StartupTab_AdoptedExistingWindow_IsNotClosedAsStartupApp()
    {
        var launched = new TabItem { IsLaunchedAtStartup = true };
        var adopted = new TabItem { IsLaunchedAtStartup = true, IsAdoptedExistingWindow = true };

        Assert(launched.ShouldCloseAsStartupApp, "自分で起動したウィンドウは終了時に閉じる対象。");
        Assert(!adopted.ShouldCloseAsStartupApp, "起動前から開いていたウィンドウは閉じる対象にしない。");
    }

    // ── 自動埋め込みがダイアログを拾っていた ──

    internal static void HasVisibleOwner_DistinguishesDialogs()
    {
        using var owner = new TestWindowScope();
        using var dialog = new TestWindowScope(owner: owner.Handle);
        using var hiddenOwner = new TestWindowScope(visible: false);
        using var mainOfHiddenOwner = new TestWindowScope(owner: hiddenOwner.Handle);

        Assert(NativeMethods.HasVisibleOwner(dialog.Handle), "可視オーナーを持つウィンドウはダイアログ扱い。");
        Assert(!NativeMethods.HasVisibleOwner(owner.Handle), "オーナーの無いウィンドウはダイアログではない。");
        Assert(!NativeMethods.HasVisibleOwner(mainOfHiddenOwner.Handle),
            "非表示のオーナーを持つだけのメインウィンドウ（Delphi 等）はダイアログ扱いしない。");
    }

    // ── 最小化中に取り込んだウィンドウを解放すると画面外 (-32000) に飛んでいた ──

    internal static void ReleaseManagedWindow_MinimizedAtEmbed_KeepsNormalPosition()
    {
        using var scope = new TempSettingsScope();
        var mgr = new WindowManager(scope.Manager);
        using var win = new TestWindowScope(x: 50, y: 60, width: 240, height: 160);

        var before = GetPlacement(win.Handle);
        ShowWindow(win.Handle, SW_MINIMIZE);
        Assert(IsIconic(win.Handle), "前提: 最小化されているべき。");

        mgr.TryManageWindow(win.Handle);
        mgr.ActivateManagedWindow(win.Handle, x: 700, y: 500, width: 500, height: 400, bringToFront: false);
        mgr.ReleaseManagedWindow(win.Handle);

        Assert(IsIconic(win.Handle), "解放後は元どおり最小化に戻るべき。");
        var after = GetPlacement(win.Handle);
        AssertNear(after.rcNormalPosition.Left, before.rcNormalPosition.Left, "NormalLeft", tolerance: 2);
        AssertNear(after.rcNormalPosition.Top, before.rcNormalPosition.Top, "NormalTop", tolerance: 2);
        AssertNear(after.rcNormalPosition.Width, before.rcNormalPosition.Width, "NormalWidth", tolerance: 2);
        AssertNear(after.rcNormalPosition.Height, before.rcNormalPosition.Height, "NormalHeight", tolerance: 2);
    }

    // ── 設定ファイルが壊れていると黙って既定値で上書きしていた ──

    internal static void Settings_UnreadableFile_IsBackedUpBeforeOverwrite()
    {
        using var scope = new TempSettingsScope();
        string dir = scope.DirectoryPath;
        string path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{ this is not json");

        var manager = new SettingsManager(dir);
        manager.SaveSettings();

        Assert(Directory.GetFiles(dir, "settings.json.corrupt-*").Length == 1,
            "読めなかった設定ファイルは退避されているべき。");
        Assert(!File.Exists(path + ".tmp"), "保存後に一時ファイルが残らないこと。");
        Assert(File.ReadAllText(path).TrimStart().StartsWith("{"), "保存は正しい JSON になるべき。");
    }

    private static NativeMethods.WINDOWPLACEMENT GetPlacement(IntPtr hwnd)
    {
        var placement = new NativeMethods.WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>()
        };
        NativeMethods.GetWindowPlacement(hwnd, ref placement);
        return placement;
    }

    private static void AssertEqual(string expected, string actual, string label)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException($"{label}: expected '{expected}' but was '{actual}'.");
    }
}

/// <summary>タイルの組み合わせ制約（コンテンツタブは表示領域が 1 つしかない）。</summary>
internal static class TileConstraintTests
{
    internal static void TileSpecificTabs_TwoContentTabs_IsRejected()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WindowzTabManager.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new SettingsManager(dir);
            var mgr = new TabManager(new WindowManager(settings), settings, null!);
            var settingsTab = mgr.AddContentTab("設定", "SettingsHub", activate: false);
            var quickLaunchTab = mgr.AddContentTab("Quick Launch", "QuickLaunch", activate: false);
            var webTab = mgr.AddWebTab("https://example.com", activate: false);

            if (mgr.TileSpecificTabs(new[] { settingsTab, quickLaunchTab }) != null)
                throw new InvalidOperationException("コンテンツタブ 2 つのタイルは作らないこと。");

            var tile = mgr.TileSpecificTabs(new[] { settingsTab, webTab });
            if (tile == null)
                throw new InvalidOperationException("コンテンツタブ 1 つ＋Web タブはタイルにできること。");

            if (mgr.AddTabToTile(quickLaunchTab, webTab) != null)
                throw new InvalidOperationException("既にコンテンツタブを含むタイルへ 2 つ目は追加しないこと。");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
