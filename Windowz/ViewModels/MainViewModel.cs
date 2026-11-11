using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.ObjectModel;
using WindowzTabManager.Models;
using WindowzTabManager.Services;

namespace WindowzTabManager.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly WindowManager _windowManager;
    private readonly TabManager _tabManager;
    private readonly HotkeyManager _hotkeyManager;
    private readonly WindowPickerViewModel _windowPickerViewModel;
    private readonly SettingsManager _settingsManager;
    private readonly ProcessTracker _processTracker;

    public ObservableCollection<TabItem> Tabs => _tabManager.Tabs;
    public ObservableCollection<TabGroup> Groups => _tabManager.Groups;
    public ObservableCollection<WindowInfo> AvailableWindows => _windowManager.AvailableWindows;

    [ObservableProperty]
    private TabItem? _selectedTab;

    [ObservableProperty]
    private bool _isWindowPickerOpen;

    [ObservableProperty]
    private bool _isCommandPaletteOpen;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    /// <summary>
    /// True when the active tab is a content tab (e.g. Settings).
    /// </summary>
    [ObservableProperty]
    private bool _isContentTabActive;

    /// <summary>
    /// The content key of the active content tab, or null.
    /// </summary>
    [ObservableProperty]
    private string? _activeContentKey;

    /// <summary>
    /// True when the active tab is a web tab.
    /// </summary>
    [ObservableProperty]
    private bool _isWebTabActive;

    /// <summary>
    /// The Id of the active web tab, or null.
    /// </summary>
    [ObservableProperty]
    private Guid? _activeWebTabId;

    public MainViewModel(
        WindowManager windowManager,
        TabManager tabManager,
        HotkeyManager hotkeyManager,
        WindowPickerViewModel windowPickerViewModel,
        SettingsManager settingsManager,
        ProcessTracker processTracker)
    {
        _processTracker = processTracker;
        _windowManager = windowManager;
        _tabManager = tabManager;
        _hotkeyManager = hotkeyManager;
        _windowPickerViewModel = windowPickerViewModel;
        _settingsManager = settingsManager;

        _tabManager.ActiveTabChanged += OnActiveTabChanged;
        _hotkeyManager.HotkeyPressed += OnHotkeyPressed;
        _settingsManager.StartupAppHideFromTaskbarChanged += OnStartupAppHideFromTaskbarChanged;
    }

    private void OnActiveTabChanged(object? sender, TabItem? tab)
    {
        SelectedTab = tab;

        if (tab != null && tab.IsContentTab)
        {
            // Content tab (e.g. Settings)
            IsContentTabActive = true;
            ActiveContentKey = tab.ContentKey;
            IsWebTabActive = false;
            ActiveWebTabId = null;
        }
        else if (tab != null && tab.IsWebTab)
        {
            // Web tab
            IsContentTabActive = false;
            ActiveContentKey = null;
            IsWebTabActive = true;
            ActiveWebTabId = tab.Id;
        }
        else
        {
            // Standard managed window tab
            IsContentTabActive = false;
            ActiveContentKey = null;
            IsWebTabActive = false;
            ActiveWebTabId = null;
        }
    }

    private void OnStartupAppHideFromTaskbarChanged(string path, bool hide)
    {
        var tab = _tabManager.Tabs.FirstOrDefault(t =>
            !t.IsContentTab && !t.IsWebTab && t.IsLaunchedAtStartup &&
            string.Equals(t.Window?.ExecutablePath, path, StringComparison.OrdinalIgnoreCase));

        if (tab?.Window?.Handle is IntPtr h && h != IntPtr.Zero)
            _windowManager.ApplyTaskbarVisibility(h, hide);
    }

    private void OnHotkeyPressed(object? sender, HotkeyBinding binding)
    {
        switch (binding.Action)
        {
            case HotkeyAction.NextTab:
                _tabManager.SelectNextTab();
                break;
            case HotkeyAction.PreviousTab:
                _tabManager.SelectPreviousTab();
                break;
            case HotkeyAction.CloseTab:
                if (SelectedTab != null)
                    CloseTab(SelectedTab);
                break;
            case HotkeyAction.NewTab:
                OpenWindowPicker();
                break;
            case HotkeyAction.SwitchToTab1:
            case HotkeyAction.SwitchToTab2:
            case HotkeyAction.SwitchToTab3:
            case HotkeyAction.SwitchToTab4:
            case HotkeyAction.SwitchToTab5:
            case HotkeyAction.SwitchToTab6:
            case HotkeyAction.SwitchToTab7:
            case HotkeyAction.SwitchToTab8:
            case HotkeyAction.SwitchToTab9:
                int index = binding.Action - HotkeyAction.SwitchToTab1;
                _tabManager.SelectTab(index);
                break;
            case HotkeyAction.CommandPalette:
                if (IsCommandPaletteOpen)
                    CloseCommandPalette();
                else
                    OpenCommandPalette();
                break;
        }
    }

    public bool IsExternallyManagedTab(TabItem tab)
    {
        return _tabManager.IsExternallyManagedTab(tab);
    }

    public bool TryGetExternallyManagedWindowHandle(TabItem tab, out IntPtr handle)
    {
        return _tabManager.TryGetExternallyManagedWindowHandle(tab, out handle);
    }

    public void AddTabToGroup(TabItem tab, TabGroup group)
    {
        _tabManager.AddTabToGroup(tab, group);
    }

    public void RemoveTabFromGroup(TabItem tab)
    {
        _tabManager.RemoveTabFromGroup(tab);
    }

    public void Cleanup(bool releaseOnly = false)
    {
        // Stop the window picker timer first to prevent UI updates during cleanup
        _windowPickerViewModel.Stop();
        _tabManager.StopCleanupTimer();

        _tabManager.ActiveTabChanged -= OnActiveTabChanged;
        _hotkeyManager.HotkeyPressed -= OnHotkeyPressed;

        switch (releaseOnly ? "None" : _settingsManager.Settings.CloseWindowsOnExit)
        {
            case "All":
                _tabManager.CloseAllTabs();
                break;
            case "StartupOnly":
                _tabManager.CloseStartupTabs();
                break;
            default:
                _tabManager.ReleaseAllTabs();
                break;
        }

        _hotkeyManager.Dispose();
    }
}
