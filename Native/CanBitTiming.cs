namespace CanTool.Native;

/// <summary>SJA1000 兼容位时序，参数使用实际分频数和 TQ 数。</summary>
internal readonly record struct CanBitTiming(int Brp, int Tseg1, int Tseg2, int Sjw, bool TripleSampling)
{
    // 创芯采用 16 MHz 基准。SJA1000 的位时序时钟在 BRP 分频前先除以 2。
    private const double TimingClockHz = 8_000_000d;

    internal int QuantaPerBit => 1 + Tseg1 + Tseg2;
    internal double TimeQuantumNs => 1_000_000_000d * Brp / TimingClockHz;
    internal double BitRateKbps => TimingClockHz / (1000d * Brp * QuantaPerBit);
    internal double SamplePointPercent => 100d * (1 + Tseg1) / QuantaPerBit;

    internal static CanBitTiming FromBaudRate(BaudRate baud) => new(
        Brp: (baud.T0 & 0x3F) + 1,
        Tseg1: (baud.T1 & 0x0F) + 1,
        Tseg2: ((baud.T1 >> 4) & 0x07) + 1,
        Sjw: (baud.T0 >> 6) + 1,
        TripleSampling: (baud.T1 & 0x80) != 0);

    internal BaudRate ToBaudRate()
    {
        byte timing0 = (byte)(((Sjw - 1) << 6) | (Brp - 1));
        byte timing1 = (byte)((TripleSampling ? 0x80 : 0) | ((Tseg2 - 1) << 4) | (Tseg1 - 1));
        string name = FormattableString.Invariant($"{BitRateKbps:0.###} kbit/s");
        return new BaudRate(name, timing0, timing1);
    }

    internal bool TryValidate(out string error)
    {
        if (Brp is < 1 or > 64 || Tseg1 is < 1 or > 16 || Tseg2 is < 1 or > 8 || Sjw is < 1 or > 4)
        {
            error = "BRP 允许 1–64，TSEG1 允许 1–16，TSEG2 允许 1–8，SJW 允许 1–4。";
            return false;
        }

        if (BitRateKbps is < 10 or > 1000)
        {
            error = "实际波特率须在 10–1000 kbit/s 范围内。";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
