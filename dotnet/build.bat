@echo off
rem Build OverFieldOffline.exe (single file, no .NET runtime required on the target PC)
rem Requirements: Go 1.21+ and .NET SDK 8+
setlocal
cd /d "%~dp0"

echo [1/2] fake login SDK (Go) ...
pushd fake_sdk_go
go build -trimpath -ldflags "-s -w -H windowsgui" -o PCSDKUI.exe . || goto :err
popd

echo [2/2] OverFieldOffline.exe (.NET) ...
dotnet publish OverFieldOffline\OverFieldOffline.csproj -c Release -o publish || goto :err

if not exist dist mkdir dist
copy /y publish\OverFieldOffline.exe dist\ >nul
copy /y ..\README_exe.md dist\README.md >nul
echo.
echo 完了: %~dp0dist\OverFieldOffline.exe
exit /b 0

:err
echo ビルドに失敗しました
exit /b 1
