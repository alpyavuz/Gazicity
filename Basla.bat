@echo off
chcp 65001 >nul
title Kooperatif Aidat Takip Sunucusu
cd /d "%~dp0"
echo ================================================
echo   Kooperatif Aidat Takip Sistemi baslatiliyor...
echo ================================================
echo.
echo   Tarayicida acmak icin:  http://localhost:5080
echo   Varsayilan giris:       admin / admin
echo.
echo   Sunucuyu durdurmak icin bu pencereyi kapatin
echo   veya Ctrl+C tuslayin.
echo ================================================
echo.
start "" http://localhost:5080
dotnet run -c Release
pause
