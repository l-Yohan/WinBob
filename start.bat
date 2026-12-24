@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo 正在启动 WinBob 本地翻译服务 (http://127.0.0.1:3890) ...
start "" http://127.0.0.1:3890
node server.js
pause
