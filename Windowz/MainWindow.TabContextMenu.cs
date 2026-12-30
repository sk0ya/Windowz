using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace WindowzTabManager;

public partial class MainWindow
{
    private void TabItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not Models.TabItem tab)
            return;

        // 何も複数選択されていなければ、対象が分かるようメニューを開いている間だけ選択表示にする。
        bool autoSelected = _tabManager.GetMultiSelectedTabs().Count == 0;
        if (autoSelected)
            tab.IsMultiSelected = true;

        var menu = BuildTabContextMenu(tab);
        if (autoSelected)
            menu.Closed += (_, _) => ClearContextMenuSelection(tab);
        OpenTabBarMenu(menu, element);
        e.Handled = true;
    }

    // タブバーの右クリックメニューを開いている間は true。前景を managed ウィンドウへ渡さない。
    private bool _isTabBarMenuOpen;

    private void OpenTabBarMenu(ContextMenu menu, UIElement placementTarget)
    {
        menu.PlacementTarget = placementTarget;
        menu.Closed += (_, _) => _isTabBarMenuOpen = false;
        _isTabBarMenuOpen = true;
        menu.IsOpen = true;
    }

    // 選択を残しておくと、次の Ctrl+クリックで意図しないタブが複数選択に混ざる。
    private void ClearContextMenuSelection(Models.TabItem tab)
    {
        // タイル表示など選択を使う操作が選択を消費した後なら何もしない。
        // まだ自分だけが選ばれている状態なら、自動で付けた選択を外す。
        var selected = _tabManager.GetMultiSelectedTabs();
        if (selected.Count == 1 && selected[0] == tab)
            tab.IsMultiSelected = false;
    }

    /// <summary>タブの種類と状態に合う項目だけでメニューを組み立てる。</summary>
    private ContextMenu BuildTabContextMenu(Models.TabItem tab)
    {
        bool isWindowTab = !tab.IsContentTab && !tab.IsWebTab && tab.Window != null;

        var menu = new ContextMenu();

        if (isWindowTab)
            menu.Items.Add(CreateTabMenuItem(tab, "タブ名を変更", SymbolRegular.Rename20, RenameTab_Click));

        menu.Items.Add(BuildLayoutSubmenu(tab, canPin: isWindowTab || tab.IsWebTab));

        if (BuildAppSubmenu(tab, isWindowTab) is { } appSubmenu)
            menu.Items.Add(appSubmenu);

        menu.Items.Add(new Separator());

        if (isWindowTab)
            menu.Items.Add(CreateTabMenuItem(tab, "タブ管理を解除", SymbolRegular.PlugDisconnected20, ReleaseEmbed_Click));
        menu.Items.Add(CreateTabMenuItem(tab, "閉じる", SymbolRegular.Dismiss20, CloseTab_Click));

        return menu;
    }

    private MenuItem BuildLayoutSubmenu(Models.TabItem tab, bool canPin)
    {
        var submenu = CreateTabMenuItem(tab, "レイアウト", SymbolRegular.BoardSplit20);
        submenu.Items.Add(CreateTabMenuItem(tab, "タイル表示", SymbolRegular.Grid20, TileSelectedTabs_Click));

        if (canPin)
        {
            submenu.Items.Add(CreateTabMenuItem(tab, "左半分に固定", SymbolRegular.PanelLeft20, PinTabLeft_Click));
            submenu.Items.Add(CreateTabMenuItem(tab, "右半分に固定", SymbolRegular.PanelRight20, PinTabRight_Click));
        }

        bool canUntile = tab.TileLayout != null;
        bool canUnpin = _tabManager.PinnedHalf != null;
        if (canUntile || canUnpin)
            submenu.Items.Add(new Separator());
        if (canUntile)
            submenu.Items.Add(CreateTabMenuItem(tab, "タイル表示を解除", SymbolRegular.Dismiss20, ReleaseTile_Click));
        if (canUnpin)
            submenu.Items.Add(CreateTabMenuItem(tab, "固定を解除", SymbolRegular.PinOff20, UnpinTab_Click));

        return submenu;
    }

    /// <summary>登録状態 (チェックで表示) と実行ファイルの操作。対象のパスが無いタブでは null。</summary>
    private MenuItem? BuildAppSubmenu(Models.TabItem tab, bool isWindowTab)
    {
        var path = tab.IsWebTab ? tab.WebUrl : tab.Window?.ExecutablePath;
        if (string.IsNullOrEmpty(path) || !(isWindowTab || tab.IsWebTab))
            return null;

        var submenu = isWindowTab
            ? CreateTabMenuItem(tab, "アプリ", SymbolRegular.Apps20)
            : CreateTabMenuItem(tab, "ページ", SymbolRegular.Globe20);

        submenu.Items.Add(CreateTabToggleItem(tab, "スタートアップに登録",
            _settingsManager.IsInStartupApplications(path), ToggleStartup_Click));
        submenu.Items.Add(CreateTabToggleItem(tab, "Quick Launch に登録",
            _settingsManager.IsInQuickLaunchApps(path), ToggleQuickLaunch_Click));

        if (!isWindowTab)
            return submenu;

        if (_settingsManager.Settings.AutoEmbedNewWindows)
        {
            submenu.Items.Add(CreateTabToggleItem(tab, "自動埋め込みから除外",
                _settingsManager.IsAutoEmbedExcluded(path), ToggleAutoEmbedExclusion_Click));
        }

        submenu.Items.Add(new Separator());
        submenu.Items.Add(CreateTabMenuItem(tab, "ファイルパスをコピー", SymbolRegular.Copy20, CopyExePath_Click));
        submenu.Items.Add(CreateTabMenuItem(tab, "エクスプローラーで開く", SymbolRegular.FolderOpen20, OpenInExplorer_Click));
        return submenu;
    }

    private static MenuItem CreateTabMenuItem(
        Models.TabItem tab, string header, SymbolRegular icon, RoutedEventHandler? click = null)
    {
        var item = CreateMenuItem(header, icon, click);
        item.Tag = tab;
        return item;
    }

    private static MenuItem CreateTabToggleItem(
        Models.TabItem tab, string header, bool isChecked, RoutedEventHandler click)
    {
        var item = new MenuItem { Header = header, IsChecked = isChecked, Tag = tab };
        item.Click += click;
        return item;
    }

    private static MenuItem CreateMenuItem(string header, SymbolRegular icon, RoutedEventHandler? click = null)
    {
        var symbol = new SymbolIcon { Symbol = icon, FontSize = 16 };
        symbol.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        var item = new MenuItem { Header = header, Icon = symbol };
        if (click != null)
            item.Click += click;
        return item;
    }
}
