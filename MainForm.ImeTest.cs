using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 主視窗：測試輸入法切換
    // 不同的輸入法對「切成英數」的指令反應不一樣（注音、拼音、倉頡、日文…），
    // 這個工具對前景視窗依序試三種方法，每種維持 2 秒讓使用者看工作列上的輸入法指示，
    // 並把讀到的原始值寫進播放紀錄。
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        bool imeTesting;
        IntPtr imeTestSelf;     // 本程式的視窗（背景執行緒不能直接讀 Handle）

        void TestImeSwitch()
        {
            if (imeTesting || recording || playing) return;
            DialogResult ok = Ask(L.T(
                "按「確定」後有 5 秒鐘：\n\n1. 點一下要測試的視窗（例如記事本）\n2. 把輸入法切到中文模式\n\n接著程式會依序試三種切換方法，每種維持 2 秒：\n   第 1 種：換成英數模式\n   第 2 種：關閉輸入法\n   第 3 種：切換到英文鍵盤\n\n請看著工作列上的輸入法指示，記下哪幾種會變成「英」。\n每種試完都會切回原本的狀態，整個測試大約 15 秒。",
                "After you click OK you have 5 seconds to:\n\n1. Click the window to test (for example Notepad)\n2. Switch the IME to native (e.g. Chinese) mode\n\nThe program then tries three methods, 2 seconds each:\n   Method 1: switch to alphanumeric mode\n   Method 2: close the IME\n   Method 3: switch to the English keyboard\n\nWatch the IME indicator on the taskbar and note which methods turn it to English.\nEach method is undone afterwards. The whole test takes about 15 seconds."),
                MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (ok != DialogResult.OK) return;

            imeTesting = true;
            imeTestSelf = Handle;
            Thread t = new Thread(RunImeTest);
            t.IsBackground = true;
            t.Start();
        }

        void ImeTestStatus(string text)
        {
            Ui(delegate { SetStatus(text); });
        }

        void RunImeTest()
        {
            List<string> lines = new List<string>();
            try
            {
                for (int i = 5; i > 0; i--)
                {
                    ImeTestStatus(L.Fmt("輸入法測試：{0} 秒後開始，請點一下要測試的視窗並切到中文模式…",
                        "IME test: starting in {0} s. Click the window to test and switch to native mode…", i));
                    Thread.Sleep(1000);
                }

                KeyboardInfo k0 = KeyboardInfo.Read(null);
                IntPtr h = k0.Window;
                lines.Add(L.T("開始：", "Start: ") + k0.Describe() + "  HKL 0x" + k0.Layout.ToString("X8"));
                if (h == IntPtr.Zero || h == imeTestSelf)
                {
                    lines.Add(L.T("前景視窗是按鍵精靈自己，測試取消。", "The foreground window is Macro Recorder itself; test cancelled."));
                    return;
                }
                IntPtr focus = KeyboardInfo.FocusWindow(h);
                lines.Add(L.T("焦點控制項：", "Focused control: ") + (focus == IntPtr.Zero ? L.T("（找不到，改用主視窗）", "(none, using the main window)") : Native.GetClass(focus)));
                KeyboardInfo kt = KeyboardInfo.ReadWindow(h, false);
                if (kt != null)
                    lines.Add(L.T("主視窗本身（舊讀法，僅供比較）：", "Main window itself (old method, for comparison): ") + kt.Language + " " + kt.ImeText() + kt.RawText());

                // 第 1 種：換成英數模式
                ImeTestStatus(L.T("輸入法測試：第 1 種（換成英數模式）…", "IME test: method 1 (alphanumeric mode)…"));
                bool sent = KeyboardInfo.SetIme(h, -1, k0.Conversion & ~KeyboardInfo.CmodeNativeBits);
                lines.Add(ImeTestLine(L.T("第 1 種 換模式", "Method 1 mode"), sent, h, 2000));
                UndoImeTest(h, k0);
                lines.Add(ImeTestLine(L.T("　　切回", "   undo"), true, h, 800));

                // 第 2 種：關閉輸入法
                ImeTestStatus(L.T("輸入法測試：第 2 種（關閉輸入法）…", "IME test: method 2 (close the IME)…"));
                sent = KeyboardInfo.SetIme(h, 0, -1);
                lines.Add(ImeTestLine(L.T("第 2 種 關閉", "Method 2 close"), sent, h, 2000));
                UndoImeTest(h, k0);
                lines.Add(ImeTestLine(L.T("　　切回", "   undo"), true, h, 800));

                // 第 3 種：切換到英文鍵盤
                long en = KeyboardInfo.EnglishLayout();
                if (en == 0)
                    lines.Add(L.T("第 3 種 切換輸入語言：沒有安裝英文鍵盤，略過", "Method 3 language: no English keyboard installed, skipped"));
                else
                {
                    ImeTestStatus(L.T("輸入法測試：第 3 種（切換到英文鍵盤）…", "IME test: method 3 (English keyboard)…"));
                    sent = KeyboardInfo.SetLayout(h, en);
                    lines.Add(ImeTestLine(L.T("第 3 種 切換到 ", "Method 3 switch to ") + KeyboardInfo.LayoutName(en), sent, h, 2000));
                    UndoImeTest(h, k0);
                    lines.Add(ImeTestLine(L.T("　　切回", "   undo"), true, h, 800));
                }
            }
            catch (Exception ex)
            {
                lines.Add(L.T("測試出錯：", "Test error: ") + ex.Message);
            }
            finally
            {
                string text = string.Join("\n", lines.ToArray());
                playLog.Write(L.T("========== 輸入法測試 ==========\n", "========== IME test ==========\n") + text);
                playLog.Flush();
                Ui(delegate
                {
                    imeTesting = false;
                    SetStatus(L.T("輸入法測試完成，結果已寫進播放紀錄。", "IME test finished; the result is in the playback log."));
                    if (!Visible) ShowFromTray();
                    Activate();
                    Ask(L.T("輸入法測試結果（也已寫進播放紀錄；在這個視窗按 Ctrl+C 可以複製）：\n\n",
                            "IME test result (also written to the playback log; press Ctrl+C in this window to copy it):\n\n")
                        + text
                        + L.T("\n\n剛才哪幾種讓工作列的輸入法指示變成「英」？", "\n\nWhich methods turned the taskbar IME indicator to English?"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
            }
        }

        // 切回測試前的狀態：輸入語言被換掉就先切回來，等輸入法穩定後再設回模式（沒生效就再試）
        static void UndoImeTest(IntPtr h, KeyboardInfo k0)
        {
            KeyboardInfo now = KeyboardInfo.ReadWindow(h);
            if (now != null && now.Layout != k0.Layout)
            {
                KeyboardInfo.SetLayout(h, k0.Layout);
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(50);
                    now = KeyboardInfo.ReadWindow(h);
                    if (now == null || now.Layout == k0.Layout) break;
                }
                Thread.Sleep(300);
            }
            for (int i = 0; i < 5; i++)
            {
                now = KeyboardInfo.ReadWindow(h);
                if (now == null || (now.Layout == k0.Layout && now.Open == k0.Open && now.Conversion == k0.Conversion)) break;
                KeyboardInfo.SetIme(h, k0.Open ? 1 : 0, k0.Conversion);
                Thread.Sleep(100);
            }
        }

        // 等一下再讀，讓使用者看得到工作列的變化
        static string ImeTestLine(string step, bool sent, IntPtr h, int waitMs)
        {
            Thread.Sleep(waitMs);
            KeyboardInfo k = KeyboardInfo.ReadWindow(h);
            string r = k == null ? L.T("視窗已關閉", "window closed") : k.Language + " " + k.ImeText() + k.RawText();
            return step + L.T("：", ": ") + (sent ? "" : L.T("（送出失敗）", "(send failed) ")) + r;
        }
    }
}
