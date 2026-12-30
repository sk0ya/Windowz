using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WindowzTabManager.Services;
using WindowzTabManager.ViewModels;
using WindowzTabManager.Views;
using WindowzTabManager.Views.Settings;

namespace WindowzTabManager;

public partial class MainWindow
{
    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveContentKey))
        {
            // Content tab switched (e.g. Settings → Startup Settings)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                // タイル表示中またはピン留め中は通常の表示切り替えをスキップ
                if (_viewModel.SelectedTab?.TileLayout != null || IsPinnedHalfSplitLayoutActive())
                {
                    UpdateManagedWindowLayout(activate: false);
                    return;
                }

                if (_viewModel.IsContentTabActive)
                {
                    ShowContentTab(_viewModel.ActiveContentKey);
                    UpdateManagedWindowLayout(activate: false);
                }
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.IsContentTabActive))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                // タイル表示中またはピン留め中は通常の表示切り替えをスキップ
                if (_viewModel.SelectedTab?.TileLayout != null || IsPinnedHalfSplitLayoutActive())
                {
                    UpdateManagedWindowLayout(activate: false);
                    return;
                }

                if (_viewModel.IsContentTabActive)
                {
                    // タイル解除後のレイアウトリセット
                    ContentTabContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
                    ContentTabContainer.VerticalAlignment = VerticalAlignment.Stretch;
                    ContentTabContainer.Width = double.NaN;
                    ContentTabContainer.Height = double.NaN;
                    ContentTabContainer.Margin = new System.Windows.Thickness(0);

                    // Hide managed-window area and web tabs, then show content tab
                    WindowHostContainer.Visibility = Visibility.Collapsed;
                    HideAllWebTabs();
                    WebTabContainer.Visibility = Visibility.Collapsed;
                    _currentWebTabId = null;
                    ShowContentTab(_viewModel.ActiveContentKey);
                    UpdateManagedWindowLayout(activate: false);
                }
                else
                {
                    ContentTabContainer.Visibility = Visibility.Collapsed;
                    ContentTabContent.Content = null;

                    if (!_viewModel.IsWebTabActive)
                    {
                        WindowHostContainer.Visibility = _viewModel.SelectedTab != null
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                    }

                    UpdateManagedWindowLayout(activate: false);
                }
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.IsWebTabActive))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                // タイル表示中またはピン留め中は通常の表示切り替えをスキップ
                if (_viewModel.SelectedTab?.TileLayout != null || IsPinnedHalfSplitLayoutActive())
                {
                    UpdateManagedWindowLayout(activate: false);
                    return;
                }

                if (_viewModel.IsWebTabActive)
                {
                    // Hide other containers
                    WindowHostContainer.Visibility = Visibility.Collapsed;
                    ContentTabContainer.Visibility = Visibility.Collapsed;
                    ContentTabContent.Content = null;

                    ShowWebTab(_viewModel.ActiveWebTabId);
                    UpdateManagedWindowLayout(activate: false);
                }
                else
                {
                    HideAllWebTabs();
                    WebTabContainer.Visibility = Visibility.Collapsed;
                    _currentWebTabId = null;

                    if (!_viewModel.IsContentTabActive)
                    {
                        WindowHostContainer.Visibility = _viewModel.SelectedTab != null
                            ? Visibility.Visible : Visibility.Collapsed;
                    }

                    UpdateManagedWindowLayout(activate: false);
                }
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.ActiveWebTabId))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                // タイル表示中またはピン留め中は通常の表示切り替えをスキップ
                if (_viewModel.SelectedTab?.TileLayout != null || IsPinnedHalfSplitLayoutActive())
                    return;

                if (_viewModel.IsWebTabActive)
                {
                    ShowWebTab(_viewModel.ActiveWebTabId);
                    UpdateManagedWindowLayout(activate: false);
                }
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.IsCommandPaletteOpen))
        {
            if (_viewModel.IsCommandPaletteOpen)
            {
                ShowCommandPaletteWindow();
            }
            else
            {
                HideCommandPaletteWindow();

                if (_skipManagedWindowRestoreAfterPaletteClose)
                {
                    _skipManagedWindowRestoreAfterPaletteClose = false;
                }
                else
                {
                    RestoreEmbeddedWindow();
                }
            }
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedTab))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!_viewModel.IsContentTabActive && !_viewModel.IsWebTabActive)
                {
                    WindowHostContainer.Visibility = _viewModel.SelectedTab != null
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                UpdateManagedWindowLayout(activate: true);
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.IsWindowPickerOpen))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_viewModel.IsWindowPickerOpen)
                {
                    HideAllWebTabs();
                    WebTabContainer.Visibility = Visibility.Collapsed;
                    UpdateManagedWindowLayout(activate: false);
                }
            });
        }
    }

    private bool IsPinnedHalfSplitLayoutActive()
    {
        var pinnedHalf = _tabManager.PinnedHalf;
        return pinnedHalf != null && _viewModel.SelectedTab != pinnedHalf.PinnedTab;
    }

    /// <summary>
    /// タイル解除直後にビュー状態（コンテナの可視性・サイズ）を通常モードへ戻す。
    /// タイル中に設定した Width/Height/Margin をリセットし、アクティブタブ種別に
    /// 応じた適切なコンテナを表示する。
    /// </summary>
    private void ResetTileViewState()
    {
        HideTileSplitterOverlay();

        // 全 Web タブコントロールのタイル時サイズをリセットして非表示にする
        foreach (var ctrl in _webTabControls.Values)
        {
            ctrl.HorizontalAlignment = HorizontalAlignment.Stretch;
            ctrl.VerticalAlignment = VerticalAlignment.Stretch;
            ctrl.Width = double.NaN;
            ctrl.Height = double.NaN;
            ctrl.Margin = new System.Windows.Thickness(0);
            ctrl.Visibility = Visibility.Collapsed;
        }
        WebTabContainer.Visibility = Visibility.Collapsed;
        _currentWebTabId = null;

        // ContentTabContainer のタイル時サイズをリセットして非表示にする
        ContentTabContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
        ContentTabContainer.VerticalAlignment = VerticalAlignment.Stretch;
        ContentTabContainer.Width = double.NaN;
        ContentTabContainer.Height = double.NaN;
        ContentTabContainer.Margin = new System.Windows.Thickness(0);
        ContentTabContainer.Visibility = Visibility.Collapsed;
        ContentTabContent.Content = null;

        // アクティブタブ種別に応じて適切なコンテナを復元する
        if (_viewModel.IsContentTabActive)
        {
            ShowContentTab(_viewModel.ActiveContentKey);
            WindowHostContainer.Visibility = Visibility.Collapsed;
        }
        else if (_viewModel.IsWebTabActive && _viewModel.ActiveWebTabId.HasValue)
        {
            ShowWebTab(_viewModel.ActiveWebTabId);
            WindowHostContainer.Visibility = Visibility.Collapsed;
        }
        else
        {
            WindowHostContainer.Visibility = _viewModel.SelectedTab != null
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        // SWP_NOREDRAW で抑制された Windowz 自身の描画を2段階の遅延で強制更新する
        var windHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (windHwnd != IntPtr.Zero)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                NativeMethods.RedrawWindow(windHwnd, IntPtr.Zero, IntPtr.Zero,
                    NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE |
                    NativeMethods.RDW_FRAME | NativeMethods.RDW_ALLCHILDREN |
                    NativeMethods.RDW_UPDATENOW);
            });
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                NativeMethods.RedrawWindow(windHwnd, IntPtr.Zero, IntPtr.Zero,
                    NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE |
                    NativeMethods.RDW_FRAME | NativeMethods.RDW_ALLCHILDREN |
                    NativeMethods.RDW_UPDATENOW);
            });
        }
    }

    #region Content Tabs

    // ContentTabContent に最後に表示したコンテンツのキー
    private string? _shownContentKey;

    private void ShowContentTab(string? contentKey)
    {
        UserControl? page = contentKey switch
        {
            "SettingsHub" => GetSettingsTabsPage(),
            "GeneralSettings" => GetSettingsTabsPage(),
            "HotkeySettings" => GetSettingsTabsPage(),
            "StartupSettings" => GetSettingsTabsPage(),

            "ProcessInfo" => GetSettingsTabsPage(),
            "QuickLaunch" => GetQuickLaunchPage(),
            _ => null
        };

        if (page != null)
        {
            // タイル・ピン留めではレイアウト更新 (Windowz のアクティブ化など) のたびに呼ばれる。
            // 表示中のページで設定タブを選び直すと、ユーザーがクリックした項目が初期タブへ戻り、
            // 一覧も再読込されて選択が消えるため、新しく表示するときだけ初期化する。
            bool alreadyShown = ReferenceEquals(ContentTabContent.Content, page) &&
                                _shownContentKey == contentKey;
            _shownContentKey = contentKey;

            if (!alreadyShown && page is SettingsTabsPage settingsTabsPage)
            {
                var targetKey = contentKey == "SettingsHub"
                    ? _pendingSettingsContentKey
                    : contentKey;
                settingsTabsPage.SelectTab(targetKey);
            }

            ContentTabContent.Content = page;
            ContentTabContainer.Visibility = Visibility.Visible;
        }
    }

    private SettingsTabsPage GetSettingsTabsPage()
    {
        _settingsTabsPage ??= App.GetService<SettingsTabsPage>();
        return _settingsTabsPage;
    }

    private Views.Settings.QuickLaunchSettingsPage GetQuickLaunchPage()
    {
        _quickLaunchPage ??= App.GetService<Views.Settings.QuickLaunchSettingsPage>();
        return _quickLaunchPage;
    }

    #endregion

    #region Web Tabs

    private void ShowWebTab(Guid? tabId)
    {
        if (tabId == null) return;

        var tab = _tabManager.Tabs.FirstOrDefault(t => t.Id == tabId.Value);
        if (tab == null || !tab.IsWebTab) return;

        // Hide currently visible web tab (if different)
        if (_currentWebTabId.HasValue && _currentWebTabId != tabId)
        {
            if (_webTabControls.TryGetValue(_currentWebTabId.Value, out var current))
                current.Visibility = Visibility.Collapsed;
        }

        // Get or create the WebTabControl for this tab.
        // 初期化（WebView2 の起動）は待たずに表示を確定させる。待ってから表示すると、
        // 待っている間に別のタブへ切り替えたとき古い要求が後から表示を上書きする。
        if (!_webTabControls.TryGetValue(tabId.Value, out var control))
            control = CreateWebTabControl(tab);

        // タイルモードで設定された位置・サイズをリセットして全体表示に戻す
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        control.VerticalAlignment = VerticalAlignment.Stretch;
        control.Width = double.NaN;
        control.Height = double.NaN;
        control.Margin = new System.Windows.Thickness(0);
        control.Visibility = Visibility.Visible;
        WebTabContainer.Visibility = Visibility.Visible;
        _currentWebTabId = tabId.Value;
    }

    private WebTabControl CreateWebTabControl(Models.TabItem tab)
    {
        var envService = App.GetService<WebViewEnvironmentService>();
        var control = new WebTabControl(tab.Id, envService)
        {
            Visibility = Visibility.Collapsed
        };

        control.TitleChanged += (_, title) => tab.Title = title;
        control.UrlChanged += (_, url) => tab.WebUrl = url;
        control.FaviconChanged += (_, icon) =>
        {
            if (icon != null)
                tab.Icon = icon;
        };

        _webTabControls[tab.Id] = control;
        _tabManager.RegisterWebTabControl(tab.Id, control);
        WebTabContainer.Children.Add(control);

        _ = InitializeWebTabControlAsync(control, tab);
        return control;
    }

    private async Task InitializeWebTabControlAsync(WebTabControl control, Models.TabItem tab)
    {
        try
        {
            await control.InitializeAsync(tab.WebUrl ?? "https://www.google.com");
        }
        catch (Exception ex)
        {
            // WebView2 ランタイム未導入・初期化中にタブを閉じた等
            System.Diagnostics.Debug.WriteLine($"WebView2 initialization failed: {ex.Message}");
            return;
        }

        if (!_webTabControls.TryGetValue(tab.Id, out var current) || current != control)
            return;

        // タイル・ピン留めでは初期化後に配置を確定させる
        if (tab.TileLayout != null || _tabManager.PinnedHalf != null)
            UpdateManagedWindowLayout(activate: false);
    }

    /// <summary>タブが閉じられたら、そのタブの WebView をビジュアルツリーごと片付ける。</summary>
    private void OnTabRemoved(object? sender, Models.TabItem tab)
    {
        if (_webTabControls.Remove(tab.Id, out var control))
        {
            WebTabContainer.Children.Remove(control);
            control.Dispose();
        }

        if (_currentWebTabId == tab.Id)
            _currentWebTabId = null;
    }

    private void HideAllWebTabs()
    {
        foreach (var control in _webTabControls.Values)
        {
            control.Visibility = Visibility.Collapsed;
        }
    }

    #endregion
}
