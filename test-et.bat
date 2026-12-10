@echo off
rem EngelAsici - kendi kendini test eder (16 test)
cd /d "%~dp0build"
EngelAsici-cli.exe --selftest
echo.
pause
