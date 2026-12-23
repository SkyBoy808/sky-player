@echo off
set "SKYPLAYER_ROOT=%~dp0"
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -Command "& ([scriptblock]::Create([IO.File]::ReadAllText((Join-Path $env:SKYPLAYER_ROOT 'tools\Preview-Ui.ps1'),[Text.Encoding]::UTF8)))"
if errorlevel 1 pause
