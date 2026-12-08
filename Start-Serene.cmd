@echo off
rem Serene 本体（Windows アプリ）を開発用リポジトリから起動する。PowerShell は使わない。
rem   Start-Serene.cmd          ビルドしてから起動する
rem   Start-Serene.cmd dummy    API キーなしのダミー返答で起動する（SERENE_AGENT_DUMMY=1）
rem   Start-Serene.cmd nobuild  ビルドせず、前回ビルドした本体をそのまま起動する
setlocal
set "ORIG_CP="
for /f "tokens=2 delims=:" %%a in ('chcp') do set "ORIG_CP=%%a"
set "ORIG_CP=%ORIG_CP: =%"
chcp 65001 >nul
cd /d "%~dp0"
set "EXIT_CODE=0"
set "PROJECT=%~dp0desktop\Serene.App\Serene.App.csproj"
set "APP_EXE=%~dp0desktop\Serene.App\bin\Debug\net10.0-windows\Serene.App.exe"
set "RENDERER_EXE=%~dp0artifacts\renderer\Serene.exe"
set "BUILD=1"

:parse_args
if "%~1"=="" goto :args_done
if /i "%~1"=="dummy" (
    set "SERENE_AGENT_DUMMY=1"
) else if /i "%~1"=="nobuild" (
    set "BUILD=0"
) else (
    goto :bad_arg
)
shift
goto :parse_args
:args_done

if not exist "%PROJECT%" goto :no_project

tasklist /fi "imagename eq Serene.App.exe" 2>nul | find /i "Serene.App.exe" >nul
if not errorlevel 1 goto :already_running

if "%BUILD%"=="0" goto :launch

where dotnet >nul 2>&1
if errorlevel 1 goto :no_dotnet

echo Serene 本体をビルドしています（初回は 1〜2 分かかります）...
dotnet build "%PROJECT%" -c Debug -nologo -v q
if errorlevel 1 goto :build_failed

:launch
if not exist "%APP_EXE%" goto :no_app

rem ビルド済みの 3D（Unity の Windows ビルド）があれば「3Dを起動」で自動的に使う。
if not defined SERENE_RENDERER_EXE if exist "%RENDERER_EXE%" set "SERENE_RENDERER_EXE=%RENDERER_EXE%"
if defined SERENE_RENDERER_EXE echo 3D: "%SERENE_RENDERER_EXE%"
if not defined SERENE_RENDERER_EXE echo 3D: artifacts\renderer\Serene.exe がありません。「3Dを起動」でファイルを選ぶか、Unity Editor の Play を使ってください。
if defined SERENE_AGENT_DUMMY echo 会話: ダミー返答モード（SERENE_AGENT_DUMMY=1）
if not defined SERENE_AGENT_DUMMY if not defined SERENE_GEMINI_API_KEY echo 会話: SERENE_GEMINI_API_KEY が未設定です。3D と家具編集は使えますが、会話は auth_failed になります。

start "" "%APP_EXE%"
echo Serene を起動しました。このウィンドウは閉じてかまいません。
goto :finish

:bad_arg
echo [ERROR] 知らないオプションです: %~1
echo 使えるのは dummy と nobuild です。
set "EXIT_CODE=1"
goto :finish

:no_project
echo [ERROR] desktop\Serene.App\Serene.App.csproj が見つかりません。
echo このファイルは Serene リポジトリの一番上のフォルダーに置いたまま実行してください。
set "EXIT_CODE=1"
goto :finish

:already_running
echo [ERROR] Serene 本体はすでに起動しています。二重起動はできません。
echo 開いている Serene を使うか、閉じてからもう一度実行してください。
set "EXIT_CODE=1"
goto :finish

:no_dotnet
echo [ERROR] .NET SDK（dotnet）が見つかりません。
echo .NET 10 SDK を入れてから、もう一度実行してください:
echo   https://dotnet.microsoft.com/download
if exist "%APP_EXE%" echo 前回ビルドした本体で起動するだけなら: Start-Serene.cmd nobuild
set "EXIT_CODE=1"
goto :finish

:build_failed
echo [ERROR] ビルドに失敗しました。上のエラーを確認してください。
echo Serene 本体がまだ起動している場合は、閉じてからもう一度実行してください。
set "EXIT_CODE=1"
goto :finish

:no_app
echo [ERROR] 本体の実行ファイルがありません: %APP_EXE%
echo nobuild を付けずに実行して、先にビルドしてください。
set "EXIT_CODE=1"
goto :finish

:finish
if not "%EXIT_CODE%"=="0" (
    echo.
    pause
)
if defined ORIG_CP chcp %ORIG_CP% >nul
exit /b %EXIT_CODE%
