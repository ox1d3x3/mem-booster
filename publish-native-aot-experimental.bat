@echo off
setlocal
cd /d "%~dp0"

echo EXPERIMENTAL: compiles Mem-Booster to native code for a faster start and less memory.
echo Needs Visual Studio 2022 with "Desktop development with C++".
echo If the result misbehaves, use clean-publish-win-x64.bat instead.
echo.
dotnet publish "src\MemBooster\MemBooster.csproj" -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:MbNativeAot=true -o "publish-native-aot"
if errorlevel 1 (
  echo.
  echo The native build failed. The normal build is not affected.
  pause
  exit /b 1
)

echo.
echo Output folder: publish-native-aot
echo Keep all the files in that folder together.
pause
