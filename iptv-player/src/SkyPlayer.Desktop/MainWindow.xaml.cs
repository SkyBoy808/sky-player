using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using SkyPlayer.Core;

namespace SkyPlayer.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly SourceLoader _loader = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _playGate = new(1, 1);
    private readonly DispatcherTimer _subscriptionWatch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private CursorPoint _lastSubscriptionCursor;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _marquee = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DispatcherTimer _mediaInfoTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _controlsTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private DateTimeOffset _controlsIdleSince = DateTimeOffset.UtcNow;
    private CursorPoint _lastCursor;
    private bool _overlayShown;
    private const double FullscreenIdleSeconds = 3;
    private double _marqueeOffset;
    private DateTimeOffset _marqueeHoldUntil = DateTimeOffset.MinValue;
    private string _programmeSignature = "";
    private uint _lastDemuxBytes;
    private DateTimeOffset _lastStatsAt;
    private double _measuredBitrate;
    private bool _mediaInfoErrorLogged;
    private bool _mediaInfoLogged;
    private bool _sourceSelectionLoading;
    private PlayerStorage? _storage;
    private AppSettings _settings = new();
    private EpgGuide? _guide;
    private LibVLC? _libVlc;
    private Task<LibVLC>? _initialization;
    private MediaPlayer? _player;
    private Channel? _activeChannel;
    private string[] _localVideos = Array.Empty<string>();
    private int _localVideoIndex;
    private bool _importing, _epgUpdating, _closing, _allowClose, _pickingPlaylistFile, _pickingLocalVideo;
    private long _playVersion;
    private DateTimeOffset _nextEpgRefresh = DateTimeOffset.MaxValue;
    private WindowState _previousWindowState;
    private bool _previousTopmost;
    private Rect _previousBounds;
    private Window? _overlayWindow;
    private IntPtr _windowHandle;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _timer.Tick += Timer_Tick;
        _marquee.Tick += Marquee_Tick;
        _mediaInfoTimer.Tick += MediaInfo_Tick;
        _controlsTimer.Tick += ControlsTimer_Tick;
        _subscriptionWatch.Tick += SubscriptionWatch_Tick;
        SubscriptionPopup.Opened += (_, _) =>
        {
            _lastSubscriptionCursor = CursorPosition();
            _subscriptionWatch.Start();
        };
        SubscriptionPopup.Closed += (_, _) => _subscriptionWatch.Stop();
        StateChanged += Window_StateChanged;
        SourceInitialized += (_, _) =>
        {
            NativeTheme.Apply(this);
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                _windowHandle = source.Handle;
                source.AddHook(WndProc);
            }
        };
        RefreshProgramme();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // 订阅中心的气泡在独立窗口里，Esc 等按键可能先落到气泡上；主窗口和气泡内容都接上。
        if (SubscriptionPopup.Child is UIElement popupContent) popupContent.PreviewKeyDown += SubscriptionPopup_KeyDown;
        try
        {
            _storage = new PlayerStorage();
            _settings = _storage.Load();
            _vm.Volume = _settings.Volume;
            _vm.PlaylistLocation = _settings.PlaylistLocation;
            foreach (var entry in _settings.SourceHistory) _vm.SourceHistory.Add(entry);
            _sourceSelectionLoading = true;
            try
            {
                if (!string.IsNullOrWhiteSpace(_settings.PlaylistLocation))
                {
                    if (!_vm.SourceHistory.Contains(_settings.PlaylistLocation))
                        _vm.SourceHistory.Insert(0, _settings.PlaylistLocation);
                    SourceCombo.SelectedItem = _settings.PlaylistLocation;
                }
            }
            finally { _sourceSelectionLoading = false; }
            if (_settings.Channels.Count > 0)
            {
                _vm.ReplaceChannels(_settings.Channels, _settings.PlaylistTitle);
                ResetGroupSelection();
                _vm.StatusText = "已恢复上次的频道列表，点击频道即可播放。";
            }
        }
        catch (Exception ex) { Report("读取本地设置失败", ex); }

        try
        {
            _initialization = Task.Run(() =>
            {
                LibVLCSharp.Shared.Core.Initialize();
                return new LibVLC("--no-video-title-show", "--network-caching=1200");
            });
            _libVlc = await _initialization;
            AppLog.Write("播放内核就绪");
        }
        catch (Exception ex)
        {
            Report("VLC 播放内核加载失败，请检查程序目录中的 libvlc 文件", ex);
        }
        if (_closing) return;
        if (_storage is not null && File.Exists(_storage.CachePath) &&
            _settings.EpgCacheUrl == _settings.EpgUrl && !string.IsNullOrWhiteSpace(_settings.EpgUrl))
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(_storage.CachePath, _lifetime.Token);
                _guide = await Task.Run(() => SourceLoader.ParseEpg(bytes), _lifetime.Token);
                _vm.EpgStateText = "已载入缓存";
                RefreshProgramme();
            }
            catch (OperationCanceledException) when (_closing) { return; }
            catch (Exception ex) { Report("节目单缓存读取失败，将尝试重新订阅", ex, popup: false); }
        }
        _timer.Start();
        _marquee.Start();
        _mediaInfoTimer.Start();
        _controlsTimer.Start();
        AttachOverlayWindow();
        if (!string.IsNullOrWhiteSpace(_settings.EpgUrl))
        {
            if (_settings.EpgUpdatedAt is null || DateTimeOffset.Now - _settings.EpgUpdatedAt >= TimeSpan.FromHours(6) || _guide is null)
                await UpdateEpgAsync(_settings.EpgUrl);
            else _nextEpgRefresh = _settings.EpgUpdatedAt.Value.AddHours(6);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        OpenSubscriptionCenter();
    }

    private async Task LoadSourceAsync(string location)
    {
        if (_importing || _closing) return;
        _importing = true;
        _vm.StatusText = "正在读取直播源…";
        try
        {
            var result = await _loader.PlaylistAsync(location, _lifetime.Token);
            if (_closing) return;
            await StopPlaybackAsync();
            var title = Uri.TryCreate(location, UriKind.Absolute, out var url) && !url.IsFile
                ? url.Host + " · 在线直播源" : Path.GetFileNameWithoutExtension(location);
            _vm.PlaylistLocation = location;
            _vm.ReplaceChannels(result.Channels, title);
            ResetGroupSelection();
            _settings.Channels = result.Channels.ToList();
            _settings.PlaylistLocation = location;
            _settings.PlaylistTitle = title;
            RecordHistory(location);
            SaveSettings();
            _vm.StatusText = $"导入成功，共 {result.Channels.Count} 个频道。点击左侧频道开始播放。";
            RefreshProgramme();
            if (string.IsNullOrWhiteSpace(_settings.EpgUrl) && !string.IsNullOrWhiteSpace(result.EpgUrl))
                await UpdateEpgAsync(result.EpgUrl);
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex)
        {
            Report("直播源导入失败", ex);
            SyncSourceSelection();
        }
        finally { _importing = false; }
    }

    private void ResetGroupSelection()
    {
        // 频道列表重建后下拉框的选中项会被清空，这里显式选回「全部分组」。
        if (GroupCombo.Items.Count > 0) GroupCombo.SelectedIndex = 0;
    }

    private void SyncSourceSelection()
    {
        // 切换失败时让下拉框回到当前实际使用的订阅源。
        _sourceSelectionLoading = true;
        try { SourceCombo.SelectedItem = _vm.SourceHistory.Contains(_vm.PlaylistLocation) ? _vm.PlaylistLocation : null; }
        finally { _sourceSelectionLoading = false; }
    }

    private async void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_sourceSelectionLoading || _importing || _closing) return;
        if (SourceCombo.SelectedItem is not string location || string.IsNullOrWhiteSpace(location)) return;
        if (string.Equals(location, _vm.PlaylistLocation, StringComparison.Ordinal)) return;
        await LoadSourceAsync(location);
    }

    // ===== 订阅中心：左上角图标按钮 + 气泡对话框（直播源订阅 / EPG 节目单订阅） =====

    private void SubscriptionButton_Click(object sender, RoutedEventArgs e)
    {
        if (SubscriptionPopup.IsOpen) { AppLog.Write("关闭订阅中心", "再次点击图标"); SubscriptionPopup.IsOpen = false; return; }
        if (_closing) return;
        FillSubscriptionCenter();
        SubscriptionPopup.IsOpen = true;
        // 等气泡显示后把焦点放进直播源输入框，键盘可直接操作。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (SubscriptionPopup.IsOpen) PlaylistUrlInput.Focus();
        }), DispatcherPriority.Input);
    }

    private void FillSubscriptionCenter()
    {
        // 每次打开都把输入框填成当前值，并清掉上次的提示。
        PlaylistUrlInput.Text = _settings.PlaylistLocation.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? _settings.PlaylistLocation : "";
        EpgUrlInput.Text = _settings.EpgUrl;
        PlaylistFeedback.Text = "";
        EpgFeedback.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
        EpgFeedback.Text = EpgFeedbackText();
    }

    private void SubscriptionPopup_Close(object sender, RoutedEventArgs e)
    {
        SubscriptionPopup.IsOpen = false;
    }

    private void SubscriptionPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SubscriptionPopup.IsOpen)
        {
            SubscriptionPopup.IsOpen = false;
            e.Handled = true;
            SubscriptionButton.Focus();
        }
    }

    private string EpgFeedbackText()
    {
        if (_epgUpdating) return "正在更新节目单…";
        return _settings.EpgUpdatedAt is { } time ? $"上次更新：{time.ToLocalTime():yyyy-MM-dd HH:mm}" : "尚未订阅节目单";
    }

    // 鼠标点击气泡外、或鼠标从气泡移到主窗口其他位置时关闭；鼠标在左上角图标上不关闭（图标由 Click 自己切换）。
    private void SubscriptionWatch_Tick(object? sender, EventArgs e)
    {
        if (!SubscriptionPopup.IsOpen || _pickingPlaylistFile || _pickingLocalVideo) return;
        var cursor = CursorPosition();
        if (cursor.Equals(_lastSubscriptionCursor)) return;
        _lastSubscriptionCursor = cursor;
        if (IsCursorOverSubscription()) return;
        if (IsCursorOverElement(SubscriptionButton)) return;
        AppLog.Write("关闭订阅中心", $"鼠标离开气泡 光标=({cursor.X},{cursor.Y}) 气泡={PopupBoundsText(SubscriptionPopup)}");
        SubscriptionPopup.IsOpen = false;
    }

    private static string PopupBoundsText(Popup popup)
    {
        try
        {
            if (popup.Child is FrameworkElement child && child.IsLoaded)
            {
                var a = child.PointToScreen(new Point(0, 0));
                var b = child.PointToScreen(new Point(child.ActualWidth, child.ActualHeight));
                return $"({a.X:0},{a.Y:0})-({b.X:0},{b.Y:0}) 实际={child.ActualWidth:0}x{child.ActualHeight:0}";
            }
            return "未加载";
        }
        catch (Exception ex) { return "读取失败:" + ex.Message; }
    }

    private bool IsCursorOverSubscription()
    {
        // 气泡内容在独立窗口里，用屏幕坐标判断鼠标是否落在气泡矩形内。
        return IsOverPopupContent(SubscriptionPopup);
    }

    private bool IsCursorOverElement(FrameworkElement element)
    {
        if (!element.IsLoaded) return false;
        try
        {
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            return IsCursorInRect(CursorPosition(), topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
        }
        catch { return false; }
    }

    private static CursorPoint CursorPosition()
    {
        GetCursorPos(out var point);
        return point;
    }

    private static bool IsCursorInRect(CursorPoint cursor, double left, double top, double right, double bottom)
        => cursor.X >= left && cursor.X < right && cursor.Y >= top && cursor.Y < bottom;

    // 空画面里的「选择直播源文件」：打开订阅中心并把光标放进直播源输入框，方便直接粘贴网址或选择文件。
    private void OpenSubscriptionCenter()
    {
        if (_closing) return;
        FillSubscriptionCenter();
        SubscriptionPopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (SubscriptionPopup.IsOpen) PlaylistUrlInput.Focus();
        }), DispatcherPriority.Input);
    }

    private async void PickPlaylistFile_Click(object sender, RoutedEventArgs e)
    {
        if (_importing || _closing) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择直播源频道列表",
            Filter = "直播源列表 (*.m3u;*.m3u8;*.txt)|*.m3u;*.m3u8;*.txt|所有文件 (*.*)|*.*"
        };
        // 文件选择框打开期间不自动收起订阅中心，取消后还能继续操作气泡。
        bool? picked;
        _pickingPlaylistFile = true;
        try { picked = picker.ShowDialog(this); }
        finally { _pickingPlaylistFile = false; _lastSubscriptionCursor = CursorPosition(); }
        if (picked != true) return;
        PlaylistFeedback.Text = "";
        await LoadSourceAsync(picker.FileName);
        if (!_closing && string.Equals(_settings.PlaylistLocation, picker.FileName, StringComparison.Ordinal))
            SubscriptionPopup.IsOpen = false;
    }

    private async void ImportUrl_Click(object sender, RoutedEventArgs e)
    {
        if (_importing || _closing) return;
        string url;
        try { url = SourceLoader.HttpUrl(PlaylistUrlInput.Text).AbsoluteUri; }
        catch (FormatException ex) { PlaylistFeedback.Text = ex.Message; return; }
        PlaylistFeedback.Text = "";
        await LoadSourceAsync(url);
        // 导入成功后收起气泡，回到主界面看频道列表；失败时保持打开，方便修改网址重试。
        if (!_closing && string.Equals(_settings.PlaylistLocation, url, StringComparison.Ordinal))
            SubscriptionPopup.IsOpen = false;
    }

    private async void SaveEpg_Click(object sender, RoutedEventArgs e)
    {
        if (_epgUpdating || _closing) return;
        string url;
        try { url = SourceLoader.HttpUrl(EpgUrlInput.Text).AbsoluteUri; }
        catch (FormatException ex)
        {
            EpgFeedback.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            EpgFeedback.Text = ex.Message;
            return;
        }
        EpgFeedback.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
        EpgFeedback.Text = "正在更新节目单…";
        SubscriptionPopup.IsOpen = false;
        await UpdateEpgAsync(url, popup: true);
    }

    private async Task UpdateEpgAsync(string url, bool popup = false)
    {
        if (_epgUpdating || _closing) return;
        _epgUpdating = true;
        _vm.EpgStateText = "正在更新…";
        try
        {
            var result = await _loader.EpgAsync(url, _lifetime.Token);
            if (_closing) return;
            _guide = result.Guide;
            _settings.EpgUrl = url;
            _settings.EpgUpdatedAt = DateTimeOffset.Now;
            // 缓存先成功落盘，再记录其所属订阅，避免把旧缓存当作新订阅。
            if (_storage is not null)
            {
                _storage.SaveCache(result.Bytes);
                _settings.EpgCacheUrl = url;
                SaveSettings();
            }
            _nextEpgRefresh = DateTimeOffset.Now.AddHours(6);
            _vm.EpgStateText = $"已更新 · {_guide.ChannelCount} 个频道";
            _vm.StatusText = $"节目单更新成功，共 {_guide.ProgrammeCount} 条节目" +
                (_guide.SkippedCount > 0 ? $"，跳过 {_guide.SkippedCount} 条无效记录。" : "。");
            RefreshProgramme();
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex)
        {
            _vm.EpgStateText = _guide is null ? "更新失败" : "更新失败 · 保留缓存";
            _nextEpgRefresh = DateTimeOffset.Now.AddHours(6);
            Report("节目单更新失败", ex, popup);
        }
        finally { _epgUpdating = false; }
    }

    private async void Channel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshProgramme();
        if (_vm.SelectedChannel is not null) await PlaySelectedAsync();
    }

    private async void OpenLocalVideo_Click(object sender, RoutedEventArgs e)
    {
        if (_closing || _importing) return;
        await PickAndPlayLocalVideosAsync();
    }

    // 打开本地视频：选择一个或多个本地视频文件，按顺序直接播放，不改变当前订阅源。
    private async Task PickAndPlayLocalVideosAsync()
    {
        if (_closing) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "打开本地视频",
            Multiselect = true,
            Filter = "常见视频文件 (*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.flv;*.ts;*.m4v;*.mpg;*.mpeg;*.webm)|*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.flv;*.ts;*.m4v;*.mpg;*.mpeg;*.webm|所有文件 (*.*)|*.*"
        };
        bool? picked;
        _pickingLocalVideo = true;
        // 先收起订阅中心气泡，避免盖住弹出的本地视频文件选择框。
        SubscriptionPopup.IsOpen = false;
        try { picked = picker.ShowDialog(this); }
        finally { _pickingLocalVideo = false; _lastSubscriptionCursor = CursorPosition(); }
        if (picked != true || picker.FileNames.Length == 0) return;
        await PlayLocalVideosAsync(picker.FileNames);
    }

    private async Task PlayLocalVideosAsync(string[] files)
    {
        if (_closing) return;
        if (_libVlc is null)
        {
            _vm.StatusText = "播放内核尚未就绪，请稍后再试。";
            return;
        }
        var version = ++_playVersion;
        await _playGate.WaitAsync();
        try
        {
            if (_closing || version != _playVersion) return;
            await ReleasePlayerAsync();
            if (_closing || version != _playVersion) return;
            var list = files.Where(File.Exists).ToList();
            if (list.Count == 0)
            {
                _vm.StatusText = "没有找到可播放的视频文件。";
                return;
            }
            _localVideos = list.ToArray();
            _localVideoIndex = 0;
            _activeChannel = null;
            RefreshProgramme();
            var name = Path.GetFileName(list[0]);
            _vm.CurrentChannelName = name;
            _vm.Paused = false;
            _vm.Playing = false;
            ResetMediaInfo();
            var player = new MediaPlayer(_libVlc) { Volume = _vm.Volume };
            _player = player;
            player.Playing += (_, _) => PlaybackEvent(player, version, () =>
            {
                _vm.Paused = false;
                _vm.Playing = true;
                _vm.StatusText = $"正在播放：{_vm.CurrentChannelName}";
                RefreshMediaInfo();
            });
            player.Paused += (_, _) => PlaybackEvent(player, version, () =>
            {
                _vm.Paused = true;
                _vm.Playing = false;
                _vm.StatusText = $"已暂停：{_vm.CurrentChannelName}";
            });
            player.EndReached += (_, _) => PlaybackEvent(player, version, async () =>
            {
                // 自动播放下一个选中的文件；全部播完就停在「播放已结束」，点「播放」可重播第一个。
                if (_localVideoIndex + 1 < list.Count)
                {
                    _localVideoIndex++;
                    var next = list[_localVideoIndex];
                    _vm.CurrentChannelName = Path.GetFileName(next);
                    _vm.StatusText = $"正在播放：{_vm.CurrentChannelName}";
                    ResetMediaInfo();
                    try
                    {
                        await Task.Run(() =>
                        {
                            if (ReferenceEquals(_player, player) && !_closing)
                            {
                                using var nextMedia = new Media(_libVlc, new Uri(next));
                                player.Play(nextMedia);
                            }
                        });
                    }
                    catch (Exception ex) { AppLog.Write("本地视频切换失败", Path.GetFileName(next), ex); }
                }
                else
                {
                    _vm.Playing = false;
                    _vm.Paused = false;
                    ResetMediaInfo();
                    _vm.StatusText = $"{_vm.CurrentChannelName} 播放结束，点击画面下方的「播放」可重新观看，或在左侧选择频道回到直播。";
                }
            });
            VideoView.MediaPlayer = player;
            ShowVideo(true);
            _vm.StatusText = $"正在播放：{name}";
            AppLog.Write("播放本地视频", Path.GetFileName(list[0]));
            var success = await Task.Run(() =>
            {
                using var media = new Media(_libVlc, new Uri(list[0]));
                return _player == player && !_closing && player.Play(media);
            });
            if (!success && version == _playVersion && !_closing) LocalVideoFailed(name);
        }
        catch (Exception ex)
        {
            if (!_closing && version == _playVersion)
            {
                _vm.Playing = false;
                _vm.Paused = false;
                ShowVideo(false);
                EmptyPlayer.Visibility = Visibility.Visible;
                Report("无法播放此本地视频", ex);
            }
        }
        finally { _playGate.Release(); }
    }

    private void LocalVideoFailed(string name)
    {
        _vm.Playing = false;
        _vm.Paused = false;
        ResetMediaInfo();
        ShowVideo(false);
        EmptyPlayer.Visibility = Visibility.Visible;
        _vm.EmptyTitle = "这个视频暂时无法播放";
        _vm.EmptyDescription = "可能是不支持的格式，或者文件已损坏、已被移动。";
        _vm.StatusText = $"无法播放：{name}";
        AppLog.Write("本地视频播放失败", name);
    }

    private async Task PlaySelectedAsync()
    {
        var selected = _vm.SelectedChannel;
        if (selected is null || _closing) return;
        if (_libVlc is null)
        {
            _vm.StatusText = "播放内核尚未就绪，请稍后再试。";
            return;
        }
        var version = ++_playVersion;
        await _playGate.WaitAsync();
        try
        {
            if (_closing || version != _playVersion) return;
            await ReleasePlayerAsync();
            if (_closing || version != _playVersion) return;
            var channel = selected.Channel;
            _activeChannel = channel;
            ResetLocalVideoState();
            _vm.CurrentChannelName = channel.Name;
            _vm.Paused = false;
            ResetMediaInfo();
            RefreshProgramme();
            var player = new MediaPlayer(_libVlc) { Volume = _vm.Volume };
            _player = player;
            player.Playing += (_, _) => PlaybackEvent(player, version, () =>
            {
                _vm.Paused = false;
                _vm.Playing = true;
                _vm.StatusText = $"正在播放：{channel.Name}";
                RefreshMediaInfo();
            });
            player.Paused += (_, _) => PlaybackEvent(player, version, () =>
            {
                _vm.Paused = true;
                _vm.Playing = false;
                _vm.StatusText = $"已暂停：{channel.Name}";
            });
            player.EncounteredError += (_, _) => PlaybackEvent(player, version, () => PlaybackFailed(channel));
            player.EndReached += (_, _) => PlaybackEvent(player, version, () =>
            {
                _vm.Paused = false;
                _vm.Playing = false;
                _vm.StatusText = $"{channel.Name} 的播放已结束，点击播放可重新连接，或点击左侧其他频道。";
                ResetMediaInfo();
            });
            VideoView.MediaPlayer = player;
            ShowVideo(true);
            _vm.StatusText = $"正在连接：{channel.Name}…";
            _settings.LastChannelUrl = channel.Url;
            AppLog.Write("播放频道", $"名称={channel.Name}，地址={AppLog.Location(channel.Url)}");
            using var media = new Media(_libVlc, new Uri(channel.Url));
            if (!string.IsNullOrWhiteSpace(channel.UserAgent)) media.AddOption(":http-user-agent=" + channel.UserAgent);
            if (!string.IsNullOrWhiteSpace(channel.Referrer)) media.AddOption(":http-referrer=" + channel.Referrer);
            var success = await Task.Run(() => player.Play(media));
            if (!success && version == _playVersion && !_closing) PlaybackFailed(channel);
        }
        catch (Exception ex)
        {
            if (!_closing && version == _playVersion)
            {
                _vm.Playing = false;
                _vm.Paused = false;
                ShowVideo(false);
                EmptyPlayer.Visibility = Visibility.Visible;
                Report("无法播放此频道", ex);
            }
        }
        finally { _playGate.Release(); }
    }

    private void PlaybackEvent(MediaPlayer player, long version, Action action)
    {
        if (_closing || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_closing && version == _playVersion && ReferenceEquals(_player, player)) action();
        }));
    }

    private void PlaybackFailed(Channel channel)
    {
        _vm.Playing = false;
        _vm.Paused = false;
        ResetMediaInfo();
        ShowVideo(false);
        EmptyPlayer.Visibility = Visibility.Visible;
        _vm.EmptyTitle = "这个频道暂时无法播放";
        _vm.EmptyDescription = "请检查直播源是否有效、网络是否可达，也可以选择其他频道。";
        _vm.StatusText = $"连接失败：{channel.Name}，点击左侧频道可重试。";
        AppLog.Write("频道播放失败", $"名称={channel.Name}，地址={AppLog.Location(channel.Url)}");
    }

    private void ResetLocalVideoState()
    {
        _localVideos = Array.Empty<string>();
        _localVideoIndex = 0;
    }

    private async Task ReleasePlayerAsync()
    {
        var old = _player;
        _player = null;
        ResetMediaInfo();
        VideoView.MediaPlayer = null;
        _vm.Playing = false;
        _vm.Paused = false;
        if (old is not null) await Task.Run(() => { old.Stop(); old.Dispose(); });
    }

    private async Task StopPlaybackAsync()
    {
        ++_playVersion;
        await _playGate.WaitAsync();
        try
        {
            await ReleasePlayerAsync();
            ShowVideo(false);
            EmptyPlayer.Visibility = Visibility.Visible;
            _vm.EmptyTitle = "频道已准备好";
            _vm.EmptyDescription = "从左侧选择一个频道，开始观看。";
            _activeChannel = null;
            ResetLocalVideoState();
            _vm.CurrentChannelName = "请选择频道";
        }
        finally { _playGate.Release(); }
    }

    private void RecordHistory(string location)
    {
        if (string.IsNullOrWhiteSpace(location)) return;
        _sourceSelectionLoading = true;
        try
        {
            var existing = _vm.SourceHistory.FirstOrDefault(item => item == location);
            if (existing is not null) _vm.SourceHistory.Remove(existing);
            _vm.SourceHistory.Insert(0, location);
            while (_vm.SourceHistory.Count > 12) _vm.SourceHistory.RemoveAt(_vm.SourceHistory.Count - 1);
            SourceCombo.SelectedItem = location;
        }
        finally { _sourceSelectionLoading = false; }
        _settings.SourceHistory = _vm.SourceHistory.ToList();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SourceHistory.Count == 0) return;
        var answer = MessageBox.Show(this, "确定要清除订阅历史记录吗？\n（当前正在使用的订阅源会保留）", "老王播放器",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        var current = _vm.PlaylistLocation;
        _sourceSelectionLoading = true;
        try
        {
            _vm.SourceHistory.Clear();
            if (!string.IsNullOrWhiteSpace(current)) _vm.SourceHistory.Add(current);
            SourceCombo.SelectedItem = string.IsNullOrWhiteSpace(current) ? null : current;
        }
        finally { _sourceSelectionLoading = false; }
        _settings.SourceHistory = _vm.SourceHistory.ToList();
        try { SaveSettings(); }
        catch (Exception ex) { AppLog.Write("保存历史记录失败", error: ex); }
        _vm.StatusText = "订阅历史已清除。";
    }

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_player is not null) _player.Volume = (int)e.NewValue;
    }

    private void VolumeButton_Click(object sender, RoutedEventArgs e)
    {
        VolumePopup.IsOpen = !VolumePopup.IsOpen;
    }

    // Popup 的子内容在独立窗口里，Popup 自身的 IsMouseOver 不可靠；这里按屏幕坐标判断鼠标是否在气泡内。
    private static bool IsOverPopupContent(Popup popup)
    {
        if (popup.Child is not FrameworkElement child || !child.IsLoaded) return false;
        try
        {
            var topLeft = child.PointToScreen(new Point(0, 0));
            var bottomRight = child.PointToScreen(new Point(child.ActualWidth, child.ActualHeight));
            return IsCursorInRect(CursorPosition(), topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
        }
        catch { return false; }
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 点击窗口其他位置时收起音量面板；面板内部的点击（会冒泡经过主窗口）不收起。
        if (VolumePopup.IsOpen && !VolumeButton.IsMouseOver && !IsOverPopupContent(VolumePopup)) VolumePopup.IsOpen = false;
        // 点击窗口其他位置（例如开始拖动窗口）时收起订阅中心气泡。
        // 气泡里的鼠标事件也会经过这里（WPF Popup 的事件会向上冒泡到宿主窗口），所以要先排除气泡内部。
        if (SubscriptionPopup.IsOpen && !IsCursorOverElement(SubscriptionButton) && !IsCursorOverSubscription())
        {
            AppLog.Write("关闭订阅中心", "点击窗口其他位置");
            SubscriptionPopup.IsOpen = false;
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        // 点击弹出的音量面板时，主窗口也会暂时失去焦点；等输入处理完再判断，
        // 鼠标仍在面板或按钮上就保持打开，否则（例如切到别的程序）收起面板。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (VolumePopup.IsOpen && !IsOverPopupContent(VolumePopup) && !VolumeButton.IsMouseOver)
                VolumePopup.IsOpen = false;
            // 切到别的程序时也收起订阅中心；点击气泡内部导致主窗口暂时失焦时保持打开。
            if (SubscriptionPopup.IsOpen && !_pickingPlaylistFile && !_pickingLocalVideo && !IsCursorOverSubscription() && !IsCursorOverElement(SubscriptionButton))
            {
                AppLog.Write("关闭订阅中心", $"窗口失焦 光标={CursorPosition().X},{CursorPosition().Y} 气泡={PopupBoundsText(SubscriptionPopup)}");
                SubscriptionPopup.IsOpen = false;
            }
        }), DispatcherPriority.Input);
    }

    private void VolumePopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            VolumePopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void ResetMarquee()
    {
        _marqueeOffset = 0;
        _marqueeHoldUntil = DateTimeOffset.MinValue;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closing) return;
            ProgrammeScroller.UpdateLayout();
            ProgrammeScroller.ScrollToHorizontalOffset(0);
        }), DispatcherPriority.Loaded);
    }

    private void Marquee_Tick(object? sender, EventArgs e)
    {
        if (!IsLoaded || _closing) return;
        var viewport = ProgrammeScroller.ViewportWidth;
        var extent = ProgrammeScroller.ExtentWidth;
        // 两个节目都能完整显示时不滚动；只有内容超出宽度才从右向左滚动。
        if (viewport <= 0 || extent <= viewport + 1)
        {
            if (_marqueeOffset != 0)
            {
                _marqueeOffset = 0;
                ProgrammeScroller.ScrollToHorizontalOffset(0);
            }
            return;
        }
        var now = DateTimeOffset.Now;
        var max = extent - viewport;
        if (_marqueeOffset > max) _marqueeOffset = max;
        if (_marqueeHoldUntil == DateTimeOffset.MinValue) _marqueeHoldUntil = now.AddSeconds(3);
        if (now < _marqueeHoldUntil) return;
        if (_marqueeOffset >= max - 0.01)
        {
            // 滚到末尾停留 3 秒后回到开头。
            _marqueeOffset = 0;
            _marqueeHoldUntil = now.AddSeconds(3);
            ProgrammeScroller.ScrollToHorizontalOffset(0);
            return;
        }
        _marqueeOffset = Math.Min(max, _marqueeOffset + 0.6);
        if (_marqueeOffset >= max - 0.01) _marqueeHoldUntil = now.AddSeconds(3);
        ProgrammeScroller.ScrollToHorizontalOffset(_marqueeOffset);
    }

    private void ProgrammeScroller_Wheel(object sender, MouseWheelEventArgs e)
    {
        var extent = ProgrammeScroller.ExtentWidth;
        var viewport = ProgrammeScroller.ViewportWidth;
        if (extent <= viewport + 1) return;
        _marqueeOffset = Math.Clamp(_marqueeOffset - Math.Sign(e.Delta) * 40, 0, extent - viewport);
        _marqueeHoldUntil = DateTimeOffset.Now.AddSeconds(3);
        ProgrammeScroller.ScrollToHorizontalOffset(_marqueeOffset);
        e.Handled = true;
    }

    private void ResetMediaInfo()
    {
        _vm.MediaInfoText = "";
        _lastDemuxBytes = 0;
        _lastStatsAt = default;
        _measuredBitrate = 0;
        _mediaInfoErrorLogged = false;
        _mediaInfoLogged = false;
    }

    private void MediaInfo_Tick(object? sender, EventArgs e)
    {
        if (!IsLoaded || _closing) return;
        RefreshMediaInfo();
    }

    private void RefreshMediaInfo()
    {
        var player = _player;
        if (player is null || _activeChannel is null)
        {
            if (_vm.MediaInfoText.Length > 0) ResetMediaInfo();
            return;
        }
        var state = player.State;
        if (state is VLCState.Stopped or VLCState.Ended or VLCState.Error or VLCState.NothingSpecial)
        {
            if (_vm.MediaInfoText.Length > 0) ResetMediaInfo();
            return;
        }
        if (state is not (VLCState.Playing or VLCState.Paused or VLCState.Buffering or VLCState.Opening)) return;
        try
        {
            using var media = player.Media;
            if (media is null) return;
            MediaTrack? video = null;
            var tracks = media.Tracks;
            if (tracks is not null)
            {
                foreach (var track in tracks)
                {
                    if (track.TrackType == TrackType.Video && track.Data.Video.Width > 0 && track.Data.Video.Height > 0)
                    {
                        video = track;
                        break;
                    }
                }
            }
            uint width = video?.Data.Video.Width ?? 0, height = video?.Data.Video.Height ?? 0;
            uint px = 0, py = 0;
            if ((width == 0 || height == 0) && player.Size(0, ref px, ref py) && px > 0 && py > 0)
            {
                width = px;
                height = py;
            }
            if (width == 0 || height == 0) return;

            var stats = media.Statistics;
            var now = DateTimeOffset.UtcNow;
            double instant = 0;
            // 直播流用 DemuxReadBytes 的增量计算实际码率（ReadBytes 在 HLS 下不增长）。
            // 字段是 32 位累计值，长时间播放会回绕，用无符号差值可正确处理。
            var currentDemuxBytes = unchecked((uint)stats.DemuxReadBytes);
            if (_lastStatsAt != default)
            {
                var seconds = (now - _lastStatsAt).TotalSeconds;
                var delta = unchecked(currentDemuxBytes - _lastDemuxBytes);
                if (seconds >= 0.5 && delta > 0 && delta < 500_000_000) instant = delta * 8.0 / seconds;
            }
            _lastDemuxBytes = currentDemuxBytes;
            _lastStatsAt = now;
            if (instant > 0) _measuredBitrate = _measuredBitrate <= 0 ? instant : _measuredBitrate * 0.6 + instant * 0.4;

            double bitrate = _measuredBitrate > 0 ? _measuredBitrate : (video?.Bitrate ?? 0);

            var fps = 0.0;
            if (video is not null && video.Value.Data.Video.FrameRateDen > 0 && video.Value.Data.Video.FrameRateNum > 0)
                fps = (double)video.Value.Data.Video.FrameRateNum / video.Value.Data.Video.FrameRateDen;
            if (fps <= 0) fps = player.Fps;

            var parts = new List<string> { $"分辨率 {width}×{height}" };
            if (fps > 0) parts.Add("帧率 " + fps.ToString("0.##", CultureInfo.InvariantCulture) + " fps");
            var bitrateText = FormatBitrate(bitrate);
            if (bitrateText.Length > 0) parts.Add("码率 " + bitrateText);
            var codec = video is not null
                ? ShortCodec(media.CodecDescription(TrackType.Video, video.Value.Codec), video.Value.Codec)
                : "";
            if (codec.Length > 0) parts.Add("编码 " + codec);
            var text = string.Join(" · ", parts);
            _vm.MediaInfoText = text;
            if (!_mediaInfoLogged)
            {
                _mediaInfoLogged = true;
                AppLog.Write("视频信息", text);
            }
        }
        catch (Exception ex)
        {
            if (!_mediaInfoErrorLogged)
            {
                _mediaInfoErrorLogged = true;
                AppLog.Write("读取视频信息失败", error: ex);
            }
        }
    }

    private static string FormatBitrate(double bitsPerSecond)
    {
        if (bitsPerSecond <= 0) return "";
        if (bitsPerSecond >= 1_000_000)
            return (bitsPerSecond / 1_000_000).ToString("0.##", CultureInfo.InvariantCulture) + " Mbps";
        if (bitsPerSecond >= 1_000)
            return (bitsPerSecond / 1_000).ToString("0.#", CultureInfo.InvariantCulture) + " Kbps";
        return bitsPerSecond.ToString("0", CultureInfo.InvariantCulture) + " bps";
    }

    private static string ShortCodec(string? description, uint fourcc)
    {
        var text = description?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            var cut = text.IndexOf(" - ", StringComparison.Ordinal);
            if (cut > 0) text = text[..cut];
            cut = text.IndexOf(" (", StringComparison.Ordinal);
            if (cut > 0) text = text[..cut];
            text = text.Trim();
            return text.ToUpperInvariant() switch
            {
                "H264" or "AVC1" => "H.264",
                "HEVC" or "HVC1" or "HEV1" => "H.265",
                "MPEG-4" or "MP4V" => "MPEG-4",
                "MPEG-1/2" or "MP2V" or "MPGV" => "MPEG-2",
                _ => text
            };
        }
        var chars = new char[4];
        for (var i = 0; i < 4; i++) chars[i] = (char)((fourcc >> (i * 8)) & 0xFF);
        var four = new string(chars).Trim('\0', ' ');
        return four.ToLowerInvariant() switch
        {
            "h264" or "avc1" => "H.264",
            "hevc" or "hvc1" or "hev1" => "H.265",
            "" => "",
            _ => four.ToUpperInvariant()
        };
    }

    private void RefreshProgramme()
    {
        var now = DateTimeOffset.Now;
        _vm.ClockText = now.ToString("HH:mm");
        _vm.EpgDateText = now.ToString("MM月dd日 dddd");
        var selected = _activeChannel ?? _vm.SelectedChannel?.Channel;
        var result = selected is null ? null : _guide?.GetNowNext(selected, now);
        _vm.CurrentProgrammeTime = result?.Current?.TimeLabel ?? "— —";
        _vm.NextProgrammeTime = result?.Next?.TimeLabel ?? "— —";
        _vm.CurrentProgrammeDescription = result?.Current?.Description ?? "";
        _vm.NextProgrammeDescription = result?.Next?.Description ?? "";
        _vm.ProgrammeProgress = result?.Progress(now) ?? 0;
        _vm.CurrentProgrammeRemaining = result?.Current is { } current ? $"还剩 {Math.Ceiling((current.End - now).TotalMinutes)} 分钟" : "";
        var placeholder = selected is null ? "选择频道后显示节目" : _guide is null ? "请先添加节目单订阅" :
            result?.Matched != true ? "未匹配到该频道的节目单" : "当前时段暂无节目数据";
        _vm.CurrentProgrammeTitle = result?.Current?.Title ?? placeholder;
        _vm.NextProgrammeTitle = result?.Next?.Title ?? (selected is null || _guide is null ? "订阅后显示接下来的节目" : "暂无后续节目数据");
        // 节目内容变化时才复位滚动条；每 15 秒的剩余时间刷新不打断正在进行的滚动。
        var signature = $"{_vm.CurrentProgrammeTitle}\u001F{_vm.CurrentProgrammeTime}\u001F{_vm.NextProgrammeTitle}\u001F{_vm.NextProgrammeTime}";
        if (signature != _programmeSignature)
        {
            _programmeSignature = signature;
            ResetMarquee();
        }
    }

    private async void Timer_Tick(object? sender, EventArgs e)
    {
        RefreshProgramme();
        if (!_closing && !_epgUpdating && DateTimeOffset.Now >= _nextEpgRefresh && !string.IsNullOrWhiteSpace(_settings.EpgUrl))
            await UpdateEpgAsync(_settings.EpgUrl);
    }

    private void ShowVideo(bool visible)
    {
        VideoView.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // 覆盖层内容位于 VideoView 的独立前景窗口，先隐藏；鼠标进入画面或全屏时再由定时检测显示。
        _overlayShown = false;
        VideoOverlay.Visibility = Visibility.Collapsed;
        if (visible)
        {
            AttachOverlayWindow();
            _lastCursor = default;
            _controlsIdleSince = DateTimeOffset.UtcNow;
        }
    }

    private void AttachOverlayWindow()
    {
        // 点击控制条后键盘焦点落在覆盖层窗口上，需要单独监听它的 Esc / F11。
        var window = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => !ReferenceEquals(w, this) && w.Title == "LibVLCSharp.WPF");
        if (window is null || ReferenceEquals(window, _overlayWindow)) return;
        _overlayWindow = window;
        window.PreviewKeyDown += OverlayWindow_PreviewKeyDown;
        if (new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero)
        {
            if (HwndSource.FromHwnd(handle) is { } source) source.AddHook(WndProc);
        }
        else
        {
            window.SourceInitialized += (_, _) =>
            {
                if (HwndSource.FromHwnd(new WindowInteropHelper(window).Handle) is { } source) source.AddHook(WndProc);
            };
        }
    }

    private void OverlayWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm.Fullscreen) { SetFullscreen(false); e.Handled = true; }
        else if (e.Key == Key.F11) { SetFullscreen(!_vm.Fullscreen); e.Handled = true; }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 无边框窗口最大化时默认铺满整块屏幕（会盖住任务栏），这里把最大化范围限制为所在显示器的工作区。
        const int WmGetMinMaxInfo = 0x0024;
        if (msg == WmGetMinMaxInfo && hwnd == _windowHandle && !_vm.Fullscreen)
        {
            var monitor = MonitorFromWindow(hwnd, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left;
                mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
                mmi.MaxSize.X = info.Work.Right - info.Work.Left;
                mmi.MaxSize.Y = info.Work.Bottom - info.Work.Top;
                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
            }
            return IntPtr.Zero;
        }
        // 覆盖层窗口和主窗口之间焦点会切换，直接在窗口消息层统一接管 F11 / 全屏下的 Esc。
        const int WmKeyDown = 0x0100;
        if (msg != WmKeyDown) return IntPtr.Zero;
        var key = wParam.ToInt32();
        var repeat = (lParam.ToInt64() & 0x40000000) != 0;
        if (key == 0x7A)
        {
            if (!repeat) SetFullscreen(!_vm.Fullscreen);
            handled = true;
        }
        else if (key == 0x1B && _vm.Fullscreen)
        {
            if (!repeat) SetFullscreen(false);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ShowOverlay(bool show)
    {
        if (show && VideoView.Visibility != Visibility.Visible) show = false;
        var target = show ? Visibility.Visible : Visibility.Collapsed;
        if (_overlayShown == show && VideoOverlay.Visibility == target) return;
        _overlayShown = show;
        VideoOverlay.Visibility = target;
    }

    private void ControlsTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsLoaded || _closing) return;
        if (VideoView.Visibility != Visibility.Visible)
        {
            ShowOverlay(false);
            return;
        }
        if (!GetCursorPos(out var cursor)) return;
        var inside = IsCursorOverVideo(cursor);
        if (_vm.Fullscreen)
        {
            // 全屏：鼠标一移动就显示控制条，静止 3 秒后自动隐藏。
            if (cursor.X != _lastCursor.X || cursor.Y != _lastCursor.Y)
            {
                _lastCursor = cursor;
                _controlsIdleSince = DateTimeOffset.UtcNow;
                if (inside) ShowOverlay(true);
            }
            if (!inside) { ShowOverlay(false); return; }
            if (_overlayShown && DateTimeOffset.UtcNow - _controlsIdleSince >= TimeSpan.FromSeconds(FullscreenIdleSeconds))
                ShowOverlay(false);
        }
        else
        {
            // 窗口模式：鼠标在播放画面内才显示，离开画面立即隐藏。
            ShowOverlay(inside);
        }
    }

    private bool IsCursorOverVideo(CursorPoint cursor)
    {
        if (!VideoFrame.IsVisible || VideoFrame.ActualWidth <= 0 || VideoFrame.ActualHeight <= 0) return false;
        try
        {
            var topLeft = VideoFrame.PointToScreen(new Point(0, 0));
            var bottomRight = VideoFrame.PointToScreen(new Point(VideoFrame.ActualWidth, VideoFrame.ActualHeight));
            return cursor.X >= topLeft.X && cursor.X < bottomRight.X && cursor.Y >= topLeft.Y && cursor.Y < bottomRight.Y;
        }
        catch { return false; }
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        VolumePopup.IsOpen = false;
        var player = _player;
        if (player is null) return;
        if (_activeChannel is null)
        {
            // 本地视频：支持暂停后继续播放，播完后点「播放」从头重播。
            var localState = player.State;
            if (localState == VLCState.Paused)
            {
                player.SetPause(false);
                _vm.Paused = false;
                _vm.Playing = true;
                _vm.StatusText = $"正在播放：{_vm.CurrentChannelName}";
            }
            else if (localState is VLCState.Ended or VLCState.Stopped or VLCState.Error or VLCState.NothingSpecial)
            {
                var first = _localVideos.Length > 0 ? _localVideos[0] : null;
                if (first is not null && File.Exists(first))
                {
                    _localVideoIndex = 0;
                    _vm.CurrentChannelName = Path.GetFileName(first);
                    ResetMediaInfo();
                    _vm.Paused = false;
                    _vm.Playing = true;
                    _vm.StatusText = $"正在播放：{_vm.CurrentChannelName}";
                    var success = await Task.Run(() =>
                    {
                        using var media = new Media(_libVlc!, new Uri(first));
                        return ReferenceEquals(_player, player) && !_closing && player.Play(media);
                    });
                    if (!success && !_closing) LocalVideoFailed(Path.GetFileName(first));
                }
            }
            if (!IsActive) Activate();
            return;
        }
        var state = player.State;
        if (state == VLCState.Paused)
        {
            player.SetPause(false);
            _vm.Paused = false;
            _vm.Playing = true;
            _vm.StatusText = $"正在播放：{_activeChannel.Name}";
            AppLog.Write("继续播放", $"频道={_activeChannel.Name}");
        }
        else if (state is VLCState.Ended or VLCState.Stopped or VLCState.Error or VLCState.NothingSpecial)
        {
            // 播放结束后点「播放」：重新连接当前频道。
            AppLog.Write("重新播放", $"频道={_activeChannel.Name}");
            await PlaySelectedAsync();
        }
        if (!IsActive) Activate();
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        VolumePopup.IsOpen = false;
        var player = _player;
        if (player is null || _activeChannel is null && _localVideos.Length == 0) return;
        if (player.State != VLCState.Playing || !player.CanPause) return;
        player.SetPause(true);
        _vm.Paused = true;
        _vm.Playing = false;
        var name = _activeChannel?.Name ?? _vm.CurrentChannelName;
        _vm.StatusText = $"已暂停：{name}";
        AppLog.Write("暂停播放", _activeChannel is not null ? $"频道={name}" : $"本地视频={name}");
        if (!IsActive) Activate();
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e)
    {
        VolumePopup.IsOpen = false;
        SetFullscreen(!_vm.Fullscreen);
    }

    // ===== 无边框窗口：顶栏右侧的最小化 / 最大化（还原）/ 关闭按钮 =====
    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Fullscreen) return;
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Fullscreen) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseWindowButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
        AutomationProperties.SetName(MaximizeButton, maximized ? "还原" : "最大化");
        UpdateWindowFrame();
    }

    private void UpdateWindowFrame()
    {
        // 最大化或全屏时去掉外框 1 像素细线，避免屏幕边缘出现多余线条。
        WindowFrame.BorderThickness = new Thickness(WindowState == WindowState.Maximized || _vm.Fullscreen ? 0 : 1);
    }

    private void VideoOverlay_KeyDown(object sender, KeyEventArgs e)
    {
        // 点击视频上的控制按钮后焦点在覆盖层窗口，这里同样支持 Esc / F11。
        if (e.Key == Key.Escape && _vm.Fullscreen) { SetFullscreen(false); e.Handled = true; }
        else if (e.Key == Key.F11) { SetFullscreen(!_vm.Fullscreen); e.Handled = true; }
    }

    private void SetFullscreen(bool enabled)
    {
        if (enabled == _vm.Fullscreen) return;
        VolumePopup.IsOpen = false;
        SubscriptionPopup.IsOpen = false;
        AppLog.Write(enabled ? "进入全屏" : "退出全屏");
        _vm.Fullscreen = enabled;
        if (enabled)
        {
            _previousWindowState = WindowState;
            _previousTopmost = Topmost;
            _previousBounds = new Rect(Left, Top, Width, Height);
            // 不用 WindowState.Maximized：这里改为普通状态并把窗口精确铺满所在显示器，同时置顶盖住任务栏。
            WindowState = WindowState.Normal;
            Topmost = true;
            var handle = new WindowInteropHelper(this).Handle;
            var monitor = MonitorFromWindow(handle, 2);
            var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref monitorInfo))
            {
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
                Left = monitorInfo.Monitor.Left / dpi.DpiScaleX;
                Top = monitorInfo.Monitor.Top / dpi.DpiScaleY;
                Width = (monitorInfo.Monitor.Right - monitorInfo.Monitor.Left) / dpi.DpiScaleX;
                Height = (monitorInfo.Monitor.Bottom - monitorInfo.Monitor.Top) / dpi.DpiScaleY;
                // 无边框窗口在系统里仍带一圈不可见的缩放边框，把窗口向外扩出这圈边框，画面才能真正铺满显示器。
                UpdateLayout();
                if (Content is FrameworkElement content)
                {
                    var origin = PointToScreen(new Point(0, 0));
                    var leftInset = origin.X - monitorInfo.Monitor.Left;
                    var topInset = origin.Y - monitorInfo.Monitor.Top;
                    var rightInset = monitorInfo.Monitor.Right - (origin.X + content.ActualWidth * dpi.DpiScaleX);
                    var bottomInset = monitorInfo.Monitor.Bottom - (origin.Y + content.ActualHeight * dpi.DpiScaleY);
                    if (leftInset > 0 || topInset > 0 || rightInset > 0 || bottomInset > 0)
                    {
                        Left -= Math.Max(0, leftInset) / dpi.DpiScaleX;
                        Top -= Math.Max(0, topInset) / dpi.DpiScaleY;
                        Width += (Math.Max(0, leftInset) + Math.Max(0, rightInset)) / dpi.DpiScaleX;
                        Height += (Math.Max(0, topInset) + Math.Max(0, bottomInset)) / dpi.DpiScaleY;
                    }
                }
            }
            else
            {
                Left = 0;
                Top = 0;
                Width = SystemParameters.PrimaryScreenWidth;
                Height = SystemParameters.PrimaryScreenHeight;
            }
        }
        else
        {
            WindowState = _previousWindowState;
            if (_previousWindowState == WindowState.Normal)
            {
                Left = _previousBounds.X;
                Top = _previousBounds.Y;
                Width = _previousBounds.Width;
                Height = _previousBounds.Height;
            }
            Topmost = _previousTopmost;
        }
        // 全屏时顶栏隐藏，取消顶部的系统标题栏热区，避免全屏画面上沿还能拖动窗口。
        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome is not null)
        {
            if (chrome.IsFrozen)
            {
                chrome = (WindowChrome)chrome.Clone();
                WindowChrome.SetWindowChrome(this, chrome);
            }
            chrome.CaptionHeight = enabled ? 0 : 58;
        }
        UpdateWindowFrame();
        ChannelSidebar.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        ChannelColumn.Width = new GridLength(enabled ? 0 : 320);
        // 全屏只保留视频画面：隐藏顶栏、频道标题、节目条/音量按钮和底部状态栏。
        TopBar.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        TopRow.Height = new GridLength(enabled ? 0 : 58);
        StatusBar.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        StatusRow.Height = new GridLength(enabled ? 0 : 32);
        ChannelHeader.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        BottomBar.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        PlayerArea.Margin = enabled ? new Thickness(0) : new Thickness(20, 16, 20, 14);
        VideoFrame.CornerRadius = new CornerRadius(enabled ? 0 : 12);
        VideoFrame.BorderThickness = new Thickness(enabled ? 0 : 1);
        VideoControlBar.Margin = new Thickness(0, 0, 0, enabled ? 36 : 18);
        _controlsIdleSince = DateTimeOffset.UtcNow;
        _lastCursor = default;
        AttachOverlayWindow();
        if (enabled) ShowOverlay(true);
        else ShowOverlay(false);
        Activate();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && VolumePopup.IsOpen) { VolumePopup.IsOpen = false; e.Handled = true; }
        else if (e.Key == Key.Escape && SubscriptionPopup.IsOpen) { SubscriptionPopup.IsOpen = false; e.Handled = true; }
        else if (e.Key == Key.F11) { SetFullscreen(!_vm.Fullscreen); e.Handled = true; }
        else if (e.Key == Key.Escape && _vm.Fullscreen) { SetFullscreen(false); e.Handled = true; }
    }

    private void SaveSettings()
    {
        _settings.Volume = _vm.Volume;
        if (_storage is null) throw new IOException("本地数据目录不可用，设置尚未保存。");
        _storage.Save(_settings);
    }

    private void Report(string title, Exception exception, bool popup = true)
    {
        AppLog.Write(title, error: exception);
        _vm.StatusText = title + "：" + exception.Message;
        if (popup && !_closing) MessageBox.Show(this, _vm.StatusText, "老王播放器", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        _marquee.Stop();
        _mediaInfoTimer.Stop();
        _controlsTimer.Stop();
        VolumePopup.IsOpen = false;
        SubscriptionPopup.IsOpen = false;
        _lifetime.Cancel();
        try
        {
            SaveSettings();
        }
        catch (Exception ex)
        {
            AppLog.Write("退出时保存设置失败", error: ex);
            MessageBox.Show(this, "本次设置未能保存：" + ex.Message, "老王播放器");
        }
        try
        {
            await StopPlaybackAsync();
            VideoView.Dispose();
            if (_initialization is not null) _libVlc = await _initialization;
            _libVlc?.Dispose();
            _loader.Dispose();
        }
        catch (Exception ex) { AppLog.Write("释放播放资源失败", error: ex); }
        _allowClose = true;
        Close();
    }
}
