namespace CanTool.Native;

/// <summary>一组 SJA1000 波特率定时器参数。</summary>
internal readonly record struct BaudRate(string Name, byte T0, byte T1)
{
    public override string ToString() => Name;
}

// 来自《4.接口函数库（二次开发库）使用说明书.pdf》2.1.4 节。各档采样点由对应的位时序计算。
//
// 注意 40K/80K/200K/400K/666K 与 33.33K/66.66K/83.33K 来自扩展表，
// 它们不遵循 T0 的 0x00/0x01/0x03/0x04/0x09/0x18 递增规律 —— 这是正常的，不是抄错。
// 若某个值 VCI_InitCAN 返回 0，说明固件可能不支持该档位。
//
// 适配器使用高速 CAN 收发器，不支持 10K 以下波特率。

internal static class BaudRateTable
{
    internal static readonly BaudRate[] All =
    [
        new("1000K",  0x00, 0x14),
        new("800K",   0x00, 0x16),
        new("666K",   0x80, 0xB6),
        new("500K",   0x00, 0x1C),
        new("400K",   0x80, 0xFA),
        new("250K",   0x01, 0x1C),
        new("200K",   0x81, 0xFA),
        new("125K",   0x03, 0x1C),
        new("100K",   0x04, 0x1C),
        new("83.33K", 0x03, 0x6F),
        new("80K",    0x83, 0xFF),
        new("66.66K", 0x04, 0x6F),
        new("50K",    0x09, 0x1C),
        new("40K",    0x87, 0xFF),
        new("33.33K", 0x09, 0x6F),
        new("20K",    0x18, 0x1C),
        new("10K",    0x31, 0x1C),
    ];

    internal static readonly BaudRate[] CanOpenPresets = All
        .Where(baud => baud.Name is DefaultName or "800K" or "500K" or "250K" or "125K" or "50K" or "20K" or "10K")
        .ToArray();

    /// <summary>
    /// 默认档位。取 1000K 是因为产品说明书里写着「软件默认的 CAN 总线波特率：1Mbps」，
    /// 与厂商行为保持一致。
    /// </summary>
    internal const string DefaultName = "1000K";

    internal static BaudRate Default => Find(DefaultName);

    internal static BaudRate Find(string name)
    {
        foreach (var b in All)
        {
            if (string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) return b;
        }
        return All[3];  // 500K
    }
}
