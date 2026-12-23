using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using SkyPlayer.Core;

namespace SkyPlayer.Desktop;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }
}

public sealed class ChannelRow(Channel channel, int index)
{
    public Channel Channel { get; } = channel;
    public int Index { get; } = index;
    public string Name => Channel.Name;
    public string Group => Channel.Group;
    public string Badge => Name.StartsWith("CCTV", StringComparison.OrdinalIgnoreCase) ? "CCTV" : "电视";
}

public sealed class GroupNode(string name, string countText)
{
    public string Name { get; } = name;
    public string CountText { get; } = countText;
}

public sealed class MainViewModel : ObservableObject
{
    public const string AllGroups = "全部分组";

    public ObservableCollection<ChannelRow> Channels { get; } = [];
    public ObservableCollection<GroupNode> Groups { get; } = [new(AllGroups, "")];
    public ObservableCollection<string> SourceHistory { get; } = [];
    public ICollectionView VisibleChannels { get; }
    private string _searchText = "", _selectedGroup = AllGroups;
    private ChannelRow? _selectedChannel;
    private string _playlistTitle = "尚未导入直播源", _statusText = "准备就绪，请导入你的直播源。", _channelName = "请选择频道";
    private string _epgStateText = "尚未订阅", _clockText = "", _epgDateText = "", _mediaInfoText = "";
    private string _currentTitle = "订阅节目单，了解正在播出的内容", _currentTime = "— —", _remaining = "";
    private string _nextTitle = "订阅后显示接下来的节目", _nextTime = "— —";
    private string _currentDescription = "", _nextDescription = "";
    private string _emptyTitle = "你的电视，从这里开始", _emptyDescription = "导入 M3U 或 TXT 直播源，然后从左侧选择一个频道。";
    private string _playlistLocation = "";
    private double _programmeProgress;
    private int _volume = 70;
    private bool _playing, _paused, _fullscreen, _updatingList;

    public MainViewModel()
    {
        VisibleChannels = CollectionViewSource.GetDefaultView(Channels);
        VisibleChannels.Filter = item => item is ChannelRow row &&
            (SelectedGroup == AllGroups || row.Group == SelectedGroup) &&
            (string.IsNullOrWhiteSpace(SearchText) || row.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) RefreshFilter(); } }
    public string SelectedGroup
    {
        get => _selectedGroup;
        set { if (!_updatingList && Set(ref _selectedGroup, value ?? AllGroups)) RefreshFilter(); }
    }
    public ChannelRow? SelectedChannel
    {
        get => _selectedChannel;
        set => Set(ref _selectedChannel, value);
    }
    public string CurrentChannelName { get => _channelName; set => Set(ref _channelName, value); }
    public string PlaylistTitle { get => _playlistTitle; set => Set(ref _playlistTitle, value); }
    public string PlaylistLocation { get => _playlistLocation; set => Set(ref _playlistLocation, value); }
    public string SourceSummary => Groups.Count > 1 ? $"{Groups.Count - 1} 个分组" : "";
    public string ChannelCountText => Channels.Count == 0 ? "支持 M3U / M3U8 / TXT 频道列表" : $"共 {Channels.Count} 个频道 · 本地保存";
    public string VisibleCountText => $"{VisibleChannels.Cast<object>().Count()} 个";
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string MediaInfoText { get => _mediaInfoText; set => Set(ref _mediaInfoText, value); }
    public string EpgStateText { get => _epgStateText; set => Set(ref _epgStateText, value); }
    public string ClockText { get => _clockText; set => Set(ref _clockText, value); }
    public string EpgDateText { get => _epgDateText; set => Set(ref _epgDateText, value); }
    public string CurrentProgrammeTitle { get => _currentTitle; set => Set(ref _currentTitle, value); }
    public string CurrentProgrammeTime { get => _currentTime; set => Set(ref _currentTime, value); }
    public string CurrentProgrammeRemaining { get => _remaining; set => Set(ref _remaining, value); }
    public string NextProgrammeTitle { get => _nextTitle; set => Set(ref _nextTitle, value); }
    public string NextProgrammeTime { get => _nextTime; set => Set(ref _nextTime, value); }
    public string CurrentProgrammeDescription { get => _currentDescription; set => Set(ref _currentDescription, value); }
    public string NextProgrammeDescription { get => _nextDescription; set => Set(ref _nextDescription, value); }
    public double ProgrammeProgress { get => _programmeProgress; set => Set(ref _programmeProgress, value); }
    public string EmptyTitle { get => _emptyTitle; set => Set(ref _emptyTitle, value); }
    public string EmptyDescription { get => _emptyDescription; set => Set(ref _emptyDescription, value); }
    public int Volume { get => _volume; set { if (Set(ref _volume, Math.Clamp(value, 0, 100))) Changed(nameof(VolumeText)); } }
    public string VolumeText => $"{Volume}%";
    public bool Playing { get => _playing; set => Set(ref _playing, value); }
    public bool Paused { get => _paused; set => Set(ref _paused, value); }
    public bool Fullscreen { get => _fullscreen; set { if (Set(ref _fullscreen, value)) Changed(nameof(FullscreenButtonText)); } }
    public string FullscreenButtonText => Fullscreen ? "退出全屏" : "全屏";

    public void ReplaceChannels(IEnumerable<Channel> channels, string title)
    {
        // 不使用 DeferRefresh：绑定中的 ListBox 会在延迟刷新期间处理集合变更并抛异常。
        _updatingList = true;
        try
        {
            SelectedChannel = null;
            _searchText = "";
            Channels.Clear();
            var index = 0;
            foreach (var channel in channels) Channels.Add(new ChannelRow(channel, index++));
            Groups.Clear();
            Groups.Add(new GroupNode(AllGroups, Channels.Count.ToString()));
            foreach (var group in Channels.Select(c => c.Group).Distinct())
                Groups.Add(new GroupNode(group, Channels.Count(c => c.Group == group).ToString()));
            _selectedGroup = AllGroups;
        }
        finally { _updatingList = false; }
        PlaylistTitle = title;
        Changed(nameof(SearchText));
        Changed(nameof(SelectedGroup));
        Changed(nameof(ChannelCountText));
        Changed(nameof(SourceSummary));
        RefreshFilter();
    }

    private void RefreshFilter()
    {
        VisibleChannels.Refresh();
        Changed(nameof(VisibleCountText));
    }
}
