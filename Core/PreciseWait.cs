using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CanTool.Core;

/// <summary>
/// 精确定时。
///
/// Windows 默认定时器精度约 15.6ms，不处理的话 Thread.Sleep(1) 会被向上取整到时钟滴答，
/// 5ms 的行间隔实际变成 15.6ms。所以：
///   1. 进入调度线程时 timeBeginPeriod(1)，退出时在 finally 里 timeEndPeriod(1) —— <b>必须配对</b>，
///      漏掉 timeEndPeriod 会给进程余下生命周期留下全局性的功耗/CPU 代价；
///   2. 用绝对的 Stopwatch 截止时刻而不是每轮 Sleep(间隔)，否则每一行的超支会层层累积；
///   3. 等待分档：粗睡 → Sleep(1) → Yield → SpinWait。
/// </summary>
internal static class PreciseWait
{
    private const uint TimerResolutionMs = 1;

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint period);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint period);

    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

    /// <summary>低于这个间隔才启用末段自旋。100ms 档的 1ms 抖动毫无意义，不值得烧 CPU。</summary>
    internal const int SpinThresholdMs = 20;

    /// <summary>把毫秒换算成 Stopwatch 滴答数。</summary>
    internal static long MsToTicks(int ms) => (long)(ms * Stopwatch.Frequency / 1000.0);

    internal static long NowTicks => Stopwatch.GetTimestamp();

    internal static double TicksToMs(long ticks) => ticks * MsPerTick;

    internal static void EnterHighResolution() => TimeBeginPeriod(TimerResolutionMs);

    internal static void LeaveHighResolution() => TimeEndPeriod(TimerResolutionMs);

    /// <summary>
    /// 等到 <paramref name="targetTicks"/>。返回 false 表示收到了取消请求。
    /// </summary>
    /// <param name="spin">是否启用末段自旋（由调用方按行间隔决定）。</param>
    /// <param name="onSlice">
    /// 长等待被切成 5ms 片，片与片之间回调一次——插播队列就挂在这里，
    /// 所以「立即发送」的最坏延迟约 5ms，与行间隔长短无关。
    /// 绝不在发送过程中调用它。
    /// </param>
    internal static bool Until(long targetTicks, CancellationToken ct, bool spin, Action? onSlice)
    {
        while (true)
        {
            long remain = targetTicks - Stopwatch.GetTimestamp();
            if (remain <= 0) return !ct.IsCancellationRequested;
            if (ct.IsCancellationRequested) return false;   // 每轮都查 → 停止响应及时

            double ms = remain * MsPerTick;
            if (ms > 8)
            {
                Thread.Sleep(5);            // 长等待切片，片间服务插播队列
                onSlice?.Invoke();
            }
            else if (ms > 3.0)
            {
                // 门槛定在 3ms 而不是 1.5ms：Thread.Sleep(1) 实测常超调到 1~2ms，
                // 门槛太低会还没进精调区就已经迟到
                Thread.Sleep(1);
            }
            else if (!spin)
            {
                // 长间隔档：不精调，1ms 抖动无所谓，把 CPU 让出去
                Thread.Sleep(1);
            }
            else if (ms > 0.15)
            {
                // 不用 Thread.Sleep(0)：它只让给同/更高优先级的就绪线程，可能立刻返回而没人被调度
                Thread.Yield();
            }
            else
            {
                Thread.SpinWait(60);
            }
        }
    }
}
