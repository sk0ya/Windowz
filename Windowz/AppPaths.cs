using System.IO;

namespace WindowzTabManager;

/// <summary>
/// Windowz が使うデータフォルダと単一インスタンス Mutex 名を一か所で決める。
/// <para>
/// 環境変数 <c>WINDOWZ_DATA_DIR</c> を指定すると、設定・ログ・追跡プロセス一覧を
/// すべてそのフォルダに分離し、単一インスタンス判定も別扱いにする。
/// E2E テストが常用中の Windowz と衝突せずに独立したインスタンスを起動するための仕組み。
/// </para>
/// </summary>
internal static class AppPaths
{
    private const string DataDirOverrideVariable = "WINDOWZ_DATA_DIR";

    private static readonly string? DataDirOverride = ReadOverride();

    /// <summary>設定ファイル・ログの置き場所。</summary>
    public static string DataDirectory { get; } = DataDirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WindowzTabManager");

    /// <summary>旧名 "Wind" 時代から使っているフォルダ (追跡プロセス一覧・WebView2 データ)。</summary>
    public static string LegacyDataDirectory { get; } = DataDirOverride != null
        ? Path.Combine(DataDirOverride, "Wind")
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Wind");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static string InstanceMutexName { get; } = DataDirOverride == null
        ? "WindowzTabManager_SingleInstance"
        : "WindowzTabManager_SingleInstance_" +
          Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
              System.Text.Encoding.UTF8.GetBytes(DataDirOverride.ToUpperInvariant())))[..16];

    /// <summary>データフォルダを差し替えた別インスタンスとして動いているか。</summary>
    public static bool IsIsolatedInstance => DataDirOverride != null;

    private static string? ReadOverride()
    {
        var value = Environment.GetEnvironmentVariable(DataDirOverrideVariable);
        if (string.IsNullOrWhiteSpace(value))
            return null;

        try
        {
            return Path.GetFullPath(value);
        }
        catch
        {
            return null;
        }
    }
}
