@echo off
rem EngelAsici - GENEL MOD (yonetici): DNS yonlendirme + seffaf tunel
rem Tum uygulamalar (Discord, oyunlar, magaza uygulamalari) proxy ayari olmadan tunellenir.
cd /d "%~dp0build"

powershell -NoProfile -Command "Start-Process -FilePath '%~dp0build\EngelAsici.exe' -Verb RunAs -ArgumentList '--gui'"
