@echo off
chcp 65001 >nul
cd /d "%~dp0"
title OverField Offline Server
python ofctl.py run
pause
