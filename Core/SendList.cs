namespace CanTool.Core;

/// <summary>
/// 发送列表的<b>结构</b>容器。
///
/// 发送线程读取只读结构快照，运行中增删或移动会在下次扫描时生效。
/// 结构变更后才重新复制列表，避免调度线程在每次选帧前分配数组。
/// </summary>
internal sealed class SendList
{
    private readonly object _gate = new();
    private readonly List<SendItem> _items = [];
    private int _nextId = 1;
    private SendItem[]? _snapshot;

    /// <summary>发送线程用的结构快照。调用方只能读取数组。</summary>
    internal SendItem[] Snapshot()
    {
        lock (_gate) return _snapshot ??= _items.ToArray();
    }

    internal int Count
    {
        get { lock (_gate) return _items.Count; }
    }

    /// <summary>某个 SendItem 是否还在列表里。用于判断 UI 上缓存的编辑目标是否已经被删掉。</summary>
    internal bool Contains(SendItem item)
    {
        lock (_gate) return _items.Contains(item);
    }

    internal SendItem Add(CanFrame frame, int intervalMs)
    {
        lock (_gate)
        {
            var item = new SendItem(_nextId++, frame, intervalMs);
            _items.Add(item);
            _snapshot = null;
            return item;
        }
    }

    internal SendItem InsertAfter(int afterId, CanFrame frame, int intervalMs)
    {
        lock (_gate)
        {
            var item = new SendItem(_nextId++, frame, intervalMs);
            int idx = _items.FindIndex(x => x.Id == afterId);
            if (idx < 0) _items.Add(item);
            else _items.Insert(idx + 1, item);
            _snapshot = null;
            return item;
        }
    }

    internal bool Remove(int id)
    {
        lock (_gate)
        {
            int idx = _items.FindIndex(x => x.Id == id);
            if (idx < 0) return false;
            _items.RemoveAt(idx);
            _snapshot = null;
            return true;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            _snapshot = null;
        }
    }

    /// <summary>把某行整体替换成它的副本（用于"重置计数"之类的操作）。</summary>
    internal void ReplaceAll(IEnumerable<SendItem> items)
    {
        lock (_gate)
        {
            _items.Clear();
            _items.AddRange(items);
            _snapshot = null;
        }
    }

    /// <summary>上移/下移。返回是否真的移动了。</summary>
    internal bool Move(int id, int delta)
    {
        lock (_gate)
        {
            int idx = _items.FindIndex(x => x.Id == id);
            if (idx < 0) return false;
            int target = idx + delta;
            if (target < 0 || target >= _items.Count) return false;
            (_items[idx], _items[target]) = (_items[target], _items[idx]);
            _snapshot = null;
            return true;
        }
    }

    /// <summary>UI 遍历用的一次性副本（与发送无关，避免在 UI 上持锁操作控件）。</summary>
    internal SendItem[] ToArray()
    {
        lock (_gate) return _items.ToArray();
    }
}
