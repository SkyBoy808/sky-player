using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SkyPlayer.Core;

public sealed partial class EpgGuide
{
    private readonly Dictionary<string, List<Programme>> _programmes;
    private readonly Dictionary<string, HashSet<string>> _names;
    private readonly HashSet<string> _ids;
    public int ChannelCount => _ids.Count;
    public int ProgrammeCount { get; }
    public int SkippedCount { get; }

    internal EpgGuide(Dictionary<string, List<Programme>> programmes,
        Dictionary<string, HashSet<string>> names, HashSet<string> ids, int skipped)
    {
        _programmes = programmes;
        _names = names;
        _ids = ids;
        ProgrammeCount = programmes.Values.Sum(p => p.Count);
        SkippedCount = skipped;
        foreach (var list in programmes.Values) list.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    public NowNext GetNowNext(Channel channel, DateTimeOffset now)
    {
        var id = ResolveId(channel);
        if (id is null) return new NowNext(null, null, false);
        if (!_programmes.TryGetValue(id, out var items)) return new NowNext(null, null, true);
        var current = items.LastOrDefault(p => p.Start <= now && now < p.End);
        var next = items.FirstOrDefault(p => p.Start >= (current?.End ?? now) && p.Start > now);
        return new NowNext(current, next, true);
    }

    /// <summary>返回当前节目结束后的若干个后续节目，用于展示「接下来的节目列表」。</summary>
    public IReadOnlyList<Programme> GetUpcoming(Channel channel, DateTimeOffset now, int count)
    {
        if (count <= 0) return [];
        var id = ResolveId(channel);
        if (id is null || !_programmes.TryGetValue(id, out var items)) return [];
        var current = items.LastOrDefault(p => p.Start <= now && now < p.End);
        var from = current?.End ?? now;
        var result = new List<Programme>(count);
        foreach (var programme in items)
        {
            if (programme.Start < from || programme.Start <= now) continue;
            result.Add(programme);
            if (result.Count >= count) break;
        }
        return result;
    }

    private string? ResolveId(Channel channel)
    {
        if (!string.IsNullOrWhiteSpace(channel.TvgId) && _ids.TryGetValue(channel.TvgId, out var found)) return found;
        foreach (var name in new[] { channel.TvgName, channel.Name })
        {
            if (_names.TryGetValue(NormalizeName(name), out var matches) && matches.Count == 1)
                return matches.First();
        }
        return null;
    }

    [GeneratedRegex(@"[\s\p{P}\p{S}]")]
    private static partial Regex Separators();
    [GeneratedRegex(@"^cctv0?(\d{1,2})(?:综合|财经|综艺|中文国际|体育赛事|体育|电影|国防军事|电视剧|纪录|科教|戏曲|社会与法|新闻|少儿|音乐|奥林匹克|农业农村)?(?:超高清|高清|标清|uhd|fhd|hd|sd|4k)?$")]
    private static partial Regex CctvName();

    internal static string NormalizeName(string text)
    {
        var name = Separators().Replace(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), "");
        var match = CctvName().Match(name);
        var normalized = match.Success ? "cctv" + int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : name;
        // CCTV5+ 与 CCTV5 是不同频道；保留加号的语义。
        return text.Contains('+') || text.Contains('＋') ? normalized + "plus" : normalized;
    }
}

public static class XmlTvReader
{
    public static EpgGuide ParsePayload(byte[] bytes)
    {
        using var memory = new MemoryStream(bytes, writable: false);
        if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
        {
            using var gzip = new GZipStream(memory, CompressionMode.Decompress);
            return Parse(gzip);
        }
        return Parse(memory);
    }

    public static EpgGuide Parse(Stream stream)
    {
        var programmes = new Dictionary<string, List<Programme>>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            CloseInput = false
        });
        reader.MoveToContent();
        if (reader.LocalName != "tv") throw new FormatException("节目单不是 XMLTV 格式，根节点应为 tv。");
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1) continue;
            if (reader.LocalName is not ("channel" or "programme")) continue;
            XElement node;
            using (var subtree = reader.ReadSubtree()) node = XElement.Load(subtree);
            if (node.Name.LocalName == "channel")
            {
                var id = (string?)node.Attribute("id") ?? "";
                if (string.IsNullOrWhiteSpace(id)) continue;
                ids.Add(id);
                foreach (var label in node.Elements().Where(e => e.Name.LocalName == "display-name").Select(e => e.Value).Append(id))
                {
                    var key = EpgGuide.NormalizeName(label);
                    if (key.Length == 0) continue;
                    if (!names.TryGetValue(key, out var set)) names[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(id);
                }
            }
            else
            {
                var id = (string?)node.Attribute("channel") ?? "";
                var title = node.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(id) || title.Length == 0 ||
                    !TryParseTime((string?)node.Attribute("start"), out var start) ||
                    !TryParseTime((string?)node.Attribute("stop"), out var end) || end <= start)
                {
                    skipped++;
                    continue;
                }
                ids.Add(id);
                if (!programmes.TryGetValue(id, out var list)) programmes[id] = list = [];
                list.Add(new Programme(id, title, start, end,
                    node.Elements().FirstOrDefault(e => e.Name.LocalName == "desc")?.Value.Trim() ?? ""));
            }
        }
        if (programmes.Count == 0) throw new FormatException("节目单中没有有效节目，请检查订阅内容及播出时间。");
        return new EpgGuide(programmes, names, ids, skipped);
    }

    public static bool TryParseTime(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var date = parts[0];
        if (date.Length is not (8 or 10 or 12 or 14)) return false;
        if (!DateTime.TryParseExact(date.PadRight(14, '0'), "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed)) return false;
        var zone = parts.Length > 1 ? parts[1] : "+0000";
        if (zone == "Z") zone = "+0000";
        zone = zone.Replace(":", "");
        if (zone.Length != 5 || zone[0] is not ('+' or '-') ||
            !int.TryParse(zone.AsSpan(1, 2), out var hours) || !int.TryParse(zone.AsSpan(3, 2), out var minutes) ||
            hours > 14 || minutes > 59 || (hours == 14 && minutes != 0)) return false;
        value = new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified),
            TimeSpan.FromMinutes((hours * 60 + minutes) * (zone[0] == '-' ? -1 : 1)));
        return true;
    }
}
