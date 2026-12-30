@echo off
rem Builds the ready-to-copy app into src\publish (SignPdf.exe + pdfium.dll).
dotnet publish "%~dp0SignPdf.csproj" -c Release -o "%~dp0publish"
pause
