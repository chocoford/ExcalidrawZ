@echo off
setlocal DisableDelayedExpansion
set "releasePwsh=%~dp0.build\pwsh\pwsh.exe"
if exist "%releasePwsh%" goto launch
set "releasePwsh=%ProgramFiles%\PowerShell\7\pwsh.exe"
if exist "%releasePwsh%" goto launch
where /q pwsh.exe
if errorlevel 1 (
    echo PowerShell 7 is required by the ExcalidrawZ packaging tools.
    echo Install PowerShell 7 or place it in Windows\.build\pwsh, then reopen this launcher.
    pause
    exit /b 1
)
set "releasePwsh=pwsh.exe"

:launch
start "" "%releasePwsh%" -NoLogo -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "%~dp0scripts\Release-Window.ps1"
