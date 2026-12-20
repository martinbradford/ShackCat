@echo off
rem Builds and starts the Windows receive-audio client. Double-click to run.
title SCU-LAN101 client
cd /d "%~dp0.."
where dotnet >nul 2>nul
if errorlevel 1 (
    echo The .NET 10 SDK isn't installed. Get it from https://dotnet.microsoft.com/download/dotnet/10.0
    pause
    exit /b 1
)
echo Building the client. The first time can take a minute...
dotnet build host\src\ScuLan101.Client -c Release -v quiet --nologo
if errorlevel 1 (
    echo.
    echo The build failed. Please copy the messages above.
    pause
    exit /b 1
)
start "" "host\src\ScuLan101.Client\bin\Release\net10.0-windows\ScuLan101.Client.exe"
