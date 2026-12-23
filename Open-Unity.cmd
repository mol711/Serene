@echo off
setlocal EnableDelayedExpansion
for /f "tokens=2" %%V in ('findstr /b /c:"m_EditorVersion:" "%~dp0unity\ProjectSettings\ProjectVersion.txt"') do set "EDITOR_VERSION=%%V"
if not defined EDITOR_VERSION (
  echo ProjectVersion.txt is missing or invalid. Extract the whole ZIP first.
  pause
  exit /b 1
)
echo(!EDITOR_VERSION!| findstr /r "^[0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*[abfp][0-9][0-9]*$" >nul
if errorlevel 1 (
  echo ProjectVersion.txt contains an invalid editor version.
  pause
  exit /b 1
)
set "UNITY_EDITOR=%ProgramFiles%\Unity\Hub\Editor\!EDITOR_VERSION!\Editor\Unity.exe"
if not exist "!UNITY_EDITOR!" (
  echo Unity !EDITOR_VERSION! was not found at the standard installation location.
  echo Install that version through Unity Hub, then run this file again.
  echo If installed elsewhere: Unity Hub - Add project from disk - select the unity folder.
  pause
  exit /b 1
)
start "" "!UNITY_EDITOR!" -projectPath "%~dp0unity"
