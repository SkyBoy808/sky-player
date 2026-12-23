namespace SkyPlayer.Core;

public sealed record Channel(string Name, string Url, string Group = "未分组",
    string TvgId = "", string TvgName = "", string Logo = "",
    string UserAgent = "", string Referrer = "");

public sealed record PlaylistDocument(IReadOnlyList<Channel> Channels, string EpgUrl = "");

public sealed record Programme(string ChannelId, string Title, DateTimeOffset Start,
    DateTimeOffset End, string Description = "")
{
    public string TimeLabel => $"{Start.ToLocalTime():HH:mm} — {End.ToLocalTime():HH:mm}";
}

public sealed record NowNext(Programme? Current, Programme? Next, bool Matched)
{
    public double Progress(DateTimeOffset now) => Current is null ? 0 :
        Math.Clamp((now - Current.Start).TotalSeconds /
            (Current.End - Current.Start).TotalSeconds * 100, 0, 100);
}

public sealed class AppSettings
{
    public string PlaylistLocation { get; set; } = "";
    public string PlaylistTitle { get; set; } = "尚未导入直播源";
    public List<string> SourceHistory { get; set; } = [];
    public string EpgUrl { get; set; } = "";
    public string EpgCacheUrl { get; set; } = "";
    public DateTimeOffset? EpgUpdatedAt { get; set; }
    public List<Channel> Channels { get; set; } = [];
    public string LastChannelUrl { get; set; } = "";
    public int Volume { get; set; } = 70;
}
