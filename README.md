# 老王播放器

一个面向 Windows 10 / 11（64 位）的简易中文直播播放器。界面参考 IPTVnator 的深色频道栏、右侧播放区及下方节目卡片布局，使用自己的名称和图形。

![界面预览](docs/ui-preview.png)

## 功能

- C# / WPF 桌面框架，VLC 播放内核（LibVLCSharp）。
- 本地或在线 M3U / M3U8 / TXT **频道列表**导入，保留分组、频道名称、`tvg-id`、`tvg-name`；支持 UTF-8、带 BOM 的 UTF-16 及常见 GBK / GB18030 中文文件。
- 左侧整体菜单栏：订阅源下拉（可切换历史订阅源）→ 订阅分组下拉 → 该分组下的频道列表；顶栏动态显示当前订阅源；订阅历史可一键清除。
- 频道搜索、点击频道切台、音量调节；视频画面底部中央嵌入半透明控制条，提供「播放」「暂停」「全屏 / 退出全屏」按钮：窗口模式下只有鼠标移到播放画面内才显示、移出立即隐藏；全屏时只保留视频画面，鼠标移动时显示控制条，静止 3 秒后自动隐藏。也支持 F11 进入全屏、Esc 退出全屏。
- 一个 XMLTV 节目单订阅，支持普通 XML 与 gzip 压缩内容（包括 `.xml.gz` 网址）；M3U 声明 `x-tvg-url` 等节目单网址且尚未设置订阅时自动读取。
- **无边框窗口 + 自定义顶栏**：顶栏右侧先是一段留白（按住可拖动窗口、双击最大化 / 还原、拖到屏幕顶部自动最大化），最右侧为三个圆角彩色按钮——黄色「最小化」、绿色「最大化 / 还原」、红色「关闭」；窗口四边可拖动缩放（最小 940×640）；最大化只铺满任务栏以上的工作区，不遮挡任务栏。
- 顶栏左上角是 **Sky 图标按钮**：图标为深蓝圆角方块 + 彩色立体「Sky」+ 右下角播放徽标（`AppIcon.xaml` 矢量资源，同时用于程序图标与桌面快捷方式）。点击后在图标下方弹出 **订阅中心** 气泡：
  - 上半部分「直播源订阅」：输入直播源网址或选择本地频道列表文件，也可用 **「打开本地视频」** 按钮选择电脑里的视频文件（可多选）直接播放，不影响当前订阅源；点击本地文件或本地视频时气泡会自动收起，避免遮挡文件选择框。
  - 下半部分「EPG 节目单订阅」：填写 XMLTV 订阅地址并保存更新，显示上次更新时间。
  - 点击气泡外、按 Esc、点关闭按钮或再点图标即可收起。
- 播放画面下方固定高度 40：只显示正在播出（绿色标签）与下一个节目（普通蓝色标签、加粗标题），内容放不下时从右向左横向滚动，能完整显示时不滚动，并带进度条；右侧为同高音量按钮，点击后在按钮上方弹出竖直滑块，点击轨道任意位置或按住滑块上下拖动即可调节音量。
- 底部状态栏在「正在播放：频道名」右侧实时显示当前视频的分辨率、帧率、码率与编码格式（例如「分辨率 1920×1080 · 帧率 25 fps · 码率 3.4 Mbps · 编码 H.264」），每 2 秒刷新；码率按实际接收数据量计算，直播流波动属正常现象。
- 节目单优先按照 `tvg-id` 匹配，其次使用 `tvg-name` 与频道名；兼容 CCTV1 / CCTV-1 综合等常见写法，区分 CCTV5 与 CCTV5+；重名歧义不会任意匹配。
- 节目卡片每 15 秒刷新，订阅每 6 小时更新；支持缓存，重开时恢复频道列表和音量。

## 下载即用（推荐）

到 GitHub 的 **Releases（发布）** 页面下载最新的 `老王播放器-v1.0.0-win-x64.zip`，解压后直接双击其中的 `老王播放器.exe` 即可运行，不需要安装 .NET 运行环境，也不需要另外安装 VLC。

- 压缩包是 **自包含** 的：里面已经带好 .NET 运行时和 VLC 播放内核（只保留 64 位版本），解压后的文件夹约 247 MB。
- 请把整个文件夹放在一起，不要只复制 `老王播放器.exe` 一个文件。
- 系统要求：Windows 10 / 11 64 位。

## 先看界面

双击 **`预览界面.cmd`**，不需要下载任何东西。

预览直接加载正式程序的 `MainWindow.xaml`、`Theme.xaml` 和 `AppIcon.xaml`，使用 Windows 自带的 WPF 展示。可以体验分组筛选、搜索、频道选择、音量按钮和订阅中心气泡。这里的频道和节目均为演示数据，预览本身不联网、不保存设置、不播放视频。

## 编译正式播放器

需要 **.NET 10 SDK，Windows x64**。只有运行环境（Runtime）不能编译。

官方下载页面：

https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0

安装后双击 **`编译并启动.cmd`**。脚本先运行频道解析与 EPG 核心检查，再恢复项目依赖、编译并启动。首次编译需要联网获取下面两个已采用的开源播放组件，不需要另外安装 VLC 播放器：

- `LibVLCSharp.WPF` 3.10.2
- `VideoLAN.LibVLC.Windows` 3.0.24

输出目录：`artifacts/player/`。下次可以直接打开里面的 `老王播放器.exe`。移动播放器时请复制整个目录，其中包含 VLC 所需的动态库与插件。

`artifacts/` 属于编译产物，不随源码提交（已写入 `.gitignore`），克隆仓库后编译会自动生成。

### 打包发布压缩包（给没有 .NET 环境的电脑用）

双击根目录的 **`生成发布压缩包.cmd`**，脚本会做核心检查 → 自包含编译 → 删掉 VLC 的 32 位和 ARM64 冗余组件 → 在 `artifacts/` 生成 `老王播放器-v{版本号}-win-x64.zip`（版本号写在根目录的 `VERSION` 文件里）。这个压缩包解压后直接双击 `老王播放器.exe` 就能用。

也可以手动执行等效命令：

```powershell
dotnet publish src/SkyPlayer.Desktop/SkyPlayer.Desktop.csproj -c Release -o artifacts/player --self-contained true -r win-x64
```

## 直播源格式

M3U 示例（以下网址仅为格式示例，不能观看）：

```m3u
#EXTM3U x-tvg-url="https://example.com/epg.xml.gz"
#EXTINF:-1 tvg-id="cctv1" tvg-name="CCTV1" group-title="央视频道",CCTV-1 综合
https://example.com/live/cctv1.m3u8
```

TXT 示例：

```text
央视频道,#genre#
CCTV1,https://example.com/live/cctv1.m3u8
CCTV2,https://example.com/live/cctv2.m3u8
卫视频道,#genre#
湖南卫视,https://example.com/live/hunan.m3u8
```

`.m3u8` 需为频道列表，单个视频的分片清单不是频道列表；部分播放器写入频道列表头部的 `#EXT-X-APTV-*` 自定义标签不会被误判为视频分片清单。

## 节目单使用

点击主界面左上角的「Sky」图标打开 **订阅中心**，在下方「EPG 节目单订阅」里填写你已有的 XMLTV 订阅地址，再点 **保存并更新**。再次打开订阅中心，可以修改网址或手动更新。

EPG 支持的内容结构：

```xml
<tv>
  <channel id="cctv1"><display-name>CCTV1</display-name></channel>
  <programme channel="cctv1" start="20261222190000 +0800" stop="20261222193000 +0800">
    <title>新闻联播</title>
    <desc>节目简介</desc>
  </programme>
  <programme channel="cctv1" start="20261222193000 +0800" stop="20261222200000 +0800">
    <title>焦点访谈</title>
  </programme>
</tv>
```

程序按 XMLTV 时间中的时区计算播出状态，并以电脑本地时间显示。没有时区的 XMLTV 时间按该格式约定使用 UTC。示例日期仅用于格式说明。

订阅成功但没有节目时，界面会区分“未匹配频道”“当前时段无数据”和“无后续节目”。订阅必须覆盖当前日期，并且频道标识或频道名称能够对应。

## 项目结构

```text
src/SkyPlayer.Core/        直播源解析、XMLTV 解析与当前/下一节目匹配（纯 .NET 库）
src/SkyPlayer.Desktop/     WPF 界面、VLC 播放、订阅下载与本地保存（正式程序）
tests/SkyPlayer.Checks/    无第三方测试依赖的核心检查（18 项）
tools/Preview-Ui.ps1       共用正式 XAML 的原生界面预览
tools/Build.ps1            检查、编译与启动
docs/                      界面预览图、验证记录、图标与按钮设计稿
编译并启动.cmd              一键检查 + 编译 + 启动正式程序
生成发布压缩包.cmd           一键生成自包含发布压缩包（给没有 .NET 的电脑用）
预览界面.cmd                一键打开界面预览
VERSION                    当前版本号（打包时用）
README.md                  项目说明
THIRD-PARTY-NOTICES.md     参考项目与第三方组件许可说明
```

`src/SkyPlayer.Desktop/` 内主要文件：

| 文件 | 说明 |
| --- | --- |
| `MainWindow.xaml` / `MainWindow.xaml.cs` | 主窗口布局（顶栏、频道栏、播放区、节目条、状态栏）与全部交互逻辑：播放、订阅中心气泡、无边框窗口按钮、全屏、本地视频 |
| `MainViewModel.cs` | 界面绑定用的数据模型（频道、分组、节目、音量、状态文字等） |
| `Theme.xaml` | 配色、字体与按钮 / 输入框 / 滑块的统一样式 |
| `AppIcon.xaml` | 矢量应用图标（`DrawingImage`，不依赖系统字体） |
| `Assets/app.ico` | 多尺寸程序图标（16～256 像素，用于 exe、任务栏与快捷方式） |
| `Services.cs` | 直播源与节目单下载、设置保存、播放列表解析入口 |
| `NativeTheme.cs` | 让系统标题栏 / 对话框使用深色模式的小工具 |
| `app.manifest` / `App.xaml` / `App.xaml.cs` | 程序清单与启动入口 |
| `SkyPlayer.Desktop.csproj` | 项目文件（.NET 10、WPF、x64、LibVLCSharp、VideoLAN.LibVLC.Windows） |

## 检查与测试

手动执行核心检查：

```powershell
dotnet run --project tests/SkyPlayer.Checks/SkyPlayer.Checks.csproj -c Release
```

共 18 项检查，覆盖频道列表解析、TXT / M3U / M3U8 格式判断、XMLTV 节目单解析、时区换算、当前 / 下一节目匹配与缓存逻辑。界面与真机操作验证过程见 `docs/验证记录.md`。

## 本地数据

保存位置：`%LOCALAPPDATA%\SkyPlayer\`。

- `settings.json`：频道、直播源位置、节目单订阅网址、音量等设置。
- `epg-cache.xml`：最近成功获取的节目单原始内容，内容也可能是 gzip。
- `player.log`：导入、订阅更新、播放分支及异常记录。

## 参考与许可

见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。界面布局参考 IPTVnator，播放能力来自 LibVLCSharp / LibVLC（LGPL-2.1）。
