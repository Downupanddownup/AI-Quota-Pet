using System;
using System.Drawing;

namespace AiQuotaPet.App
{
    public sealed class SizeValidationResult
    {
        public bool IsValid { get; set; }
        public int Value { get; set; }
        public string Reason { get; set; }
        public int MaxAllowed { get; set; }
    }

    public static class SizeDialogLogic
    {
        public const int MinSize = 240;
        public const int MaxSize = 1400;

        public static int RoundPercent(int value, double factor)
        {
            double v = value * factor;
            int r = (int)Math.Round(v, MidpointRounding.AwayFromZero);
            if (r < MinSize) r = MinSize;
            if (r > MaxSize) r = MaxSize;
            return r;
        }

        public static SizeValidationResult ValidateInput(string text, int maxAllowed)
        {
            if (maxAllowed < MinSize) maxAllowed = MinSize;
            int parsed;
            if (string.IsNullOrWhiteSpace(text))
                return new SizeValidationResult { IsValid = false, MaxAllowed = maxAllowed, Reason = "请输入整数尺寸（不能为空）" };
            if (!int.TryParse(text.Trim(), out parsed))
                return new SizeValidationResult { IsValid = false, MaxAllowed = maxAllowed, Reason = "请输入整数数字，不支持非数字内容" };
            if (parsed < MinSize || parsed > MaxSize)
                return new SizeValidationResult { IsValid = false, Value = parsed, MaxAllowed = maxAllowed, Reason = "尺寸需在 " + MinSize + "～" + MaxSize + " 之间" };
            if (parsed > maxAllowed)
                return new SizeValidationResult { IsValid = false, Value = parsed, MaxAllowed = maxAllowed, Reason = "当前屏幕与停靠规则最多完整显示约 " + maxAllowed + " px，可一键改为该值" };
            return new SizeValidationResult { IsValid = true, Value = parsed, MaxAllowed = maxAllowed, Reason = "" };
        }

        public static string FormatMenuCustomLabel(int sizePx)
        {
            return "自定义 · " + sizePx + " px";
        }

        public static bool IsPreset(int sizePx)
        {
            return sizePx == 340 || sizePx == 454 || sizePx == 624;
        }
    }
}
