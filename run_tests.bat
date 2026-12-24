@echo off
rem Build and run the playback engine tests (does not touch MacroRecorder.exe)
cd /d "%~dp0"
chcp 65001 >nul
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /target:exe /codepage:65001 /main:MacroRecorderTests.TestMain /out:tests\EngineTests.exe *.cs tests\EngineTests.cs
if errorlevel 1 (
  echo.
  echo BUILD FAILED
  pause
  exit /b 1
)
tests\EngineTests.exe
set ZH=%errorlevel%
echo.
rem Run again with the English UI (checks English strings and singular / plural)
tests\EngineTests.exe en
set EN=%errorlevel%
echo.
if not "%ZH%%EN%"=="00" (
  echo SOME TESTS FAILED
) else (
  echo ALL TESTS PASSED
)
pause
if not "%ZH%%EN%"=="00" exit /b 1
