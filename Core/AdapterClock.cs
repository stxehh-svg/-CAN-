using System.Diagnostics;

namespace CanTool.Core;

/// <summary>
/// 把本机时钟对齐到适配器的时间戳时钟。
///
/// 适配器的 <c>TimeStamp</c> 是「上电起算的 0.1ms 计数」，只在<b>接收</b>帧时给出；
/// 本机发出的帧驱动不提供这个值。但把发送帧和接收帧显示在同一条时间轴上时，
/// 两者必须用同一个时钟，否则时间列会混着两个纪元、看起来完全对不上。
///
/// 做法：每收到一帧就用它校准一次「适配器计数 − 本机计数」的偏移量，
/// 再给发送帧合成一个。两个时钟都是毫秒级单调递增，偏移量基本恒定，所以够用。
/// </summary>
internal sealed class AdapterClock
{
    private long _offsetTenthMs;    // 适配器计数(0.1ms) − 本机计数(0.1ms)
    private volatile bool _calibrated;

    /// <summary>本机时钟，换算到 0.1ms 单位（与适配器 TimeStamp 同刻度）。</summary>
    private static long LocalTenthMs => Stopwatch.GetTimestamp() * 10_000L / Stopwatch.Frequency;

    internal bool IsCalibrated => _calibrated;

    /// <summary>每次收到帧时调用，用适配器时间戳校准。</summary>
    internal void NoteRx(uint adapterTs)
    {
        // 不做平滑：本机测量有 ±1ms 抖动，但那只影响发送帧时间戳的绝对值，
        // 显示上看不出来，不值得为此引入平滑的滞后。
        Volatile.Write(ref _offsetTenthMs, (long)adapterTs - LocalTenthMs);
        _calibrated = true;
    }

    /// <summary>给本机发出的帧合成一个适配器时钟时间戳。还没校准时返回 0（界面显示为 –）。</summary>
    internal uint Synthesize()
    {
        if (!_calibrated) return 0;
        long v = LocalTenthMs + Volatile.Read(ref _offsetTenthMs);
        return v <= 0 ? 0 : (uint)v;
    }

    internal void Reset()
    {
        Volatile.Write(ref _offsetTenthMs, 0L);
        _calibrated = false;
    }
}
