namespace CanTool.Core;

/// <summary>
/// 接收帧的定容环形缓冲，供接收表格的虚拟模式读取。
///
/// 定容是必须的：总线满载时 1000K 每秒能来几千帧，不封顶的话时间和内存都会炸。
/// 满了就覆盖最旧的，并用 <see cref="DroppedFromDisplay"/> 如实告诉用户显示层丢了数据
/// （底层接收本身没有丢，只是没全部显示）。
/// </summary>
internal sealed class RxRingBuffer
{
    internal const int Capacity = 5000;

    private readonly object _gate = new();
    private readonly RxFrame[] _buf = new RxFrame[Capacity];
    private int _head;      // 下一个写入位置
    private int _count;     // 当前有效数量（<= Capacity）
    private long _total;    // 累计收帧数（含已被覆盖的）

    /// <summary>接收线程调用。</summary>
    internal void Add(RxFrame frame)
    {
        lock (_gate)
        {
            _buf[_head] = frame;
            _head = (_head + 1) % Capacity;
            if (_count < Capacity) _count++;
            _total++;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_buf);
            _head = 0;
            _count = 0;
            _total = 0;
        }
    }

    internal long Total { get { lock (_gate) return _total; } }

    internal int Count { get { lock (_gate) return _count; } }

    /// <summary>因为环形缓冲封顶而从显示中挤掉的帧数。</summary>
    internal long DroppedFromDisplay { get { lock (_gate) return Math.Max(0, _total - _count); } }

    /// <summary><paramref name="index"/> 以 0 表示当前最旧的一帧。</summary>
    internal RxFrame? At(int index)
    {
        lock (_gate)
        {
            if (index < 0 || index >= _count) return null;
            int start = (((_head - _count) % Capacity) + Capacity) % Capacity;
            return _buf[(start + index) % Capacity];
        }
    }
}
