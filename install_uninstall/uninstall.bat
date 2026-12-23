@echo off
setlocal

set "DEST=%APPDATA%\snow_window"

rem Nothing installed: just close
if not exist "%DEST%" exit /b 0

rem Close the program
taskkill /F /IM SnowOverlay.exe >nul 2>&1
timeout /t 1 /nobreak >nul

rem Delete the program folder
rmdir /S /Q "%DEST%"

rem Delete the desktop shortcut
powershell -NoProfile -Command "$l=Join-Path ([Environment]::GetFolderPath('Desktop')) 'Snow in your Windows.lnk'; if (Test-Path -LiteralPath $l) { Remove-Item -LiteralPath $l }"

if exist "%DEST%" (
    echo Could not delete the folder: "%DEST%"
    pause
    exit /b 1
)
exit /b 0
