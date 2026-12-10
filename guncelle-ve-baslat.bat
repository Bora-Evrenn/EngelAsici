@echo off
chcp 65001 >nul
title EngelAsici - Guncelle ve Baslat
cd /d "%~dp0"

echo EngelAsici guncelleniyor: eski surum kapatilacak, DNS/proxy geri alinacak,
echo ardindan YENI surum acilacak. Yonetici izni isteyebilir.
echo.

powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','%~dp0tools\guncelle.ps1'"
exit /b 0
