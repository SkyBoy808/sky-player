param([switch]$Capture, [string]$OutputPath)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml, System.Data
$root = if ($env:SKYPLAYER_ROOT) { $env:SKYPLAYER_ROOT } else { Split-Path $PSScriptRoot -Parent }
$desktop = Join-Path $root 'src\SkyPlayer.Desktop'
$utf8 = [System.Text.Encoding]::UTF8

# 直接使用正式程序的 XAML，预览与正式界面共用布局和主题。
function Read-PreviewWindow([string]$file) {
    [xml]$document = [System.IO.File]::ReadAllText($file, $utf8)
    $document.DocumentElement.RemoveAttribute('Class', 'http://schemas.microsoft.com/winfx/2006/xaml')
    foreach ($node in @($document.SelectNodes('//*'))) {
        foreach ($eventName in @('Loaded', 'Closing', 'PreviewKeyDown', 'PreviewMouseDown', 'Deactivated', 'PreviewMouseWheel', 'Click', 'SelectionChanged', 'ValueChanged')) {
            $node.RemoveAttribute($eventName)
        }
        if ($node.LocalName -eq 'VideoView') {
            $placeholder = $document.CreateElement('Grid', 'http://schemas.microsoft.com/winfx/2006/xaml/presentation')
            $placeholder.SetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml', 'VideoView') | Out-Null
            $placeholder.SetAttribute('Visibility', 'Collapsed')
            $node.ParentNode.ReplaceChild($placeholder, $node) | Out-Null
        }
    }
    $reader = New-Object System.Xml.XmlNodeReader $document
    try { return [System.Windows.Markup.XamlReader]::Load($reader) }
    finally { $reader.Close() }
}

$application = New-Object System.Windows.Application
$themeText = [System.IO.File]::ReadAllText((Join-Path $desktop 'Theme.xaml'), $utf8)
$application.Resources.MergedDictionaries.Add([System.Windows.Markup.XamlReader]::Parse($themeText))
$appIconText = [System.IO.File]::ReadAllText((Join-Path $desktop 'AppIcon.xaml'), $utf8)
$application.Resources.MergedDictionaries.Add([System.Windows.Markup.XamlReader]::Parse($appIconText))
$window = Read-PreviewWindow (Join-Path $desktop 'MainWindow.xaml')
$window.Title = '老王播放器 · 界面预览'
# 预览窗口保留系统标题栏，方便随时关闭；正式程序是无边框窗口 + 顶栏自定义按钮。
$window.WindowStyle = 'SingleBorderWindow'
[System.Windows.Shell.WindowChrome]::SetWindowChrome($window, $null)
$window.FindName('MinimizeButton').Add_Click({ $window.WindowState = 'Minimized' })
$window.FindName('MaximizeButton').Add_Click({
    if ($window.WindowState -eq 'Maximized') { $window.WindowState = 'Normal' } else { $window.WindowState = 'Maximized' }
})
$window.FindName('CloseWindowButton').Add_Click({ $window.Close() })

# 订阅中心气泡（预览里用演示数据代替正式的订阅逻辑）。
$popup = $window.FindName('SubscriptionPopup')
$subButton = $window.FindName('SubscriptionButton')
$playlistInput = $window.FindName('PlaylistUrlInput')
$epgInput = $window.FindName('EpgUrlInput')
$playlistFeedback = $window.FindName('PlaylistFeedback')
$epgFeedback = $window.FindName('EpgFeedback')
$epgFeedback.Text = '上次更新：2026-12-23 06:00'
$openSubscription = {
    if ($popup.IsOpen) { $popup.IsOpen = $false; return }
    $playlistInput.Text = 'http://192.168.0.99:8809/playlist/iptv.m3u'
    $epgInput.Text = 'https://epg.zsdc.eu.org/t.xml.gz'
    $playlistFeedback.Text = ''
    $epgFeedback.Text = '上次更新：2026-12-23 06:00'
    $popup.IsOpen = $true
}
$subButton.Add_Click($openSubscription)
# 预览：气泡关闭按钮按提示文字查找（XAML 中未命名）
function Find-PopupCloseButton($parent) {
    for ($i = 0; $i -lt [System.Windows.Media.VisualTreeHelper]::GetChildrenCount($parent); $i++) {
        $child = [System.Windows.Media.VisualTreeHelper]::GetChild($parent, $i)
        if ($child -is [System.Windows.Controls.Button] -and [string]$child.ToolTip -like '*关闭订阅中心*') { return $child }
        $found = Find-PopupCloseButton $child
        if ($null -ne $found) { return $found }
    }
    return $null
}
$popup.Add_Opened({
    $closeButton = Find-PopupCloseButton $popup.Child
    if ($null -ne $closeButton) { $closeButton.Add_Click({ $popup.IsOpen = $false }) }
})
$playlistInput.Add_TextChanged({ $playlistFeedback.Text = '' })
$epgInput.Add_TextChanged({ $epgFeedback.Text = '上次更新：2026-12-23 06:00' })
$window.FindName('ImportUrlButton').Add_Click({
    $text = [string]$playlistInput.Text
    if ($text -notmatch '^https?://') { $playlistFeedback.Text = '请输入以 http:// 或 https:// 开头的有效网址'; return }
    $popup.IsOpen = $false
    $state.StatusText = '界面预览 · 已导入直播源网址（演示）。'
})
$window.FindName('PickPlaylistFileButton').Add_Click({
    [System.Windows.MessageBox]::Show($window, '当前为界面预览。正式程序会打开文件选择窗口。', '老王播放器') | Out-Null
})
$window.FindName('OpenLocalVideoButton').Add_Click({
    $popup.IsOpen = $false
    $state.StatusText = '界面预览 · 已打开本地视频文件选择窗口（演示）。'
})
$window.FindName('SaveEpgButton').Add_Click({
    $text = [string]$epgInput.Text
    if ($text -notmatch '^https?://') { $epgFeedback.Text = '请输入以 http:// 或 https:// 开头的有效网址'; return }
    $popup.IsOpen = $false
    $state.StatusText = '界面预览 · 节目单订阅已保存（演示）。'
})
if ($null -ne $popup.Child) {
    $popup.Child.Add_KeyDown({ param($s, $e) if ($e.Key -eq 'Escape') { $popup.IsOpen = $false; $e.Handled = $true } })
}

$channels = @(
    [pscustomobject]@{ Name = 'CCTV-1 综合'; Group = '央视频道'; Badge = 'CCTV'; Current = '新闻联播'; Next = '焦点访谈' },
    [pscustomobject]@{ Name = 'CCTV-2 财经'; Group = '央视频道'; Badge = 'CCTV'; Current = '经济信息联播'; Next = '经济半小时' },
    [pscustomobject]@{ Name = 'CCTV-3 综艺'; Group = '央视频道'; Badge = 'CCTV'; Current = '综艺喜乐汇'; Next = '开门大吉' },
    [pscustomobject]@{ Name = 'CCTV-5 体育'; Group = '央视频道'; Badge = 'CCTV'; Current = '体育新闻'; Next = '精彩赛事' },
    [pscustomobject]@{ Name = 'CCTV-6 电影'; Group = '央视频道'; Badge = 'CCTV'; Current = '光影星播客'; Next = '电影放映' },
    [pscustomobject]@{ Name = 'CCTV-13 新闻'; Group = '央视频道'; Badge = 'CCTV'; Current = '新闻直播间'; Next = '共同关注' },
    [pscustomobject]@{ Name = '湖南卫视'; Group = '卫视频道'; Badge = '湖南'; Current = '新闻大求真'; Next = '电视剧场' },
    [pscustomobject]@{ Name = '浙江卫视'; Group = '卫视频道'; Badge = '浙江'; Current = '浙江新闻联播'; Next = '中国蓝剧场' }
)
$now = [DateTimeOffset]::Now
$groups = @(
    [pscustomobject]@{ Name = '全部分组'; CountText = '8' },
    [pscustomobject]@{ Name = '央视频道'; CountText = '6' },
    [pscustomobject]@{ Name = '卫视频道'; CountText = '2' }
)
$values = [ordered]@{
    PlaylistTitle = '192.168.0.99 · 在线直播源'
    PlaylistLocation = 'http://192.168.0.99:8809/playlist/iptv.m3u'
    SourceHistory = @('http://192.168.0.99:8809/playlist/iptv.m3u', 'http://example.com/demo.m3u')
    ChannelCountText = '共 8 个频道 · 演示数据'
    VisibleCountText = '8 个'
    SearchText = ''
    Groups = $groups
    SelectedGroup = '全部分组'
    VisibleChannels = $channels
    SelectedChannel = $null
    CurrentChannelName = 'CCTV-1 综合'
    ClockText = $now.ToString('HH:mm')
    EpgDateText = $now.ToString('MM月dd日 dddd')
    EmptyTitle = '直播画面'
    EmptyDescription = '这里是 VLC 播放区域。当前为界面预览，频道和节目均为演示数据。'
    Volume = 70
    VolumeText = '70%'
    MediaInfoText = '分辨率 1920×1080 · 帧率 25 fps · 码率 8.5 Mbps · 编码 H.264'
    EpgStateText = '界面演示'
    CurrentProgrammeTitle = '新闻联播'
    CurrentProgrammeTime = $now.AddMinutes(-15).ToString('HH:mm') + ' — ' + $now.AddMinutes(15).ToString('HH:mm')
    CurrentProgrammeRemaining = '还剩 15 分钟'
    CurrentProgrammeDescription = '演示数据，用于预览当前节目卡片的布局。'
    ProgrammeProgress = 50
    NextProgrammeTitle = '焦点访谈'
    NextProgrammeTime = $now.AddMinutes(15).ToString('HH:mm') + ' — ' + $now.AddMinutes(45).ToString('HH:mm')
    NextProgrammeDescription = '演示数据，用于预览下一节目卡片的布局。'
    StatusText = '正在播放：CCTV-1 综合'
}

# DataRowView 提供属性变更通知，让预览中的频道切换和搜索可以直接体验。
$table = New-Object System.Data.DataTable
foreach ($key in $values.Keys) {
    $type = if ($key -eq 'Volume') { [int] } elseif ($key -eq 'ProgrammeProgress') { [double] } else { [object] }
    $table.Columns.Add($key, $type) | Out-Null
}
$row = $table.NewRow()
foreach ($key in $values.Keys) {
    $value = $values[$key]
    $row[$key] = if ($null -eq $value) { [DBNull]::Value } else { $value.PSObject.BaseObject }
}
$table.Rows.Add($row)
$state = $table.DefaultView[0]
$window.DataContext = $state
$channelList = $window.FindName('ChannelList')
$channelList.Add_SelectionChanged({
    $selected = $channelList.SelectedItem
    if ($null -ne $selected) {
        $state.CurrentChannelName = $selected.Name
        $state.CurrentProgrammeTitle = $selected.Current
        $state.NextProgrammeTitle = $selected.Next
    }
})

function Update-PreviewFilter {
    $search = [string]$state.SearchText
    $group = [string]$state.SelectedGroup
    $filtered = @($channels | Where-Object {
        ($group -eq '全部分组' -or $_.Group -eq $group) -and
        ([string]::IsNullOrWhiteSpace($search) -or $_.Name.IndexOf($search, [StringComparison]::OrdinalIgnoreCase) -ge 0)
    })
    $state.VisibleChannels = $filtered
    $state.VisibleCountText = '{0} 个' -f $filtered.Count
}
$window.FindName('SearchBox').Add_TextChanged({ Update-PreviewFilter })
$groupCombo = $window.FindName('GroupCombo')
if ($null -ne $groupCombo) { $groupCombo.Add_SelectionChanged({ Update-PreviewFilter }) }

# 按 XAML 的原始事件名，为界面预览接入对应演示操作。
$window.Show()
$window.UpdateLayout()
$sourceCombo = $window.FindName('SourceCombo')
if ($null -ne $sourceCombo -and $sourceCombo.Items.Count -gt 0) { $sourceCombo.SelectedIndex = 0 }
$volumeButton = $window.FindName('VolumeButton')
$volumePopup = $window.FindName('VolumePopup')
$volumeSlider = $window.FindName('VolumeSlider')
if ($null -ne $volumeButton -and $null -ne $volumePopup) {
    $volumeButton.Add_Click({ $volumePopup.IsOpen = -not $volumePopup.IsOpen })
}
if ($null -ne $volumeSlider) {
    $volumeSlider.Add_ValueChanged({ $state.VolumeText = '{0}%' -f [int]$volumeSlider.Value })
}
$buttons = New-Object 'System.Collections.Generic.List[System.Windows.Controls.Button]'
function Collect-Buttons($parent) {
    if ($parent -is [System.Windows.Controls.Button]) { $buttons.Add($parent) }
    for ($i = 0; $i -lt [System.Windows.Media.VisualTreeHelper]::GetChildrenCount($parent); $i++) {
        Collect-Buttons ([System.Windows.Media.VisualTreeHelper]::GetChild($parent, $i))
    }
}
Collect-Buttons $window
foreach ($button in $buttons) {
    $content = [string]$button.Content
    if ($content -eq '选择直播源文件') { $button.Add_Click({ & $openSubscription }) }
    elseif ($content -eq '清除') { $button.Add_Click({
        $state.SourceHistory = @($state.PlaylistLocation)
        $state.StatusText = '界面预览 · 订阅历史已清除。'
    }) }
}
$channelList.SelectedIndex = 0
$window.Dispatcher.Invoke([System.Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{}) | Out-Null

if ($Capture) {
    if ([string]::IsNullOrWhiteSpace($OutputPath)) { throw '截图模式需要指定 OutputPath。' }
    $content = $window.Content
    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap ([int]$content.ActualWidth), ([int]$content.ActualHeight), 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($content)
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $file = [System.IO.File]::Create($OutputPath)
    try { $encoder.Save($file) } finally { $file.Dispose() }
    $window.Close()
    Write-Output ('界面加载通过，预览截图已保存：' + $OutputPath)
} else {
    $application.Run() | Out-Null
}
