param([switch]$Run)
$ErrorActionPreference = 'Stop'
$root = if ($env:SKYPLAYER_ROOT) { $env:SKYPLAYER_ROOT } else { Split-Path $PSScriptRoot -Parent }
try {
    $sdkList = & dotnet --list-sdks
    if ($LASTEXITCODE -ne 0 -or !($sdkList | Where-Object { $_ -match '^10\.' })) {
        throw '请先安装 .NET 10 SDK（Windows x64）。下载地址：https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0'
    }
    & dotnet run --project (Join-Path $root 'tests\SkyPlayer.Checks\SkyPlayer.Checks.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw '直播源与节目单检查未通过，已停止编译。' }
    $project = Join-Path $root 'src\SkyPlayer.Desktop\SkyPlayer.Desktop.csproj'
    $output = Join-Path $root 'artifacts\player'
    & dotnet publish $project -c Release -o $output --self-contained false
    if ($LASTEXITCODE -ne 0) { throw '编译失败，请查看上面的具体错误。' }
    Write-Host ('编译完成：' + (Join-Path $output '老王播放器.exe'))
    if ($Run) { Start-Process (Join-Path $output '老王播放器.exe') }
} catch {
    Write-Host ('未完成：' + $_.Exception.Message) -ForegroundColor Red
    Read-Host '按回车键关闭窗口'
    exit 1
}
