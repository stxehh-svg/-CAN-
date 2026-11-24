using System.Diagnostics;

namespace CanTool.Core;

/// <summary>按 ID 归并的一行监视数据。</summary>
internal sealed class IdWatchEntry
{
    internal readonly uint Id;

    /// <summary>扩展位参与归并键的一部分：0x123 的标准帧和扩展帧是两条不同的报文，不能合并。</summary>
    internal readonly bool Extended;

    /// <summary>
    /// 方向也参与归并键：同一个 ID 的「本机发送」和「从总线接收」是两回事，
    /// 合成一行会让"哪些字节变了"在收发之间来回跳，也会把收发周期混在一起。
    /// </summary>
    internal readonly bool IsTx;

    internal readonly int Channel;

    internal byte Dlc;
    internal bool Remote;
    internal readonly byte[] Data = new byte[8];

    /// <summary>与上一条同 ID 帧相比发生了变化的字节位置。整行渲染时按它标红。</summary>
    internal readonly bool[] Changed = new bool[8];

    internal long Count;
    internal uint LastAdapterTs;          // 适配器时间戳，用于算周期
    internal double PeriodMs;
    internal long LastSeenTicks;         // Stopwatch 滴答，用于判断新鲜/陈旧

    internal IdWatchEntry(RxFrame rx)
    {
        Id = rx.Frame.Id;
        Extended = rx.Frame.Extended;
        Remote = rx.Frame.Remote;
        Channel = rx.Channel;
        IsTx = rx.IsTx;
        Dlc = rx.Frame.Dlc;
        LastSeenTicks = Stopwatch.GetTimestamp();
        LastAdapterTs = rx.TimeStampRaw;
    }
}

/// <summary>
/// 按 ID 归并的报文监视表（「ID 监视」视图的数据源）。
///
/// 由接收线程逐帧喂入（<see cref="Observe"/>），所以不会漏帧——如果改成让 UI 定时器去读环形缓冲，
/// 高帧率下会跳帧，算出来的"哪些字节变了"就不是相邻两帧之差了。
///
/// 三种新鲜度由 UI 侧按可调阈值判定，本类只记录 LastSeenTicks。
/// </summary>
internal sealed class IdWatchTable
{
    /// <summary>唯一 ID 数量上限，防止总线上出现海量随机 ID 时无限增长。</summary>
    internal const int MaxEntries = 2000;

    private readonly object _gate = new();

    // 键用 (ID, 是否扩展帧, 是否本机发送)：
    // 标准帧 0x123 与扩展帧 0x123 是两条不同的报文；同一个 ID 的收发也要分开
    private readonly Dictionary<(uint Id, bool Ext, bool Tx), IdWatchEntry> _byId = [];
    private readonly List<IdWatchEntry> _order = [];      // 保持首次出现的顺序，表格不会跳来跳去
    private int _overflowed;

    /// <summary>因为超过上限而被忽略的新 ID 数量。</summary>
    internal int Overflowed { get { lock (_gate) return _overflowed; } }

    internal int Count { get { lock (_gate) return _order.Count; } }

    internal long TotalFrames { get; private set; }

    internal void Observe(RxFrame rx)
    {
        lock (_gate)
        {
            TotalFrames++;

            var key = (rx.Frame.Id, rx.Frame.Extended, rx.IsTx);
            if (!_byId.TryGetValue(key, out var e))
            {
                if (_order.Count >= MaxEntries) { _overflowed++; return; }
                e = new IdWatchEntry(rx);
                _byId[key] = e;
                _order.Add(e);

                // 首次出现：整帧都算"新的"，让它亮一下，下一条只留真正的差异
                for (int i = 0; i < e.Dlc; i++) e.Changed[i] = true;
            }
            else
            {
                var f = rx.Frame;
                int common = Math.Min(e.Dlc, f.Dlc);

                for (int i = 0; i < 8; i++)
                {
                    if (i < common) e.Changed[i] = e.Data[i] != f.Data[i];
                    else if (i < f.Dlc) e.Changed[i] = true;    // DLC 变长，多出来的字节算变化
                    else e.Changed[i] = false;
                }

                e.Remote = f.Remote;

                // 周期：用适配器时间戳算。无符号相减天然处理 ~4.97 天的回绕。
                uint delta = rx.TimeStampRaw - e.LastAdapterTs;
                if (delta > 0 && delta < 60_000)               // 超过 6 秒的变化不当周期用
                {
                    double ms = delta * 0.1;
                    e.PeriodMs = e.PeriodMs <= 0 ? ms : e.PeriodMs * 0.7 + ms * 0.3;
                }
                e.LastAdapterTs = rx.TimeStampRaw;
            }

            Array.Copy(rx.Frame.Data, e.Data, 8);
            e.Dlc = rx.Frame.Dlc;
            e.Count++;
            e.LastSeenTicks = Stopwatch.GetTimestamp();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _byId.Clear();
            _order.Clear();
            _overflowed = 0;
            TotalFrames = 0;
        }
    }

    /// <summary>按首次出现顺序返回一份快照，UI 侧直接用它渲染虚拟表格。</summary>
    internal IdWatchEntry[] Snapshot()
    {
        lock (_gate) return [.. _order];
    }
}
