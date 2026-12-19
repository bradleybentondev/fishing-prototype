@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
title Multiplayer Fishing
pushd "%~dp0" || exit /b 1

if not exist "scenes\slice\lake.tscn" (
    echo Multiplayer scene missing. Pull the latest main branch and retry.
    goto fail
)
if not exist "steam_api64.dll" (
    echo Steam library missing. See docs\steam-spike.md for the Windows setup.
    goto fail
)

set "TOOLS=%LOCALAPPDATA%\FishingTools"
if exist "%TOOLS%\dotnet\dotnet.exe" (
    set "DOTNET_ROOT=%TOOLS%\dotnet"
    set "PATH=%TOOLS%\dotnet;%PATH%"
)
echo Building Multiplayer Fishing with the .NET 10 SDK...
dotnet build "fishing-game.csproj" --configuration Debug --verbosity quiet
if errorlevel 1 (
    echo Build failed. Check the output above and make sure the .NET 10 SDK is installed.
    goto fail
)

rem Use a machine-local preference for portable Godot installations.
set "ENGINE=%GODOT4_MONO%"
set "CACHE=%TOOLS%\lake-godot.txt"
set "NAME=Godot_v4.8-stable_mono_win64"
if /i "%~1"=="--choose" goto choose
if not defined ENGINE if exist "%CACHE%" set /p "ENGINE="<"%CACHE%"
if defined ENGINE if exist "%ENGINE%" goto launch
for %%D in ("%TOOLS%" "%ProgramFiles%" "%ProgramFiles%\Godot" "%USERPROFILE%\Downloads" "%USERPROFILE%\Desktop" "%USERPROFILE%\Godot") do (
    if exist "%%~D\%NAME%\%NAME%.exe" (
        set "ENGINE=%%~D\%NAME%\%NAME%.exe"
        goto launch
    )
    if exist "%%~D\%NAME%.exe" (
        set "ENGINE=%%~D\%NAME%.exe"
        goto launch
    )
)
for %%F in (%NAME%.exe godot4-mono.exe godot-mono.exe) do if not "%%~$PATH:F"=="" (
    set "ENGINE=%%~$PATH:F"
    goto launch
)

:choose
echo Select the Godot 4.8 .NET executable once. Its location is saved on this PC.
powershell.exe -NoProfile -STA -Command "Add-Type -AssemblyName System.Windows.Forms; $p=New-Object System.Windows.Forms.OpenFileDialog; $p.Title='Select Godot 4.8 .NET (mono)'; $p.Filter='Godot .NET executable|*mono*.exe|Executable|*.exe'; if ($p.ShowDialog() -ne 'OK') { exit 1 }; [IO.Directory]::CreateDirectory($env:TOOLS) | Out-Null; [IO.File]::WriteAllText($env:CACHE,$p.FileName,[Text.UTF8Encoding]::new($false))"
if errorlevel 1 goto fail
set /p "ENGINE="<"%CACHE%"
if not exist "%ENGINE%" goto fail

:launch
if /i "%~1"=="--smoke" (
    "%ENGINE%" --headless --fixed-fps 60 --path . res://scenes/slice/lake.tscn -- --lake-smoke
    if errorlevel 1 goto fail
    goto done
)
echo Starting the lake. Make sure Steam is running and signed in.
start "" "%ENGINE%" --path . res://scenes/slice/lake.tscn
if errorlevel 1 goto fail
:done
popd
exit /b 0

:fail
echo To choose another Godot executable, run "%~nx0" --choose
popd
if /i not "%~1"=="--smoke" pause
exit /b 1
