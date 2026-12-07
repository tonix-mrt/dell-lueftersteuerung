@echo off
rem Baut DellLuefter.exe (benoetigt .NET 8 SDK). Ergebnis: release\DellLuefter.exe
cd /d "%~dp0"
dotnet publish DellLuefter.csproj -c Release -o release
pause
