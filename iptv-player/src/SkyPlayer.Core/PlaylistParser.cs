using System.Text.RegularExpressions;

namespace SkyPlayer.Core;

public static partial class PlaylistParser
{
    [GeneratedRegex("([\\w-]+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s,]+))")]
    private static partial Regex AttributePattern();

    // 只把标准 HLS 标签当作“单个视频分片清单”的依据；APTV 等播放器会在频道列表头部
    // 写入自定义的 #EXT-X-APTV-* 标签，不能因此误判成 HLS 视频。
    private static readonly string[] HlsPlaylistTags =
    [
        "#EXT-X-TARGETDURATION", "#EXT-X-MEDIA-SEQUENCE", "#EXT-X-STREAM-INF", "#EXT-X-ENDLIST",
        "#EXT-X-PLAYLIST-TYPE", "#EXT-X-DISCONTINUITY", "#EXT-X-KEY", "#EXT-X-MAP", "#EXT-X-BYTERANGE",
        "#EXT-X-PROGRAM-DATE-TIME", "#EXT-X-VERSION", "#EXT-X-INDEPENDENT-SEGMENTS", "#EXT-X-I-FRAMES-ONLY",
        "#EXT-X-MEDIA", "#EXT-X-SESSION-DATA", "#EXT-X-SESSION-KEY", "#EXT-X-START", "#EXT-X-ALLOW-CACHE",
        "#EXT-X-DATERANGE", "#EXT-X-GAP", "#EXT-X-PART", "#EXT-X-PRELOAD-HINT", "#EXT-X-SERVER-CONTROL",
        "#EXT-X-PART-INF", "#EXT-X-SKIP", "#EXT-X-RENDITION-REPORT", "#EXT-X-DEFINE", "#EXT-X-CONTENT-STEERING",
        "#EXT-X-IMAGE-STREAM-INF", "#EXT-X-I-FRAME-STREAM-INF"
    ];

    public static PlaylistDocument Parse(string text, Uri? baseUri = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("直播源文件为空。");
        var lines = text.TrimStart('\uFEFF').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Any(IsHlsPlaylistTag))
            throw new FormatException("这是单个视频的 M3U8 播放地址，请导入包含频道名称的 M3U 或 TXT 频道列表。");

        var channels = new List<Channel>();
        var group = "未分组";
        var epg = "";
        Dictionary<string, string>? attributes = null;
        var name = "";
        var entryGroup = "";
        var agent = "";
        var referrer = "";

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            {
                var header = ReadAttributes(line);
                epg = header.GetValueOrDefault("x-tvg-url", header.GetValueOrDefault("url-tvg",
                    header.GetValueOrDefault("tvg-url", "")));
                // 多地址头只取第一个；用户仍可在节目单订阅窗口修改。
                epg = Resolve(epg.Split(',')[0].Trim(), baseUri, httpOnly: true) ?? "";
                continue;
            }
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = FindUnquotedComma(line);
                name = comma >= 0 ? line[(comma + 1)..].Trim() : "";
                attributes = ReadAttributes(comma >= 0 ? line[..comma] : line);
                entryGroup = attributes.GetValueOrDefault("group-title", group);
                agent = referrer = "";
                continue;
            }
            if (line.StartsWith("#EXTGRP:", StringComparison.OrdinalIgnoreCase))
            {
                entryGroup = line[8..].Trim();
                continue;
            }
            if (line.StartsWith("#EXTVLCOPT:", StringComparison.OrdinalIgnoreCase))
            {
                var option = line[11..];
                if (option.StartsWith("http-user-agent=", StringComparison.OrdinalIgnoreCase)) agent = option[16..];
                if (option.StartsWith("http-referrer=", StringComparison.OrdinalIgnoreCase)) referrer = option[14..];
                continue;
            }
            if (line.StartsWith('#')) continue;

            string? address;
            if (attributes is not null)
            {
                address = Resolve(line, baseUri);
                if (address is not null)
                    channels.Add(new Channel(string.IsNullOrWhiteSpace(name) ? attributes.GetValueOrDefault("tvg-name", "未命名频道") : name,
                        address, string.IsNullOrWhiteSpace(entryGroup) ? "未分组" : entryGroup,
                        attributes.GetValueOrDefault("tvg-id", ""), attributes.GetValueOrDefault("tvg-name", ""),
                        attributes.GetValueOrDefault("tvg-logo", ""), agent, referrer));
                attributes = null;
                name = entryGroup = agent = referrer = "";
                continue;
            }

            var split = line.IndexOf(',');
            if (split > 0 && line[(split + 1)..].Trim().Equals("#genre#", StringComparison.OrdinalIgnoreCase))
            {
                group = line[..split].Trim();
                continue;
            }
            // TXT 只按第一个逗号切分，避免破坏地址参数中的逗号。
            if (split > 0 && !line[..split].Contains("://", StringComparison.Ordinal))
            {
                address = Resolve(line[(split + 1)..].Trim(), baseUri);
                if (address is not null) channels.Add(new Channel(line[..split].Trim(), address, group));
            }
            else if ((address = Resolve(line, baseUri, requireAbsolute: true)) is not null)
                channels.Add(new Channel($"频道 {channels.Count + 1}", address, group));
        }
        if (channels.Count == 0) throw new FormatException("没有识别到可播放频道，请检查 M3U 或 TXT 文件内容。");
        return new PlaylistDocument(channels, epg);
    }

    private static bool IsHlsPlaylistTag(string raw)
    {
        var line = raw.TrimStart();
        foreach (var tag in HlsPlaylistTags)
        {
            if (!line.StartsWith(tag, StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Length == tag.Length || line[tag.Length] is ':' or ' ' or '\t') return true;
        }
        return false;
    }

    private static Dictionary<string, string> ReadAttributes(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributePattern().Matches(text))
            values[match.Groups[1].Value] = match.Groups[2].Success ? match.Groups[2].Value :
                match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
        return values;
    }

    private static int FindUnquotedComma(string text)
    {
        char quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == quote) quote = '\0';
            else if (quote == '\0' && (c == '\'' || c == '"')) quote = c;
            else if (c == ',' && quote == '\0') return i;
        }
        return -1;
    }

    private static string? Resolve(string value, Uri? baseUri, bool httpOnly = false, bool requireAbsolute = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            if (requireAbsolute || baseUri is null || !Uri.TryCreate(baseUri, value, out uri)) return null;
        }
        var allowed = httpOnly ? uri.Scheme is "http" or "https" :
            uri.Scheme is "http" or "https" or "udp" or "rtp" or "rtsp" or "rtmp" or "file";
        return allowed ? uri.AbsoluteUri : null;
    }
}
