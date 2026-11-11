using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows.Media;

namespace WindowzTabManager.Models;

public partial class TabItem : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();

    [ObservableProperty]
    private WindowInfo? _window;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private ImageSource? _icon;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isMultiSelected;

    [ObservableProperty]
    private TabGroup? _group;

    [ObservableProperty]
    private TileLayout? _tileLayout;

    /// <summary>このタブがタイル表示グループに属しているか</summary>
    public bool IsTiled => TileLayout != null;

    partial void OnTileLayoutChanged(TileLayout? value)
    {
        OnPropertyChanged(nameof(IsTiled));
    }

    [ObservableProperty]
    private PinnedHalfLayout? _pinnedHalfLayout;

    /// <summary>このタブが左/右固定表示されているか</summary>
    public bool IsPinnedHalf => PinnedHalfLayout != null;

    partial void OnPinnedHalfLayoutChanged(PinnedHalfLayout? value)
    {
        OnPropertyChanged(nameof(IsPinnedHalf));
    }

    [ObservableProperty]
    private bool _isLaunchedAtStartup;

    /// <summary>
    /// スタートアップで起動したアプリのウィンドウが見つからず、起動前から開いていた
    /// 同じアプリのウィンドウを代わりに取り込んだとき true。
    /// ユーザーが元から開いていたウィンドウなので、終了時に「スタートアップ分」として閉じない。
    /// </summary>
    public bool IsAdoptedExistingWindow { get; set; }

    /// <summary>終了時の「スタートアップ分だけ閉じる」の対象か。</summary>
    public bool ShouldCloseAsStartupApp => IsLaunchedAtStartup && !IsAdoptedExistingWindow;

    [ObservableProperty]
    private string? _customTitle;

    /// <summary>
    /// Key identifying the content type for content tabs (e.g. "Settings").
    /// Null for regular window tabs.
    /// </summary>
    public string? ContentKey { get; init; }

    public bool IsContentTab => ContentKey != null;

    /// <summary>
    /// URL for web tabs. Null for regular window tabs and content tabs.
    /// Updated as the user navigates within the tab.
    /// </summary>
    [ObservableProperty]
    private string? _webUrl;

    public bool IsWebTab => WebUrl != null;

    public string DisplayTitle => CustomTitle ?? Title;

    partial void OnCustomTitleChanged(string? value)
    {
        OnPropertyChanged(nameof(DisplayTitle));
    }

    partial void OnTitleChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayTitle));
    }

    public TabItem()
    {
    }

    public TabItem(WindowInfo window)
    {
        Window = window;
        Title = window.Title;
        Icon = window.Icon;
    }

    partial void OnWindowChanged(WindowInfo? value)
    {
        if (value != null)
        {
            Title = value.Title;
            Icon = value.Icon;
        }
    }
}
