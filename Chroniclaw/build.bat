@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo ============================================
echo  Chroniclaw 史钳 · 编译
echo ============================================

where dotnet >nul 2>nul
if errorlevel 1 (
  echo.
  echo [X] 未找到 dotnet 命令。
  echo     请先安装 .NET SDK 8：
  echo     https://dotnet.microsoft.com/download/dotnet/8.0
  echo.
  pause
  exit /b 1
)

if not exist "..\..\worldbox_Data\StreamingAssets\mods\NeoModLoader.dll" (
  if not exist "..\..\Mods\NML\NeoModLoader.dll" (
    echo.
    echo [!] 未检测到 NeoModLoader.dll。
    echo     编译会因缺少 BasicMod 而失败，请先按 INSTALL.md 第 1 步安装 NML。
    echo.
    pause
    exit /b 1
  )
)

echo [1/2] 编译中...
dotnet build Chroniclaw.csproj -c Release -v minimal
if errorlevel 1 (
  echo.
  echo [X] 编译失败。把上面的报错整段发我。
  echo.
  pause
  exit /b 1
)

echo [2/2] 复制到 Mods\Chroniclaw ...
if not exist "..\..\Mods\Chroniclaw" mkdir "..\..\Mods\Chroniclaw"
copy /y "bin\Release\Chroniclaw.dll" "..\..\Mods\Chroniclaw\Chroniclaw.dll" >nul
copy /y "mod.json" "..\..\Mods\Chroniclaw\mod.json" >nul

echo.
echo [OK] 完成：%CD%\..\..\Mods\Chroniclaw\Chroniclaw.dll
echo      进游戏后按 F9 打开编年史窗口。
echo.
pause
