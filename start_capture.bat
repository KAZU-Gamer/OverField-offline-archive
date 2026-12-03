@echo off
chcp 65001 >nul
cd /d "%~dp0"
title OverField Capture Proxy
python ofctl.py capture
python ofctl.py import-capture
pause
