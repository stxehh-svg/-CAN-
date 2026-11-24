using System.Collections.Concurrent;
using CanTool.Device;

namespace CanTool.Core;

internal enum SendMode
{
    Idle,
    Once,   // 走一遍列表就停
    Loop,   // 每行独立计时，次数 0 = 无限
}

/// <summary>
/// 使用单个线程发送列表行与插播帧。
///
/// <b>这个线程是全进程唯一的 VCI_Transmit 调用者</b>——「单帧发送」也走它的插播队列。
/// 每次驱动调用返回后，才提交下一帧。驱动返回成功表示接受入队。
/// 循环发送以列表的当前顺序对已经到期的行排优先级。
/// </summary>
internal sealed class SendScheduler : IDisposable
{
    /// <summary>一次插播最多取这么多帧，用来约束单个间隙内被推后的时间量。</summary>
    private const int MaxInjectPerDrain = 64;
    private const int PeriodicRefreshMs = 5;

    private sealed class RunRequest(SendMode mode, int runCount)
    {
        internal readonly CancellationTokenSource Cts = new();
        internal readonly SendMode Mode = mode;
        internal readonly int RunCount = runCount;
    }

    private sealed class PeriodicRow(SendItem item)
    {
        internal readonly SendItem Item = item;
        internal int IntervalMs;
        internal long NextDueTicks;
        internal int Attempts;
    }

    private readonly SendList _list;
    private readonly ICanTransmitter _tx;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly ConcurrentQueue<CanFrame> _inject = new();

    private RunRequest? _runRequest;
    private volatile bool _shutdown;

    private int _currentRowId;
    private long _sent, _dropped, _cycles, _lateCycles, _injectSent, _injectBacklog, _consecutiveDrops;

    internal SendScheduler(SendList list, ICanTransmitter tx)
    {
        _list = list;
        _tx = tx;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,                  // 即使驱动调用卡死也不会吊住进程
            Name = "CanSendScheduler",
            Priority = ThreadPriority.AboveNormal // 不要 Highest，免得饿死 UI
        };
        _thread.Start();
    }

    /// <summary>调度线程上抛出。订阅方负责 marshal 回 UI 线程。</summary>
    internal event Action? RunFinished;

    /// <summary>调度线程上抛出。设备掉线（驱动返回 -1）。</summary>
    internal event Action? DeviceLost;

    /// <summary>
    /// 成功发出了一帧（包括插播）。在<b>调度线程</b>上抛出，订阅方只许往线程安全的缓冲里写，
    /// 绝不碰控件。只对成功入队的帧抛出——没发出去的帧显示出来会误导人，
    /// 那些由「丢弃」计数负责上报。
    /// </summary>
    internal event Action<CanFrame>? FrameTransmitted;

    // ---- 计数（UI 只读） ----
    internal long SentCount => Interlocked.Read(ref _sent);
    internal long DroppedCount => Interlocked.Read(ref _dropped);
    internal long CycleCount => Interlocked.Read(ref _cycles);
    internal long LateCycleCount => Interlocked.Read(ref _lateCycles);
    internal long InjectSentCount => Interlocked.Read(ref _injectSent);
    internal long InjectBacklogCount => Interlocked.Read(ref _injectBacklog);
    internal long ConsecutiveDrops => Interlocked.Read(ref _consecutiveDrops);

    /// <summary>正在发送的行 Id，供 UI 高亮。0 表示空闲。</summary>
    internal int CurrentRowId => Volatile.Read(ref _currentRowId);

    internal bool IsRunning => Volatile.Read(ref _runRequest) is not null;

    /// <summary>投一帧进插播队列后立刻返回。<b>不做任何 DLL 调用</b>，所以不会阻塞 UI。</summary>
    internal void Inject(CanFrame frame)
    {
        _inject.Enqueue(frame);
        _wake.Set();
    }

    /// <param name="runCount">每行发送次数，0 = 无限。仅对 Loop 模式有效。</param>
    internal void StartRun(SendMode mode, int runCount = 0)
    {
        if (mode == SendMode.Idle) { StopRun(); return; }

        StopRun();                                   // 顶掉正在跑的那一次
        var req = new RunRequest(mode, Math.Max(0, runCount));
        Volatile.Write(ref _runRequest, req);
        _wake.Set();
    }

    internal void StopRun()
    {
        var old = Interlocked.Exchange(ref _runRequest, null);
        old?.Cts.Cancel();
        _wake.Set();
    }

    internal void ResetCounters()
    {
        Interlocked.Exchange(ref _sent, 0);
        Interlocked.Exchange(ref _dropped, 0);
        Interlocked.Exchange(ref _cycles, 0);
        Interlocked.Exchange(ref _lateCycles, 0);
        Interlocked.Exchange(ref _injectSent, 0);
        Interlocked.Exchange(ref _injectBacklog, 0);
        Interlocked.Exchange(ref _consecutiveDrops, 0);
    }

    // ------------------------------------------------------------------

    private void ThreadMain()
    {
        // 必须配对：没有 timeBeginPeriod(1)，Thread.Sleep(1) 会被向上取整到 15.6ms 的时钟滴答
        PreciseWait.EnterHighResolution();
        try
        {
            while (!_shutdown)
            {
                var req = Volatile.Read(ref _runRequest);
                if (req is null)
                {
                    ServiceInject();
                    _wake.Wait(20);
                    _wake.Reset();
                    continue;
                }

                bool completed = req.Mode == SendMode.Once ? RunOnce(req) : RunPeriodic(req);

                // 只清掉自己那一次请求，别把在此期间新提交的请求误清
                bool wasCurrent = ReferenceEquals(Interlocked.CompareExchange(ref _runRequest, null, req), req);
                PublishCurrent(0);

                if (completed && wasCurrent)
                {
                    ServiceInject();
                    try { RunFinished?.Invoke(); } catch { /* 订阅方的异常不能弄死调度线程 */ }
                }
            }
        }
        finally
        {
            PreciseWait.LeaveHighResolution();
        }
    }

    /// <returns>true = 正常跑完；false = 被取消或设备掉线。</returns>
    private bool RunPeriodic(RunRequest req)
    {
        var ct = req.Cts.Token;
        SendItem[] snapshot = [];
        PeriodicRow[] rows = [];

        while (!ct.IsCancellationRequested)
        {
            // 每次最多插播一帧，然后重新检查周期帧，避免连续插播或短周期行独占线程。
            if (!DrainInject(1, ct)) return false;
            var current = _list.Snapshot();
            if (!ReferenceEquals(current, snapshot))
            {
                var previous = rows.ToDictionary(row => row.Item);
                rows = current.Select(item => previous.GetValueOrDefault(item) ?? new PeriodicRow(item)).ToArray();
                snapshot = current;
            }

            long now = PreciseWait.NowTicks;
            PeriodicRow? ready = null;
            PeriodicRow? earliest = null;
            int minimumAttempts = int.MaxValue;

            foreach (var row in rows)
            {
                if (!row.Item.Enabled)
                {
                    row.NextDueTicks = 0;
                    continue;
                }

                minimumAttempts = Math.Min(minimumAttempts, row.Attempts);
                if (req.RunCount > 0 && row.Attempts >= req.RunCount) continue;

                int interval = Math.Max(1, row.Item.IntervalMs);
                if (row.NextDueTicks == 0 || row.IntervalMs != interval)
                {
                    row.IntervalMs = interval;
                    row.NextDueTicks = now + PreciseWait.MsToTicks(interval);
                }

                if (row.NextDueTicks <= now)
                    ready ??= row;   // 同一时刻已到期的行，列表最靠前的优先。
                else if (earliest is null || row.NextDueTicks < earliest.NextDueTicks)
                    earliest = row;
            }

            if (minimumAttempts != int.MaxValue)
            {
                Interlocked.Exchange(ref _cycles, Math.Max(CycleCount, minimumAttempts));
                if (req.RunCount > 0 && minimumAttempts >= req.RunCount) return true;
            }

            if (ready is not null)
            {
                if (ct.IsCancellationRequested) return false;
                if (!TransmitRow(ready.Item)) return false;
                ready.Attempts++;

                // 保留该行原本的周期相位。若多个周期已经过去，只保留下一次将来的到期，
                // 避免为同一行连续补发；其它行的到期时间不受这一帧耗时影响。
                long period = PreciseWait.MsToTicks(ready.IntervalMs);
                long skipped = (PreciseWait.NowTicks - ready.NextDueTicks) / period;
                ready.NextDueTicks += (skipped + 1) * period;
                if (skipped > 0) Interlocked.Add(ref _lateCycles, skipped);
                continue;
            }

            PublishCurrent(0);
            if (!_inject.IsEmpty) continue;

            // 最多等一个刷新片，便于在长周期等待中发现增删、改周期和启用状态变化。
            long refreshAt = now + PreciseWait.MsToTicks(PeriodicRefreshMs);
            bool dueBeforeRefresh = earliest is not null && earliest.NextDueTicks <= refreshAt;
            long waitUntil = dueBeforeRefresh ? earliest!.NextDueTicks : refreshAt;
            bool spin = dueBeforeRefresh && earliest!.IntervalMs < PreciseWait.SpinThresholdMs;
            if (!PreciseWait.Until(waitUntil, ct, spin, null)) return false;
        }

        return false;
    }

    /// <summary>发送一次按列表顺序走一遍，每行发送后按原有间隔等待。</summary>
    private bool RunOnce(RunRequest req)
    {
        var ct = req.Cts.Token;
        while (!ct.IsCancellationRequested)
        {
            long deadline = PreciseWait.NowTicks;
            bool anyEnabled = false;

            foreach (var item in _list.Snapshot())
            {
                if (ct.IsCancellationRequested) return false;
                if (!item.Enabled) continue;
                anyEnabled = true;

                if (!TransmitRow(item)) return false;
                int interval = item.IntervalMs;
                long intervalTicks = PreciseWait.MsToTicks(interval);
                long now = PreciseWait.NowTicks;
                deadline += intervalTicks;
                if (intervalTicks > 0 && deadline < now - intervalTicks)
                    deadline = now + intervalTicks;

                if (!PreciseWait.Until(deadline, ct, interval < PreciseWait.SpinThresholdMs, ServiceInject))
                    return false;
            }

            if (anyEnabled)
            {
                Interlocked.Increment(ref _cycles);
                return true;
            }

            if (!DrainInject(MaxInjectPerDrain, ct) || ct.WaitHandle.WaitOne(20)) return false;
        }

        return false;
    }

    private bool TransmitRow(SendItem item)
    {
        PublishCurrent(item.Id);
        var frame = item.Frame;
        int result = _tx.Transmit(in frame);
        if (result < 0)
        {
            try { DeviceLost?.Invoke(); } catch { }
            return false;
        }
        if (result == 1)
        {
            Interlocked.Increment(ref _sent);
            Interlocked.Exchange(ref _consecutiveDrops, 0);
            item.NoteSent();
            item.LastTx = SendItem.LastResult.Ok;
            RaiseTransmitted(frame);
        }
        else
        {
            Interlocked.Increment(ref _dropped);
            Interlocked.Increment(ref _consecutiveDrops);
            item.LastTx = SendItem.LastResult.Dropped;
        }

        return true;
    }

    private void PublishCurrent(int itemId) => Volatile.Write(ref _currentRowId, itemId);

    private void RaiseTransmitted(CanFrame frame)
    {
        try { FrameTransmitted?.Invoke(frame); }
        catch { /* 订阅方的异常不能弄死调度线程 */ }
    }

    private void ServiceInject() => DrainInject(MaxInjectPerDrain, CancellationToken.None);

    private bool DrainInject(int limit, CancellationToken ct)
    {
        int n = 0;
        while (n < limit && !_shutdown && !ct.IsCancellationRequested && _inject.TryDequeue(out var frame))
        {
            int r = _tx.Transmit(in frame);
            n++;

            if (r < 0)
            {
                try { DeviceLost?.Invoke(); } catch { }
                return false;
            }
            if (r == 1)
            {
                Interlocked.Increment(ref _injectSent);
                Interlocked.Exchange(ref _consecutiveDrops, 0);
                RaiseTransmitted(frame);
            }
            else
            {
                Interlocked.Increment(ref _dropped);
                Interlocked.Increment(ref _consecutiveDrops);
            }
        }

        if (n == limit && !_inject.IsEmpty) Interlocked.Increment(ref _injectBacklog);
        return !_shutdown && !ct.IsCancellationRequested;
    }

    public void Dispose()
    {
        _shutdown = true;
        StopRun();
        _wake.Set();
        _thread.Join(2000);
        _wake.Dispose();
    }
}
