using System.Globalization;

namespace Dougong.Cli.Terminal;

/// <summary>
/// 轻量 ANSI SGR 样式辅助（24-bit 前景色与粗体/复位）。
/// 专供 <see cref="LiveRegion"/> 与 <see cref="LineEditor"/> 高频重绘使用，
/// 避免 100ms 刷新循环里反复实例化 Spectre 控制台。
/// </summary>
internal static class AnsiStyle
{
    public const string Reset = "\u001b[0m";
    public const string Bold = "\u001b[1m";

    /// <summary>把 <c>#RRGGBB</c> 转成 ANSI 24-bit 前景色序列。</summary>
    public static string Foreground(string hex, bool bold = false)
    {
        var text = hex.StartsWith('#') ? hex[1..] : hex;
        if (text.Length != 6
            || !int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return bold ? Bold : string.Empty;
        }

        var r = (value >> 16) & 0xFF;
        var g = (value >> 8) & 0xFF;
        var b = value & 0xFF;
        return bold ? $"\u001b[1;38;2;{r};{g};{b}m" : $"\u001b[38;2;{r};{g};{b}m";
    }

    /// <summary>用指定前景色包裹一段文本，末尾复位。</summary>
    public static string Paint(string text, string hex, bool bold = false)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var prefix = Foreground(hex, bold);
        return prefix.Length == 0 ? text : $"{prefix}{text}{Reset}";
    }
}
