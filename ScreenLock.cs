using System;
using System.Runtime.InteropServices;
using System.Text;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 螢幕鎖定偵測：鎖定（Win+L、自動鎖定）、系統管理員確認視窗（UAC）、Ctrl+Alt+Del 畫面、
    // 遠端桌面中斷連線時，按鍵和滑鼠都送不到程式，截圖也是黑的
    // 做法：打開「目前接收輸入的桌面」，打不開或不是一般桌面（Default）就是被擋住了
    // ------------------------------------------------------------------

    internal static class ScreenLock
    {
        const uint DESKTOP_READOBJECTS = 0x0001;
        const int UOI_NAME = 2;

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetUserObjectInformation(IntPtr hObj, int nIndex, StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        static extern bool WTSQuerySessionInformationW(IntPtr hServer, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll")]
        static extern void WTSFreeMemory(IntPtr memory);

        // 傳回 "" 表示可以正常播放；否則傳回原因（給使用者看的）
        public static string Reason()
        {
            IntPtr d = IntPtr.Zero;
            try
            {
                d = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
                if (d == IntPtr.Zero) return SessionReason();
                StringBuilder sb = new StringBuilder(256);
                int need;
                if (GetUserObjectInformation(d, UOI_NAME, sb, sb.Capacity * 2, out need))
                {
                    string name = sb.ToString();
                    if (name != "" && !string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase))
                        return L.Fmt("目前的畫面是「{0}」桌面，不是一般桌面", "the current desktop is \"{0}\", not the normal desktop", name);
                }
                return "";
            }
            catch
            {
                return "";     // 舊系統沒有這些函式：當作沒有鎖定，照常播放
            }
            finally
            {
                if (d != IntPtr.Zero) CloseDesktop(d);
            }
        }

        // 打不開輸入桌面時，用工作階段的狀態分辨是哪一種
        static string SessionReason()
        {
            int state, flags;
            if (Session(out state, out flags))
            {
                if (state == 4) return L.T("遠端桌面已中斷連線（或切換到其他使用者）", "the remote desktop session is disconnected (or another user is signed in)");
                if (flags == 0) return L.T("螢幕已鎖定", "the screen is locked");
            }
            return L.T("目前是安全畫面（例如系統管理員確認視窗 UAC、Ctrl+Alt+Del 畫面）或螢幕已鎖定",
                "a secure screen is showing (such as a UAC prompt or the Ctrl+Alt+Del screen), or the screen is locked");
        }

        // state：0 = 使用中、4 = 中斷連線；flags：0 = 鎖定、1 = 沒鎖定、-1 = 不知道
        static bool Session(out int state, out int flags)
        {
            state = -1;
            flags = -1;
            IntPtr buf;
            int bytes;
            if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 25 /* WTSSessionInfoEx */, out buf, out bytes) || buf == IntPtr.Zero)
                return false;
            try
            {
                if (bytes < 20 || Marshal.ReadInt32(buf, 0) != 1) return false;
                // WTSINFOEXW：Level（4）+ 對齊（4），接著 SessionId、SessionState、SessionFlags
                state = Marshal.ReadInt32(buf, 12);
                flags = Marshal.ReadInt32(buf, 16);
                // Windows 7 的鎖定旗標剛好相反（微軟文件註明的錯誤）
                Version v = Environment.OSVersion.Version;
                if (v.Major == 6 && v.Minor == 1 && flags >= 0) flags = 1 - flags;
                return true;
            }
            finally
            {
                WTSFreeMemory(buf);
            }
        }
    }
}
