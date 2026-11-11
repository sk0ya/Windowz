using System.Text.RegularExpressions;

namespace WindowzTabManager.Services;

/// <summary>
/// アドレス欄の入力を WebView2 に渡せる URL へ正規化する。
/// CoreWebView2.Navigate はスキームの無い文字列に ArgumentException を投げるため、
/// 必ずここを通してから渡す。
/// </summary>
public static partial class WebAddressInput
{
    private const string SearchUrlFormat = "https://www.google.com/search?q={0}";

    // localhost・IPv4・角括弧付き IPv6 （ポートとパス付きも可）
    [GeneratedRegex(@"^(localhost|\d{1,3}(\.\d{1,3}){3}|\[[0-9A-Fa-f:.]+\])(:\d{1,5})?([/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalHostPattern();

    public static string ToNavigableUrl(string? input)
    {
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return "about:blank";

        if (Uri.TryCreate(text, UriKind.Absolute, out var absolute) && IsNavigableScheme(absolute.Scheme))
            return absolute.AbsoluteUri;

        if (!text.Any(char.IsWhiteSpace))
        {
            if (LocalHostPattern().IsMatch(text) &&
                Uri.TryCreate("http://" + text, UriKind.Absolute, out var local))
            {
                return local.AbsoluteUri;
            }

            // "example.com/path" のようにホスト部にドットを含むものはサイトとみなす。
            // "http.cat" のような http で始まるホスト名もここに来る。
            string host = text.Split('/', '?', '#')[0];
            if (host.Contains('.') && !host.StartsWith('.') && !host.EndsWith('.') &&
                Uri.TryCreate("https://" + text, UriKind.Absolute, out var site) &&
                site.Host.Contains('.'))
            {
                return site.AbsoluteUri;
            }
        }

        return string.Format(SearchUrlFormat, Uri.EscapeDataString(text));
    }

    private static bool IsNavigableScheme(string scheme) =>
        scheme is "http" or "https" or "file" or "about" or "edge";
}
