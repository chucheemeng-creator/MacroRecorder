// 多選時一次調整延遲：固定值、按比例、加減、上限、下限

using System;

namespace MacroRecorder
{
    internal static class DelayEdit
    {
        public const int Set = 0;        // 全部改成 value 毫秒
        public const int Scale = 1;      // 乘上 value %
        public const int Add = 2;        // 加 value 毫秒（負數 = 減少）
        public const int AtMost = 3;     // 超過 value 的改成 value
        public const int AtLeast = 4;    // 不到 value 的改成 value

        public const int Max = 3600000;  // 和其他延遲欄位一樣

        public static int Apply(int delay, int mode, int value)
        {
            long r = delay;
            if (mode == Set) r = value;
            else if (mode == Scale) r = (long)Math.Round(delay * (double)value / 100, MidpointRounding.AwayFromZero);
            else if (mode == Add) r = (long)delay + value;
            else if (mode == AtMost) r = Math.Min(delay, value);
            else if (mode == AtLeast) r = Math.Max(delay, value);
            return (int)Math.Max(0, Math.Min(Max, r));
        }
    }
}
