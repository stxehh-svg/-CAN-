using CanTool.Device;

namespace CanTool.Core;

/// <summary>
/// 每个通道一个接收线程，把驱动缓存里的帧搬进环形缓冲。
///
/// 不逐帧刷 UI：总线满载 8500 帧/s，逐帧 BeginInvoke 会把 UI 线程打爆。
/// 这里只往环形缓冲里写，UI 侧由定时器拉取。
/// </summary>
internal sealed class ReceivePump : IDisposable
{
    private readonly CanChannel[] _channels;
    private readonly RxRingBuffer _ring;
    private readonly IdWatchTable? _watch;
    private readonly AdapterClock? _clock;
    private readonly Thread[] _threads;
    private volatile bool _stop;

    /// <param name="watch">
    /// 按 ID 归并的监视表。在这里喂而不是让 UI 定时器去读环形缓冲，
    /// 是因为高帧率下 UI 定时器会跳帧，"哪些字节变了"就不是相邻两帧之差了。
    /// </param>
    /// <param name="clock">
    /// 本机时钟对齐到适配器时钟。用收到的帧校准，好给本机发送的帧合成时间戳，
    /// 让收发帧能排在同一条时间轴上。
    /// </param>
    internal ReceivePump(IReadOnlyList<CanChannel> channels, RxRingBuffer ring,
                         IdWatchTable? watch = null, AdapterClock? clock = null)
    {
        _ring = ring;
        _watch = watch;
        _clock = clock;
        _channels = [.. channels];
        _threads = new Thread[_channels.Length];

        for (int i = 0; i < _channels.Length; i++)
        {
            int captured = i;
            var t = new Thread(() => ThreadMain(captured))
            {
                IsBackground = true,
                Name = $"CanRxPump{_channels[captured].Name}",
            };
            _threads[i] = t;
            t.Start();
        }
    }

    /// <summary>接收线程上抛出。订阅方负责 marshal 回 UI 线程。</summary>
    internal event Action? DeviceLost;

    private void ThreadMain(int idx)
    {
        var ch = _channels[idx];
        var staging = new List<RxFrame>(512);

        PreciseWait.EnterHighResolution();
        try
        {
            while (!_stop)
            {
                staging.Clear();
                int n = ch.DrainReceived(staging);

                if (n < 0)
                {
                    try { DeviceLost?.Invoke(); } catch { }
                    return;
                }

                for (int i = 0; i < staging.Count; i++)
                {
                    _ring.Add(staging[i]);
                    _watch?.Observe(staging[i]);
                    _clock?.NoteRx(staging[i].TimeStampRaw);
                }

                // 说明书说可以裸循环调 VCI_Receive，但那样没数据时会烧满一个核。
                if (n == 0) Thread.Sleep(1);
            }
        }
        finally
        {
            PreciseWait.LeaveHighResolution();
        }
    }

    public void Dispose()
    {
        _stop = true;
        foreach (var t in _threads) t.Join(2000);
    }
}
