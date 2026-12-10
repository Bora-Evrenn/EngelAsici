@echo off
rem EngelAsici - Discord'u proxy uzerinden baslatir
rem 1) Proxy calismiyorsa arka planda baslatir  2) Discord'u --proxy-server ile acar
cd /d "%~dp0build"

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$port=8899; $ok=$false; try { $c=New-Object Net.Sockets.TcpClient; $c.Connect('127.0.0.1',$port); $c.Close(); $ok=$true } catch {}; if (-not $ok) { Start-Process -FilePath '.\EngelAsici-cli.exe' -ArgumentList '--console','--port',$port,'--mode','record','--no-system-proxy' -WindowStyle Minimized; Start-Sleep -Seconds 3 }; & '.\EngelAsici-cli.exe' --discord --port $port"

echo.
pause
