@echo off
:: ----------------------------------------------------------
:: Restart this script under the UTF-8 code page (65001) so the
:: whole file is read as UTF-8 from the first byte. cmd reads a
:: batch file while it runs; switching the code page halfway
:: makes it lose its place on PCs whose "language for
:: non-Unicode programs" is Chinese (936 / 950).
:: Keep this block ASCII only.
:: ----------------------------------------------------------
if "%~1"=="--utf8" goto :Utf8Start
setlocal
set "MR_OLDCP="
for /f "tokens=2 delims=:" %%A in ('chcp') do set "MR_OLDCP=%%A"
if defined MR_OLDCP set "MR_OLDCP=%MR_OLDCP: =%"
if defined MR_OLDCP set "MR_OLDCP=%MR_OLDCP:.=%"
chcp 65001 >nul
cmd /c ""%~f0" --utf8"
set "MR_RC=%errorlevel%"
if defined MR_OLDCP chcp %MR_OLDCP% >nul
exit /b %MR_RC%

:Utf8Start
setlocal EnableExtensions

:: ==========================================================
::  專案備份腳本 (7-Zip)
::  使用方式: 放在專案根目錄,雙擊執行即可
::  檔名: 專案名稱_日期_時間_v版本號_[備註].7z
::  (版本號後面一定加底線,免得 v4.2.7z 的 7 看起來像版本號)
:: ==========================================================


:: ==========================================================
::  設定區 (平常只需要改這裡)
:: ==========================================================

:: 7-Zip 執行檔路徑
set "SEVEN_ZIP=C:\Program Files\7-Zip\7z.exe"

:: 備份檔存放的子目錄
set "ARCHIVE_DIR=archive"

:: 壓縮等級 (0~9)
set "LEVEL=9"

:: 要排除的資料夾 (以空白分隔)
:: log、recovery 是程式執行時產生的播放紀錄與自動備份，不用備份
set "EXCLUDE_DIRS=%ARCHIVE_DIR% log recovery"

:: 要排除的檔案 (以空白分隔,可用萬用字元)
set "EXCLUDE_FILES=*.zip *.7z"

:: 版本號從這個檔案裡的  const string Version = "x.y";  讀取
:: (找不到時會請你手動輸入)
set "VERSION_FILE=Program.cs"


:: ==========================================================
::  主流程
:: ==========================================================

call :Init
call :CheckEnv    || goto :Finish
call :ReadVersion
call :AskNote
call :BuildOutputName
call :PrepareDir
call :BuildExcludeArgs
call :ShowSummary
call :RunBackup

:Finish
set "MR_ERR=%errorlevel%"
echo ========================================
pause
exit /b %MR_ERR%


:: ==========================================================
::  副程式
:: ==========================================================

:: ---------- 初始化: 工作目錄、專案名稱、時間 ----------
:Init
cd /d "%~dp0"

for %%I in ("%~dp0.") do set "PROJECT_NAME=%%~nxI"

for /f %%I in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd_HHmmss"') do set "DATETIME_STR=%%I"

set "EXCLUDE_ARGS="
exit /b 0


:: ---------- 檢查 7-Zip 是否存在 ----------
:CheckEnv
if exist "%SEVEN_ZIP%" exit /b 0

echo ❌ 錯誤: 找不到 7-Zip 執行檔!
echo 💡 請確認路徑是否正確: %SEVEN_ZIP%
exit /b 1


:: ---------- 讀取版本號 ----------
:: 用雙引號切開  public const string Version = "4.2";  取第 2 段 = 4.2
:ReadVersion
set "VERSION="
if exist "%VERSION_FILE%" (
    for /f tokens^=2^ delims^=^" %%V in ('findstr /c:"const string Version" "%VERSION_FILE%"') do set "VERSION=%%V"
)
if defined VERSION exit /b 0

echo ⚠ 在 %VERSION_FILE% 裡找不到版本號
set /p "VERSION=請輸入版本號 (可留空,直接按 Enter): "
exit /b 0


:: ---------- 備註 (可留空) ----------
:AskNote
set "NOTE="
set /p "NOTE=備註 (可留空,直接按 Enter): "
:: 這些字元會讓後面的指令解讀錯誤
if not defined NOTE exit /b 0
set "NOTE=%NOTE: =_%"
set "NOTE=%NOTE:&=_%"
set "NOTE=%NOTE:(=_%"
set "NOTE=%NOTE:)=_%"
set "NOTE=%NOTE:|=_%"
set "NOTE=%NOTE:/=_%"
set "NOTE=%NOTE:\=_%"
exit /b 0


:: ---------- 組合輸出檔名 ----------
:BuildOutputName
set "OUTPUT_NAME=%PROJECT_NAME%_%DATETIME_STR%"
if defined VERSION set "OUTPUT_NAME=%OUTPUT_NAME%_v%VERSION%_"
if not defined NOTE goto :NameDone
if defined VERSION (set "OUTPUT_NAME=%OUTPUT_NAME%%NOTE%") else (set "OUTPUT_NAME=%OUTPUT_NAME%_%NOTE%")
:NameDone
set "OUTPUT_FILE=%ARCHIVE_DIR%\%OUTPUT_NAME%.7z"
exit /b 0


:: ---------- 建立備份資料夾 ----------
:PrepareDir
if exist "%ARCHIVE_DIR%" exit /b 0

echo 📁 建立備份資料夾: %ARCHIVE_DIR%
mkdir "%ARCHIVE_DIR%"
exit /b 0


:: ---------- 組合排除參數 ----------
:BuildExcludeArgs
for %%D in (%EXCLUDE_DIRS%)  do call :AddExclude -xr %%D
:: 不能直接 for %%F in (*.zip)：cmd 會先展開成目前資料夾裡的檔名，子資料夾裡的壓縮檔就排除不到
:: 所以用 for /f 一個一個切下來（它不展開萬用字元）
set "REST=%EXCLUDE_FILES%"
:NextExclude
if not defined REST exit /b 0
for /f "tokens=1*" %%A in ("%REST%") do (
    call :AddExclude -xr %%A
    set "REST=%%B"
)
goto :NextExclude

:AddExclude
set "EXCLUDE_ARGS=%EXCLUDE_ARGS% %1!%2"
exit /b 0


:: ---------- 顯示備份資訊 ----------
:ShowSummary
echo ========================================
echo 📦 準備備份專案: %PROJECT_NAME%
if defined VERSION (echo 🏷  版本: v%VERSION%) else (echo 🏷  版本: ^(未指定^))
echo 🕒 備份時間: %DATETIME_STR%
echo 🎯 儲存位置: .\%OUTPUT_FILE%
echo 🚫 忽略清單: %EXCLUDE_DIRS% %EXCLUDE_FILES%
echo ========================================
echo.
exit /b 0


:: ---------- 執行打包 ----------
:RunBackup
echo 🚀 開始打包,請稍候...
"%SEVEN_ZIP%" a -t7z -mx=%LEVEL% "%OUTPUT_FILE%" ".\*" %EXCLUDE_ARGS%

if errorlevel 1 (
    echo.
    echo ❌ 備份失敗,請檢查錯誤訊息。
    exit /b 1
)

echo.
echo ✅ 備份成功!
echo 📂 檔案位置: %OUTPUT_FILE%
exit /b 0
