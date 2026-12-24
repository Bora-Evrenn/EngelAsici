@echo off
rem EngelAsici - kendi kendini test eder (21 test)
cd /d "%~dp0build"
EngelAsici-cli.exe --selftest
echo.
pause
