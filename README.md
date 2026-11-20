# 按鍵精靈 MacroRecorder

Windows 用的鍵盤與滑鼠巨集工具：錄製動作，之後重複播放。介面有中文與英文。
A keyboard and mouse macro recorder / player for Windows (WinForms). The UI is available in Traditional Chinese and English.

目前版本 / Current version: **v4.78**（完整更新紀錄在 [`Program.cs`](Program.cs) 檔頭 / the full changelog is at the top of `Program.cs`）

## 功能

- 錄製與播放滑鼠、鍵盤動作；以視窗為基準記錄座標，視窗移動後仍能點到對的位置
- 12 個巨集格，各自有重複次數、速度、延遲隨機、點擊偏移等設定；巨集存成文字檔 `.mcr`
- 流程控制：如果 / 否則、迴圈、跳出迴圈、計數、呼叫其他巨集、從 CSV 讀取資料
- 等待與判斷：顏色、找圖（可設相似度、範圍，支援文字模式）、視窗出現 / 關閉
- 執行程式、切換視窗（前景、最大化、位置大小、最小化）
- **播放時綁定前景視窗**：兩個視窗（包含 Sandboxie 裡的）可以共用同一個巨集，只要先點選要操作的視窗再播放
- 定時執行（每天、每週、只一次、每隔一段時間）、啟動時自動執行
- 暫停、中斷點、單步執行、動作清單搜尋、復原 / 重做
- 播放紀錄、自動備份與當機還原
- 可攜式：紀錄、備份、設定都放在程式資料夾，可放在隨身碟

## 熱鍵（可在「熱鍵設定」修改）

| 熱鍵 | 功能 |
|---|---|
| Ctrl+Shift+F9 | 開始 / 停止錄製 |
| Ctrl+Shift+F10 | 播放選取的巨集 |
| F11 | 停止（只在錄製、播放、倒數中攔截） |
| Ctrl+Alt+F1 ~ F12 | 播放第 1 ~ 12 格的巨集 |

第 12 格是「啟動巨集」：程式啟動後倒數 5 秒自動執行，啟動時按住 Shift 可略過。

## 建置

需要 Windows。

**方法一：.NET 11 SDK**

```bash
dotnet build MacroRecorder.csproj -c Release
```

**方法二：Windows 內建的 .NET Framework 編譯器（不用安裝任何東西）**

雙擊 `build.bat`，產生 `MacroRecorder.exe`。這個方法只支援 C# 5 語法，所以原始碼刻意維持 C# 5 寫法，兩種方法才都能編譯。

## 測試

雙擊 `run_tests.bat`：編譯並執行播放引擎的測試，中文與英文介面各跑一次。測試不會碰 `MacroRecorder.exe`。

## 安全注意事項

- **巨集檔等於可執行內容。** 「執行程式」動作可以執行任何程式、開啟任何檔案或網址。開啟含這個動作的 `.mcr` 時，程式會先列出它要執行什麼並詢問，請只載入你信任的檔案。
- **錄製會記下所有按鍵，包含密碼。** 巨集檔與自動備份（`recovery\` 資料夾）都是明文，不要錄製輸入密碼的過程，也不要把含密碼的巨集分享出去。
- 「延遲隨機」、「點擊偏移」、「滑鼠擬人移動」只是讓動作更自然。若用在線上遊戲或網站，請自行確認是否符合該服務的使用條款。

## 授權

[MIT License](LICENSE)
