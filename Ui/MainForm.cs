using CanTool.Core;
using CanTool.Device;
using CanTool.Native;

namespace CanTool.Ui;

internal sealed partial class MainForm : Form
{
    // 列名常量：刷新逻辑靠它们定位单元格
    private const string ColSeq = "colSeq";
    private const string ColEnabled = "colEnabled";
    private const string ColId = "colId";
    private const string ColExt = "colExt";
    private const string ColRtr = "colRtr";
    private const string ColData = "colData";
    private const string ColInterval = "colInterval";
    private const string ColSendType = "colSendType";
    private const string ColSent = "colSent";
    private const string ColStatus = "colStatus";

    /// <summary>转发给当前选中通道。这样调度线程只有一个实例，而通道还能在停止时切换。</summary>
    private sealed class SelectedChannelTransmitter(CanDevice device) : ICanTransmitter
    {
        private volatile int _index;
        internal int Index { get => _index; set => _index = value; }
        public int Transmit(in CanFrame frame) => device.Channel(_index).Transmit(in frame);
    }

    private readonly CanDevice _device = new();
    private readonly SendList _list = new();
    private readonly RxRingBuffer _ring = new();
    private readonly IdWatchTable _watch = new();
    private readonly AdapterClock _clock = new();
    private readonly SelectedChannelTransmitter _tx;

    /// <summary>接收监视独立窗口。懒创建，关闭时只隐藏，保留监视表状态。</summary>
    private volatile RxForm? _rxForm;

    private SendScheduler? _scheduler;
    private ReceivePump? _pump;
    private int _gridRowCount;
    private bool _suppressCellEvents;
    private bool _hintShownForNoAck;

    internal MainForm()
    {
        _tx = new SelectedChannelTransmitter(_device);
        BuildLayout();
        WireEvents();
        RestoreSession();
        RebuildSendGrid();
        UpdateSendControls();
        _uiTimer.Start();
        _saveTimer.Start();
    }

    // ------------------------------------------------------------------
    // 列表的自动保存与恢复
    // ------------------------------------------------------------------

    /// <summary>
    /// 启动时把上次关闭时的列表读回来。没有会话文件（首次运行）才塞示例数据。
    /// 读取失败不静默：把原因显示在状态栏，并退回示例数据，免得用户以为列表"被清空了"。
    /// </summary>
    private void RestoreSession()
    {
        string path = ListStore.SessionPath;
        List<SendItem> items;
        string error;

        bool ok;
        try
        {
            ok = ListStore.TryLoad(path, out items, out error);
        }
        catch (Exception ex)
        {
            ok = false;
            items = [];
            error = ex.Message;
        }

        if (!ok)
        {
            // 文件不存在是正常情况（首次运行）；文件存在却读不出来才是问题
            if (File.Exists(path))
                SetHint($"上次的发送列表读取失败（{error}），已载入示例数据。文件：{path}");
            SeedExampleRows();
            return;
        }

        _list.ReplaceAll(items);
        SetHint(items.Count > 0
            ? $"已恢复上次的发送列表（{items.Count} 行）。"
            : "上次的发送列表是空的。");
        if (error.Length > 0) SetHint($"已恢复列表，但有条目被跳过：{error}");
    }

    /// <summary>标脏。防抖定时器会写盘，关窗口时也会强制写一次。</summary>
    private void MarkDirty() => _dirty = true;

    private void SaveSessionNow()
    {
        if (!_dirty) return;
        try
        {
            ListStore.Save(ListStore.SessionPath, _list.ToArray());
            _dirty = false;
        }
        catch (Exception ex)
        {
            SetHint($"发送列表保存失败：{ex.Message}");
        }
    }

    // ------------------------------------------------------------------
    // 导入 / 导出
    // ------------------------------------------------------------------

    private void ExportList()
    {
        var items = _list.ToArray();
        if (items.Length == 0) { Info("发送列表是空的，没有可导出的内容。"); return; }

        using var dlg = new SaveFileDialog
        {
            Title = "导出发送列表",
            Filter = "发送列表 (*.json)|*.json|所有文件 (*.*)|*.*",
            FileName = ListStore.SuggestExportName(),
            DefaultExt = "json",
            AddExtension = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            ListStore.Save(dlg.FileName, items);
            SetHint($"已导出 {items.Length} 行到 {dlg.FileName}");
        }
        catch (Exception ex)
        {
            Error($"导出失败：{ex.Message}");
        }
    }

    private void ImportList()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "导入发送列表",
            Filter = "发送列表 (*.json)|*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        List<SendItem> items;
        string error;
        bool ok;
        try
        {
            ok = ListStore.TryLoad(dlg.FileName, out items, out error);
        }
        catch (Exception ex)
        {
            ok = false;
            items = [];
            error = ex.Message;
        }

        if (!ok)
        {
            Error($"导入失败：{(error.Length > 0 ? error : "文件里没有可用的条目")}");
            return;
        }
        if (items.Count == 0)
        {
            Info("文件里没有可用的条目。");
            return;
        }

        // 替换还是追加，让用户当场决定：两种用法都常见
        string warn = error.Length > 0
            ? $"\n\n注意：有 {error.Split('\n').Length} 条被跳过：\n{error}"
            : "";
        var choice = MessageBox.Show(this,
            $"文件里有 {items.Count} 条。\n\n" +
            "「是」= 替换当前列表（当前 " + _list.Count + " 行）\n" +
            "「否」= 追加到当前列表末尾" + warn,
            "导入发送列表", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);

        if (choice == DialogResult.Cancel) return;

        if (choice == DialogResult.Yes)
        {
            _list.ReplaceAll(items);
            SetHint($"已导入 {items.Count} 行（替换）。");
        }
        else
        {
            foreach (var it in items) _list.Add(it.Frame, it.IntervalMs);
            SetHint($"已导入 {items.Count} 行（追加）。");
        }

        if (error.Length > 0) SetHint($"导入完成，有 {error.Split('\n').Length} 条被跳过：{error}");

        MarkDirty();
        RebuildSendGrid();
    }

    // ------------------------------------------------------------------
    // 初始化
    // ------------------------------------------------------------------

    private void SeedExampleRows()
    {
        _list.Add(new CanFrame(0x123, false, false, 8, [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88], CanSendType.Normal), 100);
        _list.Add(new CanFrame(0x456, true, false, 8, [0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 0x00, 0x11], CanSendType.Normal), 100);
        _list.Add(new CanFrame(0x7DF, false, false, 8, [0x02, 0x01, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00], CanSendType.Normal), 200);
    }

    private void BuildGrids()
    {
        _dgvSend.CurrentCellDirtyStateChanged += (_, _) =>
        {
            // 让勾选框与间隔格的改动立刻提交，而不是等焦点离开
            if (_dgvSend.IsCurrentCellDirty) _dgvSend.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _dgvSend.CellValueChanged += DgvSend_CellValueChanged;
        _dgvSend.CellDoubleClick += DgvSend_CellDoubleClick;
        _dgvSend.SelectionChanged += DgvSend_SelectionChanged;
    }

    private void WireEvents()
    {
        _btnOpen.Click += (_, _) => OpenDevice();
        _btnClose.Click += (_, _) => CloseDevice();
        _btnClearDevice.Click += (_, _) => ResetUsb();

        _btnSendList.Click += (_, _) => StartListSend();
        _btnStop.Click += (_, _) => StopRun(byUser: true);
        _btnSendFrame.Click += (_, _) => SendSingleFrame();
        _btnUp.Click += (_, _) => MoveRow(-1);
        _btnDown.Click += (_, _) => MoveRow(+1);
        _btnDel.Click += (_, _) => DeleteRow();
        _btnClearList.Click += (_, _) => ClearList();
        _btnSetIntervalAll.Click += (_, _) => SetAllIntervals();

        _edit.BtnApply.Click += (_, _) => ApplyEdit();
        _edit.BtnInsert.Click += (_, _) => InsertRow();
        _edit.BtnAdd.Click += (_, _) => AddRow();
        _edit.BtnDelete.Click += (_, _) => DeleteRow();

        _btnRxWindow.Click += (_, _) => ToggleRxWindow();
        _btnImport.Click += (_, _) => ImportList();
        _btnExport.Click += (_, _) => ExportList();

        // 列表有改动就落盘（防抖 3 秒），另外关窗口时会强制写一次
        _saveTimer.Tick += (_, _) => SaveSessionNow();

        _rdoCan1.CheckedChanged += (_, _) => { if (_rdoCan1.Checked) _tx.Index = CanNative.Channel1; };
        _rdoCan2.CheckedChanged += (_, _) => { if (_rdoCan2.Checked) _tx.Index = CanNative.Channel2; };

        ResizeBegin += (_, _) => _rxForm?.SetMainWindowMoving(true);
        ResizeEnd += (_, _) => _rxForm?.SetMainWindowMoving(false);
        FormClosing += MainForm_FormClosing;
        FormClosed += (_, _) => _uiTimer.Stop();

        // 截图诊断：设了 CANTOOL_SHOT=<路径前缀> 就在指定延时后把主窗口（以及打开的接收窗口）
        // 各自渲染成 PNG 再退出。用 DrawToBitmap 而不是屏幕截图——多显示器 + 不同 DPI 下
        // PrintWindow / CopyFromScreen 会截歪，这个不会。
        if (Environment.GetEnvironmentVariable("CANTOOL_SHOT") is { Length: > 0 } shotPrefix)
        {
            int delay = int.TryParse(Environment.GetEnvironmentVariable("CANTOOL_SHOT_DELAY"), out int d)
                ? d : 6000;
            Shown += (_, _) =>
            {
                var t = new System.Windows.Forms.Timer { Interval = delay };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    Shot(this, shotPrefix + "-main.png");
                    if (_rxForm is { Visible: true }) Shot(_rxForm, shotPrefix + "-rx.png");
                    Application.Exit();
                };
                t.Start();
            };
        }

        // 排查布局用：设了 CANTOOL_DUMP_LAYOUT 就把各控件的实际尺寸写成文件后退出。
        if (Environment.GetEnvironmentVariable("CANTOOL_DUMP_LAYOUT") is { Length: > 0 } dumpPath)
        {
            Shown += (_, _) =>
            {
                var sb = new System.Text.StringBuilder();
                void Dump(Control c, int depth)
                {
                    sb.AppendLine($"{new string(' ', depth * 2)}{c.GetType().Name,-22} " +
                                  $"loc={c.Left},{c.Top} size={c.Width}x{c.Height} " +
                                  $"min={c.MinimumSize.Width}x{c.MinimumSize.Height} " +
                                  $"pref={c.PreferredSize.Width}x{c.PreferredSize.Height} " +
                                  $"dock={c.Dock} autoSize={c.AutoSize}");
                    foreach (Control child in c.Controls) Dump(child, depth + 1);
                }
                Dump(this, 0);
                try { File.WriteAllText(dumpPath, sb.ToString(), System.Text.Encoding.UTF8); } catch { }

                // 同时让窗体自己渲染成 PNG。用 DrawToBitmap 而不是屏幕截图：
                // 多显示器 + 不同 DPI 下 PrintWindow/CopyFromScreen 会截歪，这个不会。
                try
                {
                    using var bmp = new Bitmap(Width, Height);
                    DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                    bmp.Save(Path.ChangeExtension(dumpPath, ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                catch { }

                Close();
            };
        }
    }

    // ------------------------------------------------------------------
    // 设备
    // ------------------------------------------------------------------

    private void OpenDevice()
    {
        if (_device.IsOpen) { Info("设备已经打开了。"); return; }

        uint deviceIndex = (uint)_numDeviceInd.Value;
        bool found;
        string error;
        try
        {
            using (new BusyScope(this))
                found = CanDevice.TryFindDevice(deviceIndex, out error);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Error($"无法扫描适配器。{ex.Message}");
            return;
        }

        if (!found)
        {
            Info(error);
            return;
        }

        using var setup = new CanSetupDialog();
        if (setup.ShowDialog(this) != DialogResult.OK) return;

        bool ok;
        using (new BusyScope(this))
        {
            ok = _device.Open(deviceIndex, setup.Baud, setup.Mode, setup.Filter, ConfirmUsbReset, out error);
        }

        if (!ok)
        {
            Error(error);
            return;
        }

        _tx.Index = _rdoCan2.Checked ? CanNative.Channel2 : CanNative.Channel1;
        if (setup.Mode != 1)
        {
            var scheduler = new SendScheduler(_list, _tx);
            _scheduler = scheduler;
            scheduler.RunFinished += () => BeginInvokeSafe(() => OnRunFinished(scheduler));
            scheduler.DeviceLost += () => BeginInvokeSafe(() => OnDeviceLost("发送"));
            scheduler.FrameTransmitted += OnFrameTransmitted;
        }

        _clock.Reset();
        _pump = new ReceivePump(
            [_device.Channel(CanNative.Channel1), _device.Channel(CanNative.Channel2)],
            _ring,
            _watch,
            _clock);
        _pump.DeviceLost += () => BeginInvokeSafe(() => OnDeviceLost("接收"));

        _lblAppliedBaud.Text = setup.BaudText;
        _lblAppliedMode.Text = setup.ModeText;
        _lblAppliedFilter.Text = setup.FilterText;
        _tips.SetToolTip(_lblAppliedBaud, setup.TimingText);
        _lblBoardInfo.Text = _device.BoardInfoText;
        _lblState.Text = "● 已连接";
        _lblState.ForeColor = Color.SeaGreen;
        _slDevice.Text = "● 已连接";
        _slDevice.ForeColor = Color.SeaGreen;

        UpdateSendControls();
        _btnOpen.Enabled = false;
        _btnClose.Enabled = true;
        _numDeviceInd.Enabled = false;
        _cmbDeviceType.Enabled = false;
        _rdoCan1.Enabled = _rdoCan2.Enabled = false;
        _hintShownForNoAck = false;

        SetHint($"已打开设备，{setup.BaudText}，{setup.ModeText}，{setup.FilterText}。");
    }

    private void CloseDevice()
    {
        StopRun(byUser: false);

        _pump?.Dispose();
        _pump = null;
        _scheduler?.Dispose();
        _scheduler = null;
        _device.Close();
        ClearConnectionSummary();
        _lblState.Text = "● 未连接";
        _lblState.ForeColor = Color.Firebrick;
        _slDevice.Text = "● 未连接";
        _slDevice.ForeColor = Color.Firebrick;

        UpdateSendControls();
        _btnOpen.Enabled = true;
        _btnClose.Enabled = false;
        _numDeviceInd.Enabled = true;
        _cmbDeviceType.Enabled = false;
        _rdoCan1.Enabled = _rdoCan2.Enabled = true;

        SetHint("设备已关闭。");
    }

    private void ClearConnectionSummary()
    {
        _lblAppliedBaud.Text = string.Empty;
        _lblAppliedMode.Text = string.Empty;
        _lblAppliedFilter.Text = string.Empty;
        _lblBoardInfo.Text = string.Empty;
        _tips.SetToolTip(_lblAppliedBaud, null);
    }

    private void ResetUsb()
    {
        if (_device.IsOpen) { Info("请先关闭设备，再复位 USB。"); return; }
        if (!Confirm("将复位 USB 设备，等同于拔插一次。" + Environment.NewLine +
                     "其他正在使用该设备的软件会受影响。继续？")) return;

        UseWaitCursor = true;
        try
        {
            CanDevice.ResetUsb((uint)_numDeviceInd.Value);
            Thread.Sleep(600);
        }
        finally
        {
            UseWaitCursor = false;
        }
        SetHint("USB 已复位，可以重新打开设备了。");
    }

    private bool ConfirmUsbReset(string message)
        => MessageBox.Show(this, message, "打开设备失败",
                           MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private void OnDeviceLost(string who)
    {
        StopRun(byUser: false);
        _pump?.Dispose();
        _pump = null;
        _scheduler?.Dispose();
        _scheduler = null;
        _device.Close();
        ClearConnectionSummary();

        _lblState.Text = "● 设备已断开";
        _lblState.ForeColor = Color.Firebrick;
        _slDevice.Text = "● 设备已断开";
        _slDevice.ForeColor = Color.Firebrick;
        UpdateSendControls();
        _btnOpen.Enabled = true;
        _btnClose.Enabled = false;
        _numDeviceInd.Enabled = true;
        _rdoCan1.Enabled = _rdoCan2.Enabled = true;

        MessageBox.Show(this,
            $"{who}时检测到设备已断开（驱动返回 -1）。\n\n" +
            "请检查 USB 连接，然后重新「打开设备」。",
            "设备已断开", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    // ------------------------------------------------------------------
    // 发送
    // ------------------------------------------------------------------

    private void StartListSend()
    {
        if (_scheduler is not { } scheduler) { Info("请先打开设备。"); return; }
        if (scheduler.IsRunning) return;

        var items = _list.ToArray();
        if (items.Length == 0) { Info("发送列表是空的，先加几行。"); return; }
        if (!items.Any(item => item.Enabled))
        {
            SetHint("请先勾选列表里要发送的帧。");
            return;
        }

        scheduler.ResetCounters();
        foreach (var item in items)
        {
            item.ResetSent();
            item.LastTx = SendItem.LastResult.Unknown;
        }

        var mode = _chkLoopSend.Checked ? SendMode.Loop : SendMode.Once;
        scheduler.StartRun(mode);
        UpdateSendControls();
        SetHint(mode == SendMode.Once ? "正在发送列表一遍…" : "正在按各行周期循环发送…");
    }

    private void StopRun(bool byUser)
    {
        bool wasRunning = _scheduler?.IsRunning ?? false;
        _scheduler?.StopRun();
        UpdateSendControls();

        if (byUser && wasRunning) SetHint("已停止。");
    }

    private void OnRunFinished(SendScheduler scheduler)
    {
        if (!ReferenceEquals(_scheduler, scheduler) || scheduler.IsRunning) return;

        UpdateSendControls();
        SetHint($"列表发送完成，共向驱动提交 {scheduler.SentCount:N0} 帧。");
    }

    /// <summary>将编辑框中的一帧交给发送线程插播。</summary>
    private void SendSingleFrame()
    {
        if (_scheduler is null) { Info("请先打开设备。"); return; }
        if (!_edit.TryGetValues(out var v, out string err)) { _edit.SetHint(err, isError: true); return; }

        _scheduler.Inject(v.ToFrame());
        _edit.SetHint("已提交单帧发送。", isError: false);
    }

    // ------------------------------------------------------------------
    // 列表编辑
    //
    // 「当前编辑哪一行」<b>不缓存</b>，一律现取表格的当前选中行（见 CurrentItem）。
    // 之前缓存过一个 _editTarget 字段，结果「添加一行 → 改数据 → 点更新」会写错行：
    // 添加/重建表格/重选行之间的时序会让那个缓存变脏。现取就没有这类问题，
    // 而且「面板显示的行」和「更新写入的行」永远是同一个。
    // ------------------------------------------------------------------

    /// <summary>当前选中行对应的发送项；没有选中则为 null。</summary>
    private SendItem? CurrentItem => _dgvSend.CurrentRow?.Tag as SendItem;

    private void AddRow()
    {
        if (!_edit.TryGetValues(out var v, out string err)) { _edit.SetHint(err, isError: true); return; }
        var item = _list.Add(v.ToFrame(), v.IntervalMs);
        item.Enabled = v.Enabled;
        MarkDirty();
        RebuildSendGrid();
        SelectRow(item.Id);                 // 选中新行；「更新」认的是选中行，所以紧接着就能改它
        _edit.SetHint($"已添加 #{item.Id}。", isError: false);
    }

    private void InsertRow()
    {
        if (!_edit.TryGetValues(out var v, out string err)) { _edit.SetHint(err, isError: true); return; }

        var current = CurrentItem;
        if (current is null) { AddRow(); return; }

        int after = current.Id;
        var item = _list.InsertAfter(after, v.ToFrame(), v.IntervalMs);
        item.Enabled = v.Enabled;
        MarkDirty();
        RebuildSendGrid();
        SelectRow(item.Id);
        _edit.SetHint($"已在 #{after} 后插入 #{item.Id}。", isError: false);
    }

    /// <summary>
    /// 提交所选行的编辑。发送线程在每次提交报文前读取该行当前的帧内容。
    /// 修改间隔或重新启用会重新开始该行的周期计时。
    /// </summary>
    private void ApplyEdit()
    {
        var item = CurrentItem;
        if (item is null)
        {
            _edit.SetHint("请先在上面的发送列表里点一行选中它，再点「更新」。", isError: true);
            return;
        }
        if (!_edit.TryGetValues(out var v, out string err)) { _edit.SetHint(err, isError: true); return; }

        item.Frame = v.ToFrame();
        item.IntervalMs = v.IntervalMs;
        item.Enabled = v.Enabled;
        MarkDirty();

        RefreshRowText(item);
        _edit.SetHint($"已更新 #{item.Id} @ {DateTime.Now:HH:mm:ss.fff}，下一次发送使用新数据。", isError: false);
    }

    private void DeleteRow()
    {
        var item = CurrentItem;
        if (item is null) { SetHint("请先选中要删除的行。"); return; }

        int id = item.Id;
        _list.Remove(id);
        MarkDirty();
        RebuildSendGrid();
        SetHint($"已删除 #{id}。");
    }

    private void ClearList()
    {
        if (_list.Count == 0) return;
        if (!Confirm($"确定清空发送列表里的 {_list.Count} 行？")) return;
        _list.Clear();
        MarkDirty();
        RebuildSendGrid();
        SetHint("发送列表已清空。");
    }

    private void MoveRow(int delta)
    {
        var item = CurrentItem;
        if (item is null) { SetHint("请先选中要移动的行。"); return; }

        int id = item.Id;
        if (!_list.Move(id, delta)) return;
        MarkDirty();
        RebuildSendGrid();
        SelectRow(id);
    }

    private void SetAllIntervals()
    {
        int v = (int)_numIntervalAll.Value;
        foreach (var it in _list.ToArray())
        {
            it.IntervalMs = v;
            RefreshRowText(it);
        }
        SetHint($"所有行的间隔已设为 {v} ms。");
    }

    // ------------------------------------------------------------------
    // 表格
    // ------------------------------------------------------------------

    private void RebuildSendGrid()
    {
        _suppressCellEvents = true;
        try
        {
            _dgvSend.Rows.Clear();
            var items = _list.ToArray();
            _gridRowCount = items.Length;

            for (int i = 0; i < items.Length; i++)
            {
                var it = items[i];
                int idx = _dgvSend.Rows.Add();
                var row = _dgvSend.Rows[idx];
                row.Tag = it;

                row.Cells[ColSeq].Value = (i + 1).ToString();
                row.Cells[ColEnabled].Value = it.Enabled;
                row.Cells[ColId].Value = it.Frame.IdHex;
                row.Cells[ColExt].Value = it.Frame.Extended;
                row.Cells[ColRtr].Value = it.Frame.Remote;
                row.Cells[ColData].Value = it.Frame.DataHex;
                row.Cells[ColInterval].Value = it.IntervalText;
                row.Cells[ColSendType].Value = it.Frame.SendTypeText;
                row.Cells[ColSent].Value = it.SentText;
                row.Cells[ColStatus].Value = it.StatusText;
                row.Cells[ColData].Style.Font = new Font("Consolas", 9.5f);
                row.Cells[ColId].Style.Font = new Font("Consolas", 9.5f);
            }
        }
        finally
        {
            _suppressCellEvents = false;
        }
    }

    /// <summary>只重写某一行的静态字段（「更新」「统一间隔」用），不重建整张表。</summary>
    private void RefreshRowText(SendItem item)
    {
        foreach (DataGridViewRow row in _dgvSend.Rows)
        {
            if (!ReferenceEquals(row.Tag, item)) continue;
            _suppressCellEvents = true;
            try
            {
                row.Cells[ColId].Value = item.Frame.IdHex;
                row.Cells[ColExt].Value = item.Frame.Extended;
                row.Cells[ColRtr].Value = item.Frame.Remote;
                row.Cells[ColData].Value = item.Frame.DataHex;
                row.Cells[ColInterval].Value = item.IntervalText;
                row.Cells[ColSendType].Value = item.Frame.SendTypeText;
                row.Cells[ColEnabled].Value = item.Enabled;
            }
            finally
            {
                _suppressCellEvents = false;
            }
            return;
        }
    }

    /// <summary>100ms 刷新：只写动态列（已发/状态/高亮），绝不重写 帧ID/数据/间隔/启用。</summary>
    private void RefreshSendGridDynamic()
    {
        if (_dgvSend.Rows.Count != _gridRowCount) return;

        int currentId = _scheduler?.CurrentRowId ?? 0;
        _suppressCellEvents = true;
        try
        {
            for (int i = 0; i < _dgvSend.Rows.Count; i++)
            {
                var row = _dgvSend.Rows[i];
                if (row.Tag is not SendItem item) continue;

                row.Cells[ColSent].Value = item.SentText;
                row.Cells[ColStatus].Value = item.StatusText;
                row.Cells[ColStatus].Style.ForeColor = item.LastTx switch
                {
                    SendItem.LastResult.Dropped => Color.DarkOrange,
                    SendItem.LastResult.Ok => Color.SeaGreen,
                    _ => Color.Gray,
                };

                bool isCurrent = currentId != 0 && item.Id == currentId;
                var want = isCurrent ? Color.FromArgb(214, 240, 214) : Color.Empty;
                if (row.DefaultCellStyle.BackColor != want) row.DefaultCellStyle.BackColor = want;
            }
        }
        finally
        {
            _suppressCellEvents = false;
        }
    }

    private void SelectRow(int id)
    {
        for (int i = 0; i < _dgvSend.Rows.Count; i++)
        {
            if (_dgvSend.Rows[i].Tag is SendItem it && it.Id == id)
            {
                _dgvSend.CurrentCell = _dgvSend.Rows[i].Cells[ColId];
                return;
            }
        }
    }

    /// <summary>
    /// 选中哪一行，编辑面板就跟着显示哪一行，「更新」也写回那一行。
    /// 让选择、显示、写入目标三者始终一致——否则用户会看到面板显示 A 但更新改的是 B。
    /// </summary>
    private void DgvSend_SelectionChanged(object? sender, EventArgs e)
    {
        if (_suppressCellEvents) return;
        var it = CurrentItem;
        if (it is null || !_list.Contains(it)) return;   // 已删除行的残留事件，忽略
        _edit.LoadFrom(it);
    }

    private void DgvSend_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0) return;
        if (_dgvSend.Rows[e.RowIndex].Tag is not SendItem it) return;

        _edit.LoadFrom(it);
        // 双击「间隔」列时直接进编辑态，方便快速改节奏
        var intervalCol = _dgvSend.Columns[ColInterval];
        if (intervalCol is not null && e.ColumnIndex == intervalCol.Index) _dgvSend.BeginEdit(selectAll: true);
    }

    private void DgvSend_CellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_suppressCellEvents || e.RowIndex < 0) return;
        if (_dgvSend.Rows[e.RowIndex].Tag is not SendItem it) return;

        string col = _dgvSend.Columns[e.ColumnIndex].Name;
        var cell = _dgvSend.Rows[e.RowIndex].Cells[e.ColumnIndex];

        if (col == ColEnabled)
        {
            it.Enabled = cell.Value is true;
            MarkDirty();
            if (ReferenceEquals(it, CurrentItem)) _edit.LoadFrom(it);
            return;
        }

        if (col == ColInterval)
        {
            if (!int.TryParse(cell.Value?.ToString(), out int ms) || ms < 0)
            {
                // 非法输入回退到原值，不要把坏数据写进正在跑的调度
                _suppressCellEvents = true;
                cell.Value = it.IntervalText;
                _suppressCellEvents = false;
                SetHint("间隔必须是不小于 0 的整数，已撤销这次修改。");
                return;
            }
            it.IntervalMs = ms;
            MarkDirty();
            if (ReferenceEquals(it, CurrentItem)) _edit.LoadFrom(it);
        }
    }

    // ------------------------------------------------------------------
    // 接收监视独立窗口
    // ------------------------------------------------------------------

    private void ToggleRxWindow()
    {
        if (_rxForm is null)
        {
            _rxForm = new RxForm(_ring, _watch);
            _rxForm.AddToSendListRequested += OnAddReceivedFrameToSendList;
            // 开在发送窗口右边，错开一点，方便双屏直接拖过去
            _rxForm.Location = new Point(Right + 8, Top);
            _rxForm.FormClosed += (_, _) => _rxForm = null;
        }

        if (_rxForm.Visible)
        {
            _rxForm.Hide();
        }
        else
        {
            _rxForm.Show();
            _rxForm.BringToFront();
        }
    }

    /// <summary>
    /// 调度线程上报「刚发出了一帧」。这里只往线程安全的环形缓冲和监视表里写，
    /// <b>绝不碰控件</b>——这个回调跑在调度线程上。
    ///
    /// 时间戳用 <see cref="AdapterClock"/> 合成：适配器的硬件时间戳只在收帧时给出，
    /// 不合成的话发送帧和接收帧会落在两个纪元上、时间列完全对不上。
    /// </summary>
    private void OnFrameTransmitted(CanFrame frame)
    {
        // 未打开接收窗口、或用户把「显示本机发送」关掉了，就不录——省得发送帧把接收帧挤出缓冲
        if (_rxForm is not { CaptureTxFrames: true }) return;

        var rx = new RxFrame(frame, _clock.Synthesize(), _tx.Index, FrameDirection.Tx);
        _ring.Add(rx);
        _watch.Observe(rx);
    }

    /// <summary>接收窗口里右键「加入发送列表」。间隔用它的实际值——资料附件14 的「抓包 → 回放」工作流。</summary>
    private void OnAddReceivedFrameToSendList(CanFrame frame, int intervalMs)
    {
        var item = _list.Add(frame, intervalMs);
        MarkDirty();
        RebuildSendGrid();
        SelectRow(item.Id);
        _edit.LoadFrom(item);
        SetHint($"已把接收帧 0x{frame.IdHex} 加进发送列表，间隔取实际值 {intervalMs} ms。");
    }

    // ------------------------------------------------------------------
    // 定时刷新（唯一的 UI 刷新驱动）
    // ------------------------------------------------------------------

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        RefreshSendGridDynamic();

        // 接收表格的刷新由 RxForm 自己的定时器负责，这里只更新状态栏计数
        var s = _scheduler;
        _slSent.Text = $"已发 {(s?.SentCount ?? 0):N0}";
        _slDropped.Text = $"丢弃 {(s?.DroppedCount ?? 0):N0}";
        _slRx.Text = $"接收 {_ring.Total:N0}";
        _slLate.Text = $"错过周期 {(s?.LateCycleCount ?? 0):N0}";

        _slDropped.ForeColor = (s?.DroppedCount ?? 0) > 0 ? Color.DarkOrange : SystemColors.ControlText;
        _slLate.ForeColor = (s?.LateCycleCount ?? 0) > 0 ? Color.DarkOrange : SystemColors.ControlText;

        WarnIfNoAck(s);
    }

    /// <summary>
    /// 坑 13：空总线上只有单节点时无法 ACK，SendType=0 下驱动会重发满 1 秒、
    /// VCI_Transmit 一直返回 0，看起来像程序坏了。识别这个模式并给出可操作的提示。
    /// </summary>
    private void WarnIfNoAck(SendScheduler? s)
    {
        if (s is null || _hintShownForNoAck) return;

        // 只在"一发就连着丢、而且一条都没收到"时提示。
        // 加了 _ring.Total > 0 的判断是为了避免总线上本来就有正常流量时误报。
        if (s.ConsecutiveDrops < 5 || _ring.Total > 0) return;

        _hintShownForNoAck = true;
        _slHint.Text = "连发失败：检查是否单节点无 ACK / 缺 120Ω 终端电阻 / 波特率不一致（可先用「自测(回环)」验证）";
        _slHint.ForeColor = Color.Firebrick;
    }

    private void SetHint(string text)
    {
        _slHint.Text = text;
        _slHint.ForeColor = SystemColors.ControlText;
    }

    // ------------------------------------------------------------------
    // 关闭
    // ------------------------------------------------------------------

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_scheduler is null && _pump is null && !_device.IsOpen) return;

        // 先停线程再关设备，顺序不能反。两个线程都是 IsBackground，
        // 即使驱动调用卡死也不会吊住进程。
        _uiTimer.Stop();
        StopRun(byUser: false);

        // 关窗口时强制落盘一次，别指望防抖定时器还来得及跑
        _saveTimer.Stop();
        SaveSessionNow();

        // 接收窗口先关掉，否则主窗口关了它还留着，进程退不出去
        if (_rxForm is not null)
        {
            _rxForm.CloseForReal();
            _rxForm = null;
        }

        _pump?.Dispose();
        _pump = null;
        _scheduler?.Dispose();
        _scheduler = null;
        _device.Close();
    }

    // ------------------------------------------------------------------
    // 辅助
    // ------------------------------------------------------------------

    private void UpdateSendControls()
    {
        bool connected = _scheduler is not null;
        bool running = _scheduler?.IsRunning == true;
        _chkLoopSend.Enabled = !running;
        _btnSendList.Enabled = connected && !running;
        _btnStop.Enabled = running;
        _btnSendFrame.Enabled = connected;
        _btnClearList.Enabled = !running;
    }

    private void BeginInvokeSafe(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch (ObjectDisposedException) { }
    }

    private static void Shot(Form f, string path)
    {
        try
        {
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch { /* 诊断功能，失败就算了 */ }
    }

    private void Info(string text)
        => MessageBox.Show(this, text, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void Error(string text)
        => MessageBox.Show(this, text, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);

    private bool Confirm(string text)
        => MessageBox.Show(this, text, "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    /// <summary>把光标切成等待态，作用域结束自动还原。</summary>
    private sealed class BusyScope : IDisposable
    {
        private readonly Form _form;
        private readonly Cursor _old;
        public BusyScope(Form form)
        {
            _form = form;
            _old = form.Cursor;
            form.Cursor = Cursors.WaitCursor;
            form.Enabled = false;
            form.Refresh();   // 让等待光标真的显示出来
        }
        public void Dispose()
        {
            _form.Enabled = true;
            _form.Cursor = _old;
        }
    }
}
