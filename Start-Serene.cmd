@echo off
rem Starts the Serene Windows app from the development repository, without PowerShell.
rem   Start-Serene.cmd          build, then start
rem   Start-Serene.cmd dummy    start with dummy replies, no API key needed (SERENE_AGENT_DUMMY=1)
rem   Start-Serene.cmd nobuild  start the last build without building
rem This file is ASCII only on purpose. With chcp 65001, cmd misreads lines that contain
rem Japanese after running a program, and chcp clears the screen in Windows Terminal.
setlocal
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

echo Building Serene (the first build takes 1-2 minutes)...
dotnet build "%PROJECT%" -c Debug -nologo -v q
if errorlevel 1 goto :build_failed

:launch
if not exist "%APP_EXE%" goto :no_app

rem Use the built 3D player (Unity Windows build) for the "3D" button when it exists.
if not defined SERENE_RENDERER_EXE if exist "%RENDERER_EXE%" set "SERENE_RENDERER_EXE=%RENDERER_EXE%"
if defined SERENE_RENDERER_EXE echo 3D: "%SERENE_RENDERER_EXE%"
if not defined SERENE_RENDERER_EXE echo 3D: artifacts\renderer\Serene.exe not found. Choose the file with the 3D button, or use Play in the Unity Editor.
if defined SERENE_AGENT_DUMMY echo Chat: dummy reply mode (SERENE_AGENT_DUMMY=1)

start "" "%APP_EXE%"
echo Serene started. You can close this window.
echo If you cannot see the Serene window, click Serene on the taskbar.
goto :finish

:bad_arg
echo [ERROR] Unknown option: %~1
echo Available options: dummy, nobuild
set "EXIT_CODE=1"
goto :finish

:no_project
echo [ERROR] desktop\Serene.App\Serene.App.csproj was not found.
echo Run this file from the top folder of the Serene repository.
set "EXIT_CODE=1"
goto :finish

:already_running
echo [ERROR] Serene is already running. It cannot be started twice.
echo Use the open Serene, or close it and run this file again.
set "EXIT_CODE=1"
goto :finish

:no_dotnet
echo [ERROR] The .NET SDK (dotnet) was not found.
echo Install the .NET 10 SDK, then run this file again:
echo   https://dotnet.microsoft.com/download
if exist "%APP_EXE%" echo To start the last build without building: Start-Serene.cmd nobuild
set "EXIT_CODE=1"
goto :finish

:build_failed
echo [ERROR] The build failed. See the errors above.
echo If Serene is still running, close it and run this file again.
set "EXIT_CODE=1"
goto :finish

:no_app
echo [ERROR] The app was not found: %APP_EXE%
echo Run this file without nobuild to build it first.
set "EXIT_CODE=1"
goto :finish

:finish
if not "%EXIT_CODE%"=="0" (
    echo.
    pause
)
exit /b %EXIT_CODE%
