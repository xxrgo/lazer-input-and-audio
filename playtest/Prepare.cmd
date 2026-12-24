@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "source=%LOCALAPPDATA%\osulazer\current"
if not "%~1"=="" set "source=%~f1"

if not exist "InputAudio.exe" goto location
if not exist "dependencies.txt" goto location
if exist "osu!.exe" goto location
if exist "osu!.deps.json" goto location
if exist "framework.ini" goto location
if exist "storage.ini" goto location
if exist "game.ini" goto location
if exist "client.realm" goto location
if not exist "%source%\osu!.deps.json" goto missing
"%SystemRoot%\System32\findstr.exe" /L /C:"runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.16" "%source%\osu!.deps.json" >nul || goto version
"%SystemRoot%\System32\findstr.exe" /L /C:"ppy.osu.Game.Resources/2026.1222.0" "%source%\osu!.deps.json" >nul || goto version
"%SystemRoot%\System32\findstr.exe" /L /C:"ppy.osu.Framework/2026.1222.0" "%source%\osu!.deps.json" >nul || goto version

rem Check every file before copying anything. Never overwrite an existing file.
for /f "usebackq delims=" %%F in ("dependencies.txt") do (
    if not exist "%source%\%%F" (
        echo Missing %%F in the installed game.
        goto version
    )
)

echo Copying the game libraries into this folder...
for /f "usebackq delims=" %%F in ("dependencies.txt") do (
    if not exist "%%~dpF" (
        mkdir "%%~dpF" || goto failed
    )
    if not exist "%%F" (
        copy /b /v "%source%\%%F" "%%F" >nul || goto failed
    )
)
echo Ready. Close lazer and run InputAudio.exe.
popd
pause
exit /b 0

:location
echo Extract the entire ZIP into a new folder outside your game installation and data.
goto error
:missing
echo Couldn't find lazer. Drag the folder containing osu!.exe onto Prepare.cmd.
goto error
:version
echo This build needs the Windows x64 version of lazer 2026.1223.1.
goto error
:failed
echo Copy failed. Extract to a fresh writable folder and try again.
:error
popd
pause
exit /b 1
