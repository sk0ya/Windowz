using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindowzTabManager.Services;

namespace WindowzTabManager.Views;

public partial class WebTabControl : UserControl, IDisposable
{
    private readonly WebViewEnvironmentService _envService;
    private bool _isInitialized;
    private bool _isDisposed;

    public Guid TabId { get; }

    public event EventHandler<string>? TitleChanged;
    public event EventHandler<string>? UrlChanged;
    public event EventHandler<ImageSource?>? FaviconChanged;

    public WebTabControl(Guid tabId, WebViewEnvironmentService envService)
    {
        InitializeComponent();
        TabId = tabId;
        _envService = envService;
    }

    public async Task InitializeAsync(string url)
    {
        if (_isInitialized || _isDisposed) return;

        var env = await _envService.GetEnvironmentAsync();
        if (_isDisposed) return;

        await WebView.EnsureCoreWebView2Async(env);

        // 初期化を待っている間にタブが閉じられた場合
        if (_isDisposed || WebView.CoreWebView2 == null) return;

        WebView.CoreWebView2.PermissionRequested += (s, e) =>
        {
            if (e.PermissionKind == Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.FileReadWrite)
            {
                e.State = Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow;
            }
            e.SavesInProfile = true;
        };

        WebView.CoreWebView2.DocumentTitleChanged += (s, e) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (_isDisposed || WebView.CoreWebView2 == null) return;
                TitleChanged?.Invoke(this, WebView.CoreWebView2.DocumentTitle);
            });
        };

        WebView.CoreWebView2.SourceChanged += (s, e) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (_isDisposed || WebView.CoreWebView2 == null) return;
                var source = WebView.CoreWebView2.Source;
                UrlTextBox.Text = source;
                UrlChanged?.Invoke(this, source);
            });
        };

        WebView.CoreWebView2.FaviconChanged += async (s, e) =>
        {
            try
            {
                var faviconUri = WebView.CoreWebView2.FaviconUri;
                if (!string.IsNullOrEmpty(faviconUri))
                {
                    using var stream = await WebView.CoreWebView2.GetFaviconAsync(
                        Microsoft.Web.WebView2.Core.CoreWebView2FaviconImageFormat.Png);
                    if (stream != null)
                    {
                        var ms = new MemoryStream();
                        await stream.CopyToAsync(ms);
                        if (ms.Length > 0)
                        {
                            ms.Position = 0;
                            await Dispatcher.InvokeAsync(() =>
                            {
                                var bitmap = new BitmapImage();
                                bitmap.BeginInit();
                                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                                bitmap.StreamSource = ms;
                                bitmap.EndInit();
                                bitmap.Freeze();
                                ms.Dispose();
                                FaviconChanged?.Invoke(this, bitmap);
                            });
                            return;
                        }
                        ms.Dispose();
                    }
                }
            }
            catch
            {
                // Favicon retrieval failed, ignore
            }

            Dispatcher.Invoke(() => FaviconChanged?.Invoke(this, null));
        };

        _isInitialized = true;
        var navigableUrl = WebAddressInput.ToNavigableUrl(url);
        UrlTextBox.Text = navigableUrl;
        WebView.CoreWebView2.Navigate(navigableUrl);

        // 初期化完了後、WebView にフォーカスを移す
        await Dispatcher.InvokeAsync(() => WebView.Focus(),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    public void Navigate(string urlOrSearch)
    {
        if (!_isInitialized || _isDisposed || WebView.CoreWebView2 == null) return;

        try
        {
            WebView.CoreWebView2.Navigate(WebAddressInput.ToNavigableUrl(urlOrSearch));
        }
        catch (ArgumentException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Navigate failed: {ex.Message}");
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitialized && WebView.CoreWebView2?.CanGoBack == true)
            WebView.CoreWebView2.GoBack();
    }

    private void ForwardButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitialized && WebView.CoreWebView2?.CanGoForward == true)
            WebView.CoreWebView2.GoForward();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitialized)
            WebView.CoreWebView2?.Reload();
    }

    private void UrlTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var text = UrlTextBox.Text?.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                Navigate(text);
            }
            e.Handled = true;

            // ナビゲーション後、WebView にフォーカスを戻す
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                () => WebView.Focus());
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        WebView?.Dispose();
    }
}
