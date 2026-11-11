using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WindowzTabManager.Services;
using WindowzTabManager.Views;
namespace WindowzTabManager;

public partial class MainWindow
{
    private void WindowControlButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button)
            return;

        var action = GetWindowControlAction(button);
        if (action == WindowControlAction.None)
            return;

        BeginWindowControlAction(button, action);
        e.Handled = true;
    }

    private void BeginWindowControlAction(Button button, WindowControlAction action)
    {
        _pendingWindowControlAction = action;
        _pendingWindowControlButton = button;
        _suppressManagedWindowPromotion = true;
        CaptureMouse();
    }

    private void ClearWindowControlAction(bool keepManagedWindowPromotionSuppressed = false)
    {
        _pendingWindowControlAction = WindowControlAction.None;
        _pendingWindowControlButton = null;

        bool wasSuppressed = _suppressManagedWindowPromotion;
        if (!keepManagedWindowPromotionSuppressed)
        {
            _suppressManagedWindowPromotion = false;
            if (wasSuppressed)
                ScheduleForegroundWindowRecheck();
        }
    }

    private WindowControlAction GetWindowControlAction(Button button)
    {
        if (ReferenceEquals(button, AddWindowButton))
            return WindowControlAction.AddWindow;

        if (ReferenceEquals(button, MenuButton))
            return WindowControlAction.Menu;

        if (ReferenceEquals(button, MinimizeButton))
            return WindowControlAction.Minimize;

        if (ReferenceEquals(button, MaximizeButton))
            return WindowControlAction.Maximize;

        if (ReferenceEquals(button, CloseButton))
            return WindowControlAction.Close;

        if (ReferenceEquals(button, QuickLaunchSidebarButton))
            return WindowControlAction.QuickLaunch;

        return WindowControlAction.None;
    }

    private void ExecuteWindowControlAction(WindowControlAction action)
    {
        switch (action)
        {
            case WindowControlAction.AddWindow:
                ClearWindowControlAction();
                _viewModel.OpenWindowPickerCommand.Execute(null);
                break;

            case WindowControlAction.Menu:
                if (MenuButton.ContextMenu != null)
                {
                    var menu = MenuButton.ContextMenu;
                    menu.PlacementTarget = MenuButton;
                    SuppressManagedWindowPromotionUntilMenuClosed(menu);
                    menu.IsOpen = true;
                }
                else
                {
                    ClearWindowControlAction();
                }
                break;

            case WindowControlAction.Minimize:
                ClearWindowControlAction();
                WindowState = WindowState.Minimized;
                break;

            case WindowControlAction.Maximize:
                ClearWindowControlAction();
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                break;

            case WindowControlAction.Close:
                ClearWindowControlAction();
                Close();
                break;

            case WindowControlAction.QuickLaunch:
                ClearWindowControlAction();
                _viewModel.OpenContentTabCommand.Execute("QuickLaunch");
                break;
        }
    }

    private void SuppressManagedWindowPromotionUntilMenuClosed(ContextMenu menu)
    {
        if (!_suppressManagedWindowPromotion)
            return;

        RoutedEventHandler? closedHandler = null;
        closedHandler = (_, _) =>
        {
            menu.Closed -= closedHandler;
            ClearWindowControlAction();
        };
        menu.Closed += closedHandler;
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        ExecuteWindowControlAction(WindowControlAction.Menu);
    }

    private void OpenGeneralSettings_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsTab("GeneralSettings");
    }

    private void OpenHotkeySettings_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsTab("HotkeySettings");
    }

    private void OpenProcessInfo_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsTab("ProcessInfo");
    }

    private void OpenStartupSettings_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsTab("StartupSettings");
    }

    private void OpenQuickLaunchTab_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.OpenContentTabCommand.Execute("QuickLaunch");
    }

    private void OpenSettingsTab_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsTab("GeneralSettings");
    }

    private void OpenWebTab_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.OpenWebTabCommand.Execute(null);
    }

    private void TabItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e == null) throw new ArgumentNullException(nameof(e));
        if (sender is FrameworkElement element && element.Tag is Models.TabItem tab)
        {
            if (e.ClickCount == 2 && _currentTabPosition is "Left" or "Right")
            {
                ToggleTabBarCollapsed();
                e.Handled = true;
                return;
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                _viewModel.ToggleMultiSelectCommand.Execute(tab);
            }
            else
            {
                _tabManager.ClearMultiSelection();

                // タブ選択はマウスアップ時まで遅延させる。
                // これにより、コンテンツエリアへドラッグ中も元のタブが表示され続け、
                // ドロップ先として認識できる。
                _preDragActiveTab = _tabManager.ActiveTab;
                _dragTab = tab;
                _tabDragStartPoint = e.GetPosition(this);
                _isDraggingTab = false;
                // 管理ウィンドウ上でもマウスイベントを受信するためにキャプチャ
                CaptureMouse();
                StartTabDragPolling();
            }

            e.Handled = true;
        }
    }

    private void TabItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement element && element.Tag is Models.TabItem tab)
        {
            _viewModel.CloseTabCommand.Execute(tab);
            e.Handled = true;
        }
    }

    private void TabItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is Models.TabItem tab)
        {
            // If right-clicked tab is not multi-selected and no other tabs are multi-selected,
            // auto-select it for the context menu
            var selected = _tabManager.GetMultiSelectedTabs();
            if (selected.Count == 0)
            {
                tab.IsMultiSelected = true;
                _contextMenuAutoSelectedTab = tab;
            }
        }
    }

    // 右クリックでメニューのためだけに選択したタブ。メニューを閉じたら選択を戻す。
    // 残しておくと、次の Ctrl+クリックで意図しないタブが複数選択に混ざる。
    private Models.TabItem? _contextMenuAutoSelectedTab;

    private void TabContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        var tab = _contextMenuAutoSelectedTab;
        _contextMenuAutoSelectedTab = null;
        if (tab == null)
            return;

        // タイル表示など選択を使う操作が選択を消費した後なら何もしない。
        // まだ自分だけが選ばれている状態なら、自動で付けた選択を外す。
        var selected = _tabManager.GetMultiSelectedTabs();
        if (selected.Count == 1 && selected[0] == tab)
            tab.IsMultiSelected = false;
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is Models.TabItem tab)
        {
            _viewModel.CloseTabCommand.Execute(tab);
        }

        e.Handled = true;
    }

    private void TabContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.Tag is not Models.TabItem tab) return;

        bool isWindowTab = !tab.IsContentTab && !tab.IsWebTab && tab.Window != null;
        string? exePath = tab.Window?.ExecutablePath;
        string? path = tab.IsWebTab ? tab.WebUrl : exePath;

        bool canTile = isWindowTab || tab.IsWebTab || tab.IsContentTab;
        bool canUntile = tab.TileLayout != null;
        bool showTileSeparator = canTile || canUntile;

        bool canPin = isWindowTab || tab.IsWebTab;
        bool canUnpin = _tabManager.PinnedHalf != null;
        bool showPinSeparator = canPin || canUnpin;

        bool autoEmbedItemVisible = isWindowTab && !string.IsNullOrEmpty(exePath)
                                    && _settingsManager.Settings.AutoEmbedNewWindows;
        bool hasItemsAboveTile = isWindowTab || tab.IsWebTab;

        foreach (var rawItem in menu.Items)
        {
            if (rawItem is Separator sep)
            {
                sep.Visibility = sep.Tag?.ToString() switch
                {
                    "RegistrationSep" => isWindowTab ? Visibility.Visible : Visibility.Collapsed,
                    "FileOpsSep"      => isWindowTab ? Visibility.Visible : Visibility.Collapsed,
                    "AutoEmbedSep"    => autoEmbedItemVisible ? Visibility.Visible : Visibility.Collapsed,
                    "TileSeparator"   => (showTileSeparator && hasItemsAboveTile) ? Visibility.Visible : Visibility.Collapsed,
                    "PinSeparator"    => showPinSeparator ? Visibility.Visible : Visibility.Collapsed,
                    _                 => Visibility.Visible,
                };
                continue;
            }

            if (rawItem is not MenuItem item) continue;

            var header = item.Header?.ToString() ?? "";

            if (header.StartsWith("Startup"))
            {
                if (!string.IsNullOrEmpty(path) && (isWindowTab || tab.IsWebTab))
                {
                    item.Visibility = Visibility.Visible;
                    bool isRegistered = _settingsManager.IsInStartupApplications(path);
                    item.Header = isRegistered ? "Startup から削除" : "Startup に登録";
                }
                else
                {
                    item.Visibility = Visibility.Collapsed;
                }
            }
            else if (header.StartsWith("QuickLaunch"))
            {
                if (!string.IsNullOrEmpty(path) && (isWindowTab || tab.IsWebTab))
                {
                    item.Visibility = Visibility.Visible;
                    bool isRegistered = _settingsManager.IsInQuickLaunchApps(path);
                    item.Header = isRegistered ? "QuickLaunch から削除" : "QuickLaunch に登録";
                }
                else
                {
                    item.Visibility = Visibility.Collapsed;
                }
            }
            else if (header is "ファイルパスをコピー" or "エクスプローラーで開く" or "タブ名を変更" or "タブ管理を解除")
            {
                item.Visibility = isWindowTab ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (header.StartsWith("自動埋め込み"))
            {
                bool autoEmbedEnabled = _settingsManager.Settings.AutoEmbedNewWindows;
                if (isWindowTab && !string.IsNullOrEmpty(exePath) && autoEmbedEnabled)
                {
                    item.Visibility = Visibility.Visible;
                    bool isExcluded = _settingsManager.IsAutoEmbedExcluded(exePath);
                    item.Header = isExcluded ? "自動埋め込みの除外を解除" : "自動埋め込みから除外";
                }
                else
                {
                    item.Visibility = Visibility.Collapsed;
                }
            }
            else if (header == "タイル表示")
            {
                item.Visibility = canTile ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (header == "タイル表示を解除")
            {
                item.Visibility = canUntile ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (header is "左半分に固定" or "右半分に固定")
            {
                item.Visibility = canPin ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (header == "固定を解除")
            {
                item.Visibility = canUnpin ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void ReleaseEmbed_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem tab) return;
        ReleaseEmbeddedTab(tab);
    }

    private void ToggleStartup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem tab) return;
        var path = tab.IsWebTab ? tab.WebUrl : tab.Window?.ExecutablePath;
        if (string.IsNullOrEmpty(path)) return;

        if (_settingsManager.IsInStartupApplications(path))
        {
            _settingsManager.RemoveStartupApplicationByPath(path);
            _viewModel.StatusMessage = $"Startup から削除: {tab.DisplayTitle}";
        }
        else
        {
            _settingsManager.AddStartupApplication(path, "", tab.DisplayTitle);
            _viewModel.StatusMessage = $"Startup に登録: {tab.DisplayTitle}";
        }
    }

    private void ToggleQuickLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem tab) return;
        var path = tab.IsWebTab ? tab.WebUrl : tab.Window?.ExecutablePath;
        if (string.IsNullOrEmpty(path)) return;

        if (_settingsManager.IsInQuickLaunchApps(path))
        {
            _settingsManager.RemoveQuickLaunchAppByPath(path);
            _viewModel.StatusMessage = $"QuickLaunch から削除: {tab.DisplayTitle}";
        }
        else
        {
            _settingsManager.AddQuickLaunchApp(path, "", tab.DisplayTitle);
            _viewModel.StatusMessage = $"QuickLaunch に登録: {tab.DisplayTitle}";
        }
    }

    private void CopyExePath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is Models.TabItem tab && !string.IsNullOrEmpty(tab.Window?.ExecutablePath))
        {
            Clipboard.SetText(tab.Window.ExecutablePath);
            _viewModel.StatusMessage = "パスをコピーしました";
        }
    }

    private void OpenInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is Models.TabItem tab && !string.IsNullOrEmpty(tab.Window?.ExecutablePath))
        {
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{tab.Window.ExecutablePath}\"");
        }
    }

    private void ToggleAutoEmbedExclusion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem tab) return;
        var exePath = tab.Window?.ExecutablePath;
        if (string.IsNullOrEmpty(exePath)) return;

        if (_settingsManager.IsAutoEmbedExcluded(exePath))
        {
            _settingsManager.RemoveAutoEmbedExclusion(exePath);
            _viewModel.StatusMessage = $"自動埋め込みの除外を解除: {tab.DisplayTitle}";
        }
        else
        {
            _settingsManager.AddAutoEmbedExclusion(exePath);
            _viewModel.StatusMessage = $"自動埋め込みから除外: {tab.DisplayTitle}";
        }
    }

    private void TileSelectedTabs_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem contextTab) return;

        // 右クリックしたタブを必ずタイル候補に含める
        if (!contextTab.IsMultiSelected)
            contextTab.IsMultiSelected = true;

        // 現在の多重選択ウィンドウタブを取得
        var candidates = _tabManager.GetMultiSelectedTabs()
            .Where(t => t.IsContentTab || t.IsWebTab || t.Window != null)
            .ToList();

        // 2 タブ未満なら隣接タブを自動追加して 2 つにする
        if (candidates.Count < 2)
        {
            var allWindowTabs = _tabManager.Tabs
                .Where(t => t.IsContentTab || t.IsWebTab || t.Window != null)
                .ToList();

            int idx = allWindowTabs.IndexOf(contextTab);
            // 後方のタブを優先して追加
            for (int i = idx + 1; i < allWindowTabs.Count && candidates.Count < 2; i++)
            {
                if (!allWindowTabs[i].IsMultiSelected)
                {
                    allWindowTabs[i].IsMultiSelected = true;
                    candidates.Add(allWindowTabs[i]);
                }
            }
            // それでも足りなければ前方のタブを追加
            for (int i = idx - 1; i >= 0 && candidates.Count < 2; i--)
            {
                if (!allWindowTabs[i].IsMultiSelected)
                {
                    allWindowTabs[i].IsMultiSelected = true;
                    candidates.Add(allWindowTabs[i]);
                }
            }
        }

        var tile = _tabManager.TileSelectedTabs();
        if (tile == null)
        {
            _tabManager.ClearMultiSelection();
            _viewModel.StatusMessage = "タイル表示できませんでした";
            return;
        }

        UpdateManagedWindowLayout(activate: true);
        _viewModel.StatusMessage = $"タイル表示: {tile.Tabs.Count} タブ";
    }

    private void ReleaseTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem tab) return;
        if (tab.TileLayout == null) return;

        _tabManager.ReleaseTile(tab.TileLayout);
        UpdateManagedWindowLayout(activate: true);
        _viewModel.StatusMessage = "タイル表示を解除しました";
    }

    private void PinTabLeft_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem tab) return;
        _tabManager.PinTab(tab, Models.PinnedSide.Left);
        UpdateManagedWindowLayout(activate: true);
        _viewModel.StatusMessage = $"左半分に固定: {tab.DisplayTitle}";
    }

    private void PinTabRight_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not Models.TabItem tab) return;
        _tabManager.PinTab(tab, Models.PinnedSide.Right);
        UpdateManagedWindowLayout(activate: true);
        _viewModel.StatusMessage = $"右半分に固定: {tab.DisplayTitle}";
    }

    private void UnpinTab_Click(object sender, RoutedEventArgs e)
    {
        _tabManager.UnpinHalf();
        UpdateManagedWindowLayout(activate: true);
        _viewModel.StatusMessage = "固定を解除しました";
    }

    private void RenameTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is Models.TabItem tab)
        {
            var dialog = new RenameDialog(tab.DisplayTitle)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.ResultName))
            {
                tab.CustomTitle = dialog.ResultName;
                _viewModel.StatusMessage = $"タブ名を変更: {tab.DisplayTitle}";
            }
        }
    }

    private bool ReleaseEmbeddedTab(Models.TabItem tab)
    {
        if (tab.IsContentTab || tab.IsWebTab || !_tabManager.IsExternallyManagedTab(tab))
            return false;

        _tabManager.RemoveTab(tab);
        // タイルメンバーを解除した場合、ActiveTab が変わらなくてもレイアウトを更新する
        UpdateManagedWindowLayout(activate: true);
        _viewModel.StatusMessage = $"タブ管理を解除: {tab.DisplayTitle}";
        return true;
    }
}
