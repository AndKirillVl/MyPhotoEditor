@echo off
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /codepage:65001 /target:winexe /out:MyPhotoEditor.exe /resource:ComicRelief-Bold.ttf,font.ttf PhotoEditor.cs
if errorlevel 1 (pause & exit /b)
start "" /wait MyPhotoEditor.exe
echo Exit code: %errorlevel%
pause
