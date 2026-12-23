using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SkyPlayer.Core;

namespace SkyPlayer.Desktop;

internal sealed class PlayerStorage
{
    public string DirectoryPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyPlayer");
    public string CachePath => Path.Combine(DirectoryPath, "epg-cache.xml");
    private string SettingsPath => Path.Combine(DirectoryPath, "settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public PlayerStorage() => Directory.CreateDirectory(DirectoryPath);

    public AppSettings Load()
    {
        if (!File.Exists(SettingsPath)) return new AppSettings();
        return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath))
            ?? throw new FormatException("本地设置文件内容为空。");
    }

    public void Save(AppSettings settings) => AtomicWrite(SettingsPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(settings, JsonOptions)));
    public void SaveCache(byte[] bytes) => AtomicWrite(CachePath, bytes);

    private static void AtomicWrite(string path, byte[] bytes)
    {
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }
}

internal static class AppLog
{
    private static readonly object Gate = new();
    public static void Write(string action, string detail = "", Exception? error = null)
    {
        var line = $"{DateTimeOffset.Now:O} [{action}] {detail} {error}\n";
        Trace.WriteLine(line);
        try
        {
            lock (Gate)
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyPlayer");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, "player.log"), line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"日志文件写入失败：{ex}");
        }
    }

    public static string Location(string location) => Uri.TryCreate(location, UriKind.Absolute, out var uri) && !uri.IsFile
        ? uri.GetLeftPart(UriPartial.Path) : location;
}

internal sealed class SourceLoader : IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
    }) { Timeout = TimeSpan.FromSeconds(60) };

    public SourceLoader()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SkyPlayer/0.1");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Uri HttpUrl(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new FormatException("请输入以 http:// 或 https:// 开头的有效网址。");
        return uri;
    }

    public async Task<PlaylistDocument> PlaylistAsync(string location, CancellationToken cancellationToken)
    {
        AppLog.Write("导入直播源", AppLog.Location(location));
        byte[] bytes;
        Uri baseUri;
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            using var response = await _http.GetAsync(uri, cancellationToken);
            response.EnsureSuccessStatusCode();
            bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            baseUri = response.RequestMessage?.RequestUri ?? uri;
        }
        else
        {
            var path = Path.GetFullPath(location);
            bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            baseUri = new Uri(path);
        }
        return await Task.Run(() => PlaylistParser.Parse(Decode(bytes), baseUri), cancellationToken);
    }

    public async Task<(EpgGuide Guide, byte[] Bytes)> EpgAsync(string location, CancellationToken cancellationToken)
    {
        var url = HttpUrl(location);
        AppLog.Write("更新节目单", AppLog.Location(location));
        var bytes = await _http.GetByteArrayAsync(url, cancellationToken);
        var guide = await Task.Run(() => ParseEpg(bytes), cancellationToken);
        AppLog.Write("节目单解析完成", $"频道={guide.ChannelCount}，节目={guide.ProgrammeCount}，跳过无效条目={guide.SkippedCount}");
        return (guide, bytes);
    }

    public static EpgGuide ParseEpg(byte[] bytes)
        => XmlTvReader.ParsePayload(bytes);

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            AppLog.Write("直播源编码", "使用 GB18030 解码中文频道名称");
            return Encoding.GetEncoding("GB18030").GetString(bytes);
        }
    }

    public void Dispose() => _http.Dispose();
}
