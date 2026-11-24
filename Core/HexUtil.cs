using System.Globalization;
using System.Text;

namespace CanTool.Core;

/// <summary>十六进制解析与格式化。全部带校验，非法输入一律拒绝而不是静默截断。</summary>
internal static class HexUtil
{
    internal const uint MaxStandardId = 0x7FF;        // 11 位
    internal const uint MaxExtendedId = 0x1FFFFFFF;   // 29 位

    /// <summary>解析帧 ID。允许 "0x" 前缀、空格分隔。</summary>
    internal static bool TryParseId(string? text, bool extended, out uint id, out string error)
    {
        id = 0;
        error = string.Empty;

        var s = (text ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty);
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];

        if (s.Length == 0) { error = "帧 ID 不能为空"; return false; }
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
        {
            error = $"帧 ID「{text}」不是合法的十六进制数";
            return false;
        }

        uint max = extended ? MaxExtendedId : MaxStandardId;
        if (v > max)
        {
            // 越界直接拒绝。某些 ZLG 风格示例会把 0x80000000 或进 ID 表示扩展帧，
            // 那是错的：本驱动由 ExternFlag 承载扩展位，ID 必须是裸值。
            error = extended
                ? $"扩展帧 ID 最大 0x{MaxExtendedId:X}，当前 0x{v:X} 越界"
                : $"标准帧 ID 最大 0x{MaxStandardId:X}，当前 0x{v:X} 越界（若要发扩展帧请勾选「扩展帧」）";
            return false;
        }

        id = v;
        return true;
    }

    /// <summary>解析数据域。"01 02 03" / "010203" 均可。返回长度恒为 8 的数组。</summary>
    internal static bool TryParseData(string? text, int dlc, out byte[] data, out string error)
    {
        data = new byte[8];
        error = string.Empty;

        var raw = text ?? string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsWhiteSpace(c) || c == '-' || c == '_' || c == ',') continue;
            sb.Append(c);
        }
        var s = sb.ToString();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];

        if (s.Length % 2 != 0)
        {
            error = $"数据域「{raw}」的十六进制位数是奇数，无法按字节解析";
            return false;
        }

        int n = s.Length / 2;
        if (n > 8)
        {
            error = $"数据域最多 8 字节，当前写了 {n} 字节";
            return false;
        }
        if (n != dlc)
        {
            error = $"数据域写了 {n} 字节，但 DLC 填的是 {dlc}，两者必须一致";
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            if (!byte.TryParse(s.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out data[i]))
            {
                error = $"数据域第 {i + 1} 个字节「{s.Substring(i * 2, 2)}」不是合法的十六进制";
                return false;
            }
        }
        return true;
    }

    /// <summary>把字节数组格式化成 "01 02 03" 形式。</summary>
    internal static string Format(ReadOnlySpan<byte> data, int count)
    {
        if (count <= 0) return string.Empty;
        var sb = new StringBuilder(count * 3);
        for (int i = 0; i < count && i < data.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[i].ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>帧 ID 显示：标准帧 3 位、扩展帧 8 位，便于列对齐。</summary>
    internal static string FormatId(uint id, bool extended)
        => extended ? id.ToString("X8", CultureInfo.InvariantCulture)
                    : id.ToString("X3", CultureInfo.InvariantCulture);
}
