@echo off
setlocal

rem SnowOverlay.exe is next to this bat or one folder above it
set "SRC=%~dp0."
if not exist "%SRC%\SnowOverlay.exe" set "SRC=%~dp0.."
if not exist "%SRC%\SnowOverlay.exe" (
    echo SnowOverlay.exe not found.
    goto fail
)

set "DEST=%APPDATA%\snow_window"
set "EXE=%DEST%\SnowOverlay.exe"

rem Close the program if it is running
taskkill /F /IM SnowOverlay.exe >nul 2>&1
timeout /t 1 /nobreak >nul

if not exist "%DEST%" mkdir "%DEST%"

rem Copy all files except bat files
for %%F in ("%SRC%\*") do if /I not "%%~xF"==".bat" copy /Y "%%F" "%DEST%\" >nul

if not exist "%EXE%" goto fail

rem Icon: snowflake.ico if present, otherwise the program's own icon
set "ICON=%DEST%\snowflake.ico"
if not exist "%ICON%" set "ICON=%EXE%"

rem Desktop shortcut
powershell -NoProfile -Command "$d=[Environment]::GetFolderPath('Desktop'); $s=(New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $d 'Snow in your Windows.lnk')); $s.TargetPath=$env:EXE; $s.WorkingDirectory=$env:DEST; $s.IconLocation=$env:ICON+',0'; $s.Save()"
if errorlevel 1 goto fail

rem Start the program
start "" /D "%DEST%" "%EXE%"
exit /b 0

:fail
echo.
echo Installation failed.
pause
exit /b 1
