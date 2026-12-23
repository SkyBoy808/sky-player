using System.IO.Compression;
using System.Text;
using SkyPlayer.Core;

var failures = 0;
var checks = 0;
void Check(string name, Action action)
{
    checks++;
    try { action(); Console.WriteLine("通过：" + name); }
    catch (Exception ex) { failures++; Console.Error.WriteLine($"失败：{name}：{ex.Message}"); }
}
void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"预期 {expected}，实际 {actual}");
}
void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("未抛出预期异常：" + typeof(T).Name);
}

Check("M3U 保留频道标识、带逗号的属性和相对网址", () =>
{
    var list = PlaylistParser.Parse("""
        #EXTM3U x-tvg-url="../guide.xml.gz"
        #EXTINF:-1 tvg-id="cctv.1" tvg-name="CCTV1" group-title="央视频道,高清",CCTV-1 综合
        ../live/cctv1.m3u8?keys=a,b
        """, new Uri("https://example.com/lists/main.m3u"));
    Equal("https://example.com/guide.xml.gz", list.EpgUrl);
    Equal("cctv.1", list.Channels[0].TvgId);
    Equal("央视频道,高清", list.Channels[0].Group);
    Equal("https://example.com/live/cctv1.m3u8?keys=a,b", list.Channels[0].Url);
});

Check("TXT 支持中文分组、BOM、网址中的逗号", () =>
{
    var list = PlaylistParser.Parse("\uFEFF央视频道,#genre#\r\nCCTV1,https://example.com/live?keys=a,b\r\n地方频道,#genre#\r\n北京卫视,http://example.com/bj");
    Equal(2, list.Channels.Count);
    Equal("央视频道", list.Channels[0].Group);
    Equal("https://example.com/live?keys=a,b", list.Channels[0].Url);
    Equal("地方频道", list.Channels[1].Group);
});

Check("保留 VLC 请求头参数", () =>
{
    var list = PlaylistParser.Parse("#EXTM3U\n#EXTINF:-1,CCTV1\n#EXTVLCOPT:http-user-agent=Example/1\n#EXTVLCOPT:http-referrer=https://example.com/\nhttps://example.com/live");
    Equal("Example/1", list.Channels[0].UserAgent);
    Equal("https://example.com/", list.Channels[0].Referrer);
});

Check("拒绝把视频分片清单识别成频道列表", () =>
{
    Throws<FormatException>(() => PlaylistParser.Parse("#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\n001.ts", new Uri("https://example.com/live.m3u8")));
    Throws<FormatException>(() => PlaylistParser.Parse("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000\nhttps://example.com/low.m3u8"));
});
Check("允许频道列表带有 APTV 自定义头部标签", () =>
{
    var list = PlaylistParser.Parse("""
        #EXTM3U url-tvg="https://example.com/epg.xml.gz,https://example.com/epg2.xml.gz"
        #EXT-X-APTV-PREVIEW: FALSE
        #EXT-X-APTV-LATENCY: FALSE
        #EXT-X-APTV-LOGO: FALSE
        #EXTINF:-1 tvg-id="CCTV1" tvg-name="CCTV-1 综合" group-title="央视频道" catchup-source="?playseek=${(b)yyyyMMddHHmmss}-${(e)yyyyMMddHHmmss}",CCTV-1 综合
        http://192.168.0.99:8767/cctv1.m3u8
        #EXTINF:-1 group-title="卫视频道",湖南卫视
        http://192.168.0.99:8767/hunan.m3u8
        """);
    Equal(2, list.Channels.Count);
    Equal("CCTV-1 综合", list.Channels[0].Name);
    Equal("央视频道", list.Channels[0].Group);
    Equal("https://example.com/epg.xml.gz", list.EpgUrl);
    Equal("http://192.168.0.99:8767/cctv1.m3u8", list.Channels[0].Url);
    Equal("湖南卫视", list.Channels[1].Name);
});
Check("空列表给出错误", () => Throws<FormatException>(() => PlaylistParser.Parse("#EXTM3U\n# 注释")));

const string xml = """
    <?xml version="1.0" encoding="UTF-8"?>
    <!DOCTYPE tv SYSTEM "https://example.invalid/xmltv.dtd">
    <tv>
      <channel id="one"><display-name>CCTV-1 综合</display-name></channel>
      <channel id="five"><display-name>CCTV5</display-name></channel>
      <channel id="fiveplus"><display-name>CCTV5+</display-name></channel>
      <channel id="regional-a"><display-name>综合频道</display-name></channel>
      <channel id="regional-b"><display-name>综合频道</display-name></channel>
      <programme channel="one" start="20261222193000 +0800" stop="20261222200000 +0800"><title>焦点访谈</title></programme>
      <programme channel="one" start="20261222190000 +0800" stop="20261222193000 +0800"><title>新闻联播</title><desc>测试节目简介</desc></programme>
      <programme channel="one" start="20261222200000 +0800" stop="20261222210000 +0800"><title>电视剧</title></programme>
      <programme channel="five" start="20261222190000 +0800" stop="20261222200000 +0800"><title>体育新闻</title></programme>
      <programme channel="fiveplus" start="20261222190000 +0800" stop="20261222200000 +0800"><title>体育赛事</title></programme>
      <programme channel="one" start="无效时间" stop="20261222200000 +0800"><title>无效记录</title></programme>
    </tv>
    """;
var guide = XmlTvReader.ParsePayload(Encoding.UTF8.GetBytes(xml));
var at = DateTimeOffset.Parse("2026-12-22T19:15:00+08:00");
Check("XMLTV 顺序无关，当前及下一节目正确", () =>
{
    var pair = guide.GetNowNext(new Channel("其他名字", "", TvgId: "one"), at);
    Equal("新闻联播", pair.Current?.Title);
    Equal("焦点访谈", pair.Next?.Title);
    Equal(50d, pair.Progress(at));
    Equal(1, guide.SkippedCount);
    Equal("测试节目简介", pair.Current?.Description);
});
Check("tvg-id 优先于频道名称", () =>
    Equal("体育新闻", guide.GetNowNext(new Channel("CCTV1", "", TvgId: "five"), at).Current?.Title));
Check("没有标识时兼容 CCTV1 / CCTV-1 综合名称", () =>
    Equal("新闻联播", guide.GetNowNext(new Channel("CCTV1", ""), at).Current?.Title));
Check("CCTV5 与 CCTV5+ 不混台", () =>
{
    Equal("体育新闻", guide.GetNowNext(new Channel("CCTV-5 高清", ""), at).Current?.Title);
    Equal("体育赛事", guide.GetNowNext(new Channel("CCTV-5+ 体育赛事", ""), at).Current?.Title);
});
Check("重名频道不会错误自动匹配", () =>
    Equal(false, guide.GetNowNext(new Channel("综合频道", ""), at).Matched));
Check("节目切换边界即时变更", () =>
{
    var pair = guide.GetNowNext(new Channel("CCTV1", ""), at.AddMinutes(15));
    Equal("焦点访谈", pair.Current?.Title);
    Equal("电视剧", pair.Next?.Title);
    Equal(0d, pair.Progress(at.AddMinutes(15)));
});
Check("过期节目单不会继续显示为正在播出", () =>
{
    var pair = guide.GetNowNext(new Channel("CCTV1", ""), at.AddDays(1));
    Equal(true, pair.Matched);
    Equal<Programme?>(null, pair.Current);
    Equal<Programme?>(null, pair.Next);
});
Check("节目空档仍能显示下个节目", () =>
{
    var pair = guide.GetNowNext(new Channel("CCTV1", ""), at.AddMinutes(-30));
    Equal<Programme?>(null, pair.Current);
    Equal("新闻联播", pair.Next?.Title);
});
Check("跨时区代表同一播出时刻", () =>
{
    Equal(true, XmlTvReader.TryParseTime("20261222190000 +0800", out var china));
    Equal(true, XmlTvReader.TryParseTime("20261222110000 +0000", out var utc));
    Equal(china, utc);
    Equal(false, XmlTvReader.TryParseTime("20261222190000 +0860", out _));
    Equal(false, XmlTvReader.TryParseTime("20261222190000 +1500", out _));
});
Check("支持 gzip 压缩节目单", () =>
{
    using var memory = new MemoryStream();
    using (var gzip = new GZipStream(memory, CompressionMode.Compress, leaveOpen: true))
        gzip.Write(Encoding.UTF8.GetBytes(xml));
    Equal("新闻联播", XmlTvReader.ParsePayload(memory.ToArray()).GetNowNext(new Channel("CCTV1", ""), at).Current?.Title);
});
Check("非节目单 XML 与无有效节目有明确错误", () =>
{
    Throws<FormatException>(() => XmlTvReader.ParsePayload(Encoding.UTF8.GetBytes("<html><body>错误网页</body></html>")));
    Throws<FormatException>(() => XmlTvReader.ParsePayload(Encoding.UTF8.GetBytes("<tv><channel id='one'/></tv>")));
});
Check("后续节目列表返回当前结束后的节目", () =>
{
    var channel = new Channel("CCTV1", "");
    var upcoming = guide.GetUpcoming(channel, at, 4);
    Equal(2, upcoming.Count);
    Equal("焦点访谈", upcoming[0].Title);
    Equal("电视剧", upcoming[1].Title);
    Equal(1, guide.GetUpcoming(channel, at.AddMinutes(20), 4).Count);
    Equal("电视剧", guide.GetUpcoming(channel, at.AddMinutes(20), 4)[0].Title);
    Equal(0, guide.GetUpcoming(new Channel("综合频道", ""), at, 4).Count);
});
Console.WriteLine($"\n共 {checks} 项检查，失败 {failures} 项。");
return failures == 0 ? 0 : 1;
