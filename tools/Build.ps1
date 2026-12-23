param([switch]$Run, [switch]$Zip)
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
    # 自包含发布：把 .NET 运行时也打进程序目录，别人下载解压即可运行，不需要装 .NET。
    $selfContained = if ($Zip) { 'true' } else { 'false' }
    & dotnet publish $project -c Release -o $output --self-contained $selfContained -r win-x64
    if ($LASTEXITCODE -ne 0) { throw '编译失败，请查看上面的具体错误。' }
    if ($Zip) {
        # VLC 运行库只需要 64 位版本，删除附带打包的 32 位与 ARM64 版本，减小体积。
        foreach ($unused in @('win-x86', 'win-arm64')) {
            $dir = Join-Path $output ('libvlc\' + $unused)
            if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
        }
    }
    Write-Host ('编译完成：' + (Join-Path $output '老王播放器.exe'))
    if ($Zip) {
        $version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -First 1)
        if ([string]::IsNullOrWhiteSpace($version)) { $version = '1.0.0' }
        $zipName = ('老王播放器-v{0}-win-x64.zip' -f $version.Trim())
        $zipPath = Join-Path $root ('artifacts\' + $zipName)
        if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
        # 压缩包内直接是程序文件（解压后双击「老王播放器.exe」即可），不再多套一层文件夹。
        Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zipPath -CompressionLevel Optimal
        Write-Host ('发布压缩包：' + $zipPath)
    }
    if ($Run) { Start-Process (Join-Path $output '老王播放器.exe') }
} catch {
    Write-Host ('未完成：' + $_.Exception.Message) -ForegroundColor Red
    Read-Host '按回车键关闭窗口'
    exit 1
}
