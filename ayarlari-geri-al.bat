@echo off
rem EngelAsici - tum sistem ayarlarini (proxy + DNS) geri alir
cd /d "%~dp0build"
echo EngelAsici ayarlari geri aliniyor...
EngelAsici-cli.exe --restore
echo.
pause
