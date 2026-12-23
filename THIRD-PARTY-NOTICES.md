# 开源参考与第三方组件

## IPTVnator

项目：https://github.com/4gray/iptvnator

作者：4gray 及项目贡献者。源码许可：MIT。

本项目参考其播放页的界面布局（频道栏、播放区域、节目卡片）及导入流程设计，未复制其源代码、图标、品牌名称或截图资产。

参考页面：https://github.com/4gray/iptvnator/blob/master/docs/screenshots.md

## LibVLCSharp / LibVLCSharp.WPF

项目：https://github.com/videolan/libvlcsharp

官方仓库：https://code.videolan.org/videolan/LibVLCSharp

作者：VideoLAN、VideoLabs 及贡献者。许可：LGPL-2.1。

作为 NuGet 动态链接组件使用，参考其公开 WPF 示例及 API 文档。

许可与源码：https://github.com/videolan/libvlcsharp/tree/3.x

## LibVLC

项目：https://www.videolan.org/vlc/libvlc.html

Windows 组件：`VideoLAN.LibVLC.Windows`。

LibVLC 核心通常采用 LGPL-2.1 或更高版本；插件与第三方编解码器的许可可能不同，应以 NuGet 包内随附的实际许可为准。分发正式编译产物时，应一并保留组件许可、对应源码获取信息及动态库，按所使用组件的条款分发。

源码：https://code.videolan.org/videolan/vlc

## IPTV.txt2m3u.player

项目：https://github.com/ioptu/IPTV.txt2m3u.player

作者：ioptu 及贡献者。许可：GPL-3.0。

调研时查看了 `scripts/txt2m3u.js` 中对 TXT 格式的支持。此项目的 TXT 解析器为独立编写，仅实现通用的“频道名,地址”与“分组名,#genre#”数据格式，未复制、翻译或改编该项目源代码。
