@echo off
rem Build with the .NET Framework compiler that ships with Windows (no Visual Studio needed)
rem Compiles every .cs file in this folder into MacroRecorder.exe
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:app.ico /resource:app.ico,MacroRecorder.app.ico /out:MacroRecorder.exe *.cs
if errorlevel 1 (
  echo.
  echo BUILD FAILED
  pause
  exit /b 1
) else (
  echo.
  echo OK: MacroRecorder.exe
)
pause
