@echo off
rem EngelAsici - yonetici olarak baslatir (DNS/DoH ve WinHTTP ayarlari icin gerekli)
cd /d "%~dp0build"
powershell -NoProfile -Command "Start-Process -FilePath '%~dp0build\EngelAsici.exe' -Verb RunAs"
