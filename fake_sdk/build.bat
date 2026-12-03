@echo off
cd /d "%~dp0"
dotnet publish PCSDKUI.csproj -c Release -o bin
if errorlevel 1 (
  echo ビルドに失敗しました。.NET SDK 8 以降をインストールしてください。
  exit /b 1
)
echo ビルド完了: %~dp0bin\PCSDKUI.exe
