using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 流程結構：如果 / 否則 / 結束如果、迴圈 / 結束迴圈 / 跳出迴圈
    // ------------------------------------------------------------------

    public class FlowInfo
    {
        public int[] ElseOf;    // 如果 → 它的「否則」（沒有 = -1）
        public int[] EndOf;     // 如果、否則 → 結束如果；迴圈 → 結束迴圈
        public int[] StartOf;   // 結束迴圈 → 迴圈；跳出迴圈 → 所在的（最內層）迴圈
    }

    public static class MacroFlow
    {
        // 檢查結構並建立跳轉表；有錯時傳回說明，沒錯傳回 ""
        public static string Analyze(IList<MacroEvent> ev, out FlowInfo f)
        {
            int n = ev.Count;
            f = new FlowInfo();
            f.ElseOf = Fill(n);
            f.EndOf = Fill(n);
            f.StartOf = Fill(n);
            Stack<int> st = new Stack<int>();

            for (int i = 0; i < n; i++)
            {
                EventType t = ev[i].Type;
                if (t == EventType.If || t == EventType.Loop)
                {
                    st.Push(i);
                }
                else if (t == EventType.Else)
                {
                    if (st.Count == 0 || ev[st.Peek()].Type != EventType.If)
                        return Err(i, L.T("「否則」前面沒有對應的「如果」。", "\"Else\" has no matching \"If\" before it."));
                    if (f.ElseOf[st.Peek()] >= 0)
                        return Err(i, L.T("同一個「如果」有兩個「否則」。", "One \"If\" has two \"Else\" lines."));
                    f.ElseOf[st.Peek()] = i;
                }
                else if (t == EventType.EndIf)
                {
                    if (st.Count == 0 || ev[st.Peek()].Type != EventType.If)
                        return Err(i, L.T("「結束如果」前面沒有對應的「如果」。", "\"End if\" has no matching \"If\" before it."));
                    int s = st.Pop();
                    f.EndOf[s] = i;
                    if (f.ElseOf[s] >= 0) f.EndOf[f.ElseOf[s]] = i;
                }
                else if (t == EventType.EndLoop)
                {
                    if (st.Count == 0 || ev[st.Peek()].Type != EventType.Loop)
                        return Err(i, L.T("「結束迴圈」前面沒有對應的「迴圈」。", "\"End loop\" has no matching \"Loop\" before it."));
                    int s = st.Pop();
                    f.EndOf[s] = i;
                    f.StartOf[i] = s;
                }
                else if (t == EventType.Break)
                {
                    int loop = -1;
                    foreach (int s in st)          // 由內往外
                    {
                        if (ev[s].Type == EventType.Loop) { loop = s; break; }
                    }
                    if (loop < 0) return Err(i, L.T("「跳出迴圈」不在任何迴圈裡面。", "\"Break loop\" is not inside a loop."));
                    f.StartOf[i] = loop;
                }
            }
            if (st.Count > 0)
            {
                int s = st.Peek();
                return Err(s, ev[s].Type == EventType.If
                    ? L.T("「如果」沒有對應的「結束如果」。", "\"If\" has no matching \"End if\".")
                    : L.T("「迴圈」沒有對應的「結束迴圈」。", "\"Loop\" has no matching \"End loop\"."));
            }
            return "";
        }

        // 清單縮排用；結構有錯也照樣算，不會出錯
        public static int[] Depths(IList<MacroEvent> ev)
        {
            int[] d = new int[ev.Count];
            int level = 0;
            for (int i = 0; i < ev.Count; i++)
            {
                EventType t = ev[i].Type;
                if (t == EventType.If || t == EventType.Loop)
                {
                    d[i] = level;
                    level++;
                }
                else if (t == EventType.Else)
                {
                    d[i] = Math.Max(level - 1, 0);
                }
                else if (t == EventType.EndIf || t == EventType.EndLoop)
                {
                    level = Math.Max(level - 1, 0);
                    d[i] = level;
                }
                else
                {
                    d[i] = level;
                }
            }
            return d;
        }

        static int[] Fill(int n)
        {
            int[] a = new int[n];
            for (int i = 0; i < n; i++) a[i] = -1;
            return a;
        }

        static string Err(int i, string msg)
        {
            return L.Fmt("第 {0} 個動作：{1}", "Action {0}: {1}", i + 1, msg);
        }
    }
}
