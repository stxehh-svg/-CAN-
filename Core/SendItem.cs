namespace CanTool.Core;

/// <summary>发送列表中的一行。</summary>
/// <remarks>
/// 「边发边改」的正确性就靠这个类：
///
/// 内容（帧、间隔、使能）用 <see cref="Volatile"/> 读写，不加锁。release 存储会一并发布对象引用
/// <i>以及</i>构造函数写进该对象的全部内容（含 Data 数组内容），发送线程的 acquire 读保证观察到全部。
/// 这就是「无撕裂读」成立的真正机制，代价是每行一次内存屏障，1ms 节奏下可忽略。
///
/// 注意字段必须是字段而不是自动属性——自动属性的 backing field 没法用 ref 传给 Volatile。
///
/// 列表的增删和顺序由 <see cref="SendList"/> 的结构快照负责。
/// </remarks>
internal sealed class SendItem
{
    private CanFrame _frame;
    private int _intervalMs;
    private bool _enabled;
    private long _sentCount;
    private int _lastResult;          // 见 LastResult 枚举

    /// <summary>稳定标识，永不复用。列表增删后仍然指向同一行。</summary>
    internal readonly int Id;

    internal SendItem(int id, CanFrame frame, int intervalMs, bool enabled = true)
    {
        Id = id;
        _frame = frame;
        _intervalMs = intervalMs;
        _enabled = enabled;
    }

    internal enum LastResult
    {
        Unknown = 0,
        Ok = 1,
        Dropped = 2,
    }

    internal CanFrame Frame
    {
        get => Volatile.Read(ref _frame);
        set => Volatile.Write(ref _frame, value);
    }

    internal int IntervalMs
    {
        get => Volatile.Read(ref _intervalMs);
        set => Volatile.Write(ref _intervalMs, Math.Clamp(value, 0, 3_600_000));
    }

    internal bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set => Volatile.Write(ref _enabled, value);
    }

    /// <summary>这一行累计成功发出的帧数。只有发送线程写，UI 线程读。</summary>
    internal long SentCount => Interlocked.Read(ref _sentCount);

    internal void NoteSent() => Interlocked.Increment(ref _sentCount);

    internal void ResetSent() => Interlocked.Exchange(ref _sentCount, 0);

    internal LastResult LastTx
    {
        get => (LastResult)Volatile.Read(ref _lastResult);
        set => Volatile.Write(ref _lastResult, (int)value);
    }

    internal SendItem Clone(int newId)
        => new(newId, Frame, IntervalMs, Enabled);

    // ---- 表格显示用（UI 线程读） ----

    internal string IntervalText => IntervalMs.ToString();
    internal string SentText => SentCount.ToString("N0");
    internal string StatusText => !Enabled ? "–" : LastTx switch
    {
        LastResult.Ok => "●",
        LastResult.Dropped => "▲",
        _ => "·",
    };
}
