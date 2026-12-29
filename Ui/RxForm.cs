using System.Diagnostics;
using CanTool.Core;

namespace CanTool.Ui;

/// <summary>
/// 接收监视独立窗口。可以拖到第二个显示器、随意调整大小，发送窗口完全不动。
///
/// 两种视图：
///   滚动列表 —— 每一帧一行，最新的在最后（原来的那个）
///   ID 监视  —— 每个 ID 一行，变化字节标红，静默时整行逐渐变淡。
/// </summary>
internal sealed class RxForm : Form
{
    private const string ColRxSeq = "colRxSeq";
    private const string ColRxTime = "colRxTime";
    private const string ColRxCh = "colRxCh";
    private const string ColRxDir = "colRxDir";
    private const string ColRxId = "colRxId";
    private const string ColRxExt = "colRxExt";
    private const string ColRxRtr = "colRxRtr";
    private const string ColRxDlc = "colRxDlc";
    private const string ColRxData = "colRxData";

    private const string ColWId = "colWId";
    private const string ColWCh = "colWCh";
    private const string ColWDir = "colWDir";
    private const string ColWExt = "colWExt";
    private const string ColWRtr = "colWRtr";
    private const string ColWDlc = "colWDlc";
    private const string ColWData = "colWData";
    private const string ColWPeriod = "colWPeriod";
    private const string ColWCount = "colWCount";
    private const string ColWSilent = "colWSilent";

    private const int FadedShade = 255;
    private static readonly long FadeStartTicks = PreciseWait.MsToTicks(1000);
    private static readonly long FadeEndTicks = PreciseWait.MsToTicks(3000);
    private static readonly Color FadedChangedColor = Color.FromArgb(255, 150, 150);

    private readonly RxRingBuffer _ring;
    private readonly IdWatchTable _watch;

    private readonly RadioButton _rdoWatch = new();
    private readonly RadioButton _rdoScroll = new();
    private readonly CheckBox _chkPause = new();
    private readonly CheckBox _chkAutoScroll = new();
    private readonly CheckBox _chkShowTx = new();
    private readonly Button _btnClear = new();
    private readonly Label _lblCount = new();

    private readonly DataGridView _dgvScroll = new();
    private readonly DataGridView _dgvWatch = new();

    private readonly ContextMenuStrip _cms = new();
    private readonly ToolStripMenuItem _miAddToSend = new();
    private readonly ToolStripMenuItem _miCopyData = new();

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    private readonly System.Windows.Forms.Timer _fadeTimer = new() { Interval = 50 };

    private IdWatchEntry[] _watchSnapshot = [];
    private int _watchDataColIndex;
    private int _watchSilentColIndex;
    private int _watchCharWidth;
    private Font? _dataFont;
    private int _gridDpi = 96;
    private long _lastWatchRefreshTicks;
    private long _watchPaintTicks;
    private bool _watchRestyle = true;
    private long _lastScrollTotal = -1;
    private bool _scrollToLatest;
    private (long Total, int Ids, int Overflowed)? _lastStatusCounts;
    private bool _moving;
    private bool _mainWindowMoving;

    /// <summary>「加入发送列表」被点击。参数是帧和它的实际时间间隔（ms）。</summary>
    internal event Action<CanFrame, int>? AddToSendListRequested;

    /// <summary>
    /// 是否把本机发送的帧也录进监视里。主窗口在调度线程收到已发送事件时查这个值。
    /// 做成"录不录"而不是"显不显"：不看的时候没必要占环形缓冲的位置把接收帧挤出去。
    /// </summary>
    private volatile bool _captureTxFrames;

    internal bool CaptureTxFrames => _captureTxFrames;

    private bool CanRefresh => Visible && WindowState != FormWindowState.Minimized
                               && !_chkPause.Checked && !_moving && !_mainWindowMoving;

    private bool _allowClose;

    internal RxForm(RxRingBuffer ring, IdWatchTable watch)
    {
        _ring = ring;
        _watch = watch;

        Build();
        _timer.Tick += (_, _) => Refresh1();
        _fadeTimer.Tick += (_, _) => AnimateWatch();
        VisibleChanged += (_, _) =>
        {
            UpdateCaptureTx();
            UpdateRefreshTimer();
        };
        Resize += (_, _) => UpdateRefreshTimer();
        ResizeBegin += (_, _) =>
        {
            _moving = true;
            UpdateRefreshTimer();
        };
        ResizeEnd += (_, _) =>
        {
            _moving = false;
            UpdateRefreshTimer();
        };
        _chkPause.CheckedChanged += (_, _) => UpdateRefreshTimer();
        _chkShowTx.CheckedChanged += (_, _) => UpdateCaptureTx();
    }

    internal void SetMainWindowMoving(bool moving)
    {
        _mainWindowMoving = moving;
        UpdateRefreshTimer();
    }

    private void UpdateCaptureTx() => _captureTxFrames = Visible && _chkShowTx.Checked;

    private void UpdateRefreshTimer()
    {
        bool refresh = CanRefresh;
        if (!refresh) _fadeTimer.Stop();
        if (_timer.Enabled == refresh) return;
        if (refresh)
        {
            _timer.Start();
            Refresh1();
        }
        else
        {
            _timer.Stop();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Stop();
            _fadeTimer.Stop();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _captureTxFrames = false;
            _timer.Dispose();
            _fadeTimer.Dispose();
            _dataFont?.Dispose();
        }
    }

    /// <summary>真正的关闭只由主窗口发起；用户点 × 只是隐藏，保留监视表状态。</summary>
    internal void CloseForReal()
    {
        _allowClose = true;
        Close();
    }

    // ------------------------------------------------------------------

    protected override void OnLoad(EventArgs e)
    {
        // 首次打开时保留主窗口指定的位置，放不下时移回所在屏幕的工作区。
        var area = Screen.FromControl(this).WorkingArea;
        var min = LogicalToDeviceUnits(new Size(620, 320));
        MinimumSize = new Size(Math.Min(min.Width, area.Width), Math.Min(min.Height, area.Height));
        int width = Math.Min(Width, area.Width);
        int height = Math.Min(Height, area.Height);
        Bounds = new Rectangle(Math.Clamp(Left, area.Left, area.Right - width),
            Math.Clamp(Top, area.Top, area.Bottom - height), width, height);
        base.OnLoad(e);
    }

    private void Build()
    {
        SuspendLayout();
        Text = "接收监视  —  两路通道";
        StartPosition = FormStartPosition.Manual;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1060, 640);
        ShowInTaskbar = true;

        // Dock=Top + AutoSize 而且是<b>顶层</b>控件（外面没有 AutoSize 父容器），
        // 这样控件多到一行放不下时会自己换行长高，而不是把最右边的内容裁掉。
        var tool = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(6, 4, 6, 2),
        };

        _rdoWatch.Text = "ID 监视";
        _rdoWatch.Checked = true;
        _rdoWatch.AutoSize = true;
        _rdoWatch.Margin = new Padding(4, 3, 8, 3);
        _rdoScroll.Text = "滚动列表";
        _rdoScroll.AutoSize = true;
        _rdoScroll.Margin = new Padding(0, 3, 14, 3);

        _chkPause.Text = "暂停刷新";
        _chkPause.AutoSize = true;
        _chkPause.Margin = new Padding(4, 3, 12, 3);

        _chkAutoScroll.Text = "自动滚动";
        _chkAutoScroll.Checked = true;
        _chkAutoScroll.AutoSize = true;
        _chkAutoScroll.Margin = new Padding(4, 3, 12, 3);

        _chkShowTx.Text = "显示本机发送";
        _chkShowTx.Checked = true;
        _chkShowTx.AutoSize = true;
        _chkShowTx.Margin = new Padding(4, 3, 12, 3);

        _btnClear.Text = "清空";
        _btnClear.AutoSize = true;
        _btnClear.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _btnClear.MinimumSize = new Size(62, 27);
        _btnClear.Margin = new Padding(2, 2, 12, 2);

        var tips = new ToolTip();
        tips.SetToolTip(_chkPause, "只冻结界面刷新，接收线程照常写缓冲，不丢数据。");
        tips.SetToolTip(_chkShowTx,
            "把本机发出去的帧也录进监视里，方向列标为「发送」。\n" +
            "关掉之后只显示总线上收到的帧，省得发送帧把接收帧挤出缓冲。\n" +
            "同一个 ID 的发送和接收会分开显示，方便查看各自的周期和数据。");
        tips.SetToolTip(_rdoWatch, "每个 ID 一行，变化字节标红。静默时逐渐变淡，收到新帧后恢复颜色。");

        _lblCount.AutoSize = true;
        _lblCount.ForeColor = Color.DimGray;
        _lblCount.Margin = new Padding(6, 3, 3, 3);

        tool.Controls.AddRange([_rdoWatch, _rdoScroll, _chkShowTx, _chkPause, _chkAutoScroll, _btnClear, _lblCount]);
        foreach (Control control in tool.Controls) control.Anchor = AnchorStyles.Left;

        BuildScrollGrid();
        BuildWatchGrid();

        var host = new Panel { Dock = DockStyle.Fill };
        host.Controls.Add(_dgvWatch);
        host.Controls.Add(_dgvScroll);

        var hint = new Label
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Text = "右键某一行 → 加入发送列表（带去它的实际时间间隔）",
            ForeColor = Color.DimGray,
            Padding = new Padding(8, 4, 8, 4),
        };

        Controls.Add(host);
        Controls.Add(tool);
        Controls.Add(hint);

        BuildMenu();

        _rdoWatch.CheckedChanged += (_, _) => { if (_rdoWatch.Checked) ApplyView(); };
        _rdoScroll.CheckedChanged += (_, _) => { if (_rdoScroll.Checked) ApplyView(); };
        _chkAutoScroll.CheckedChanged += (_, _) => _scrollToLatest = _chkAutoScroll.Checked;
        _btnClear.Click += (_, _) =>
        {
            _ring.Clear();
            _watch.Clear();
            _watchSnapshot = [];
            _fadeTimer.Stop();
            _lastScrollTotal = -1;
            _dgvScroll.RowCount = 0;
            _dgvWatch.RowCount = 0;
            UpdateCountLabel(0, 0, 0);
        };

        FormClosing += (_, e) =>
        {
            if (!_allowClose) { e.Cancel = true; Hide(); }
        };

        ApplyView();
        ResumeLayout(performLayout: true);

        UpdateGridMetrics();
        FontChanged += (_, _) => UpdateGridMetrics();
    }

    private void ApplyView()
    {
        _dgvWatch.Visible = _rdoWatch.Checked;
        _dgvScroll.Visible = _rdoScroll.Checked;
        _chkAutoScroll.Enabled = _rdoScroll.Checked;
        _scrollToLatest = _rdoScroll.Checked;
        if (_rdoScroll.Checked) _fadeTimer.Stop();
        Refresh1();
    }

    private static void ConfigureGrid(DataGridView grid, params (string Name, string Header, int Width)[] columns)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        grid.AutoGenerateColumns = false;
        grid.VirtualMode = true; // 满载时每秒几千帧，保持虚拟模式。
        grid.BackgroundColor = SystemColors.Window;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.RowHeightInfoNeeded += (_, e) => e.Height = grid.RowTemplate.Height;

        foreach (var (name, header, width) in columns)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                Width = width,
                AutoSizeMode = name is ColRxData or ColWData
                    ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            });
        }
    }

    private void UpdateGridMetrics()
    {
        // 虚拟表格只在字体或 DPI 改变时重算尺寸，不在刷新时遍历报文。
        var font = new Font("Consolas", Font.SizeInPoints * (9.5f / 9f));
        int rowHeight = Math.Max(Font.Height, font.Height) + LogicalToDeviceUnits(7);
        int dataWidth = TextRenderer.MeasureText("FF FF FF FF FF FF FF FF", font).Width + LogicalToDeviceUnits(10);
        foreach (var grid in new[] { _dgvScroll, _dgvWatch })
        {
            grid.ColumnHeadersDefaultCellStyle.Font = Font;
            grid.DefaultCellStyle.Font = font;
            grid.RowTemplate.Height = rowHeight;
            if (grid.RowCount > 0) grid.UpdateRowHeightInfo(0, true);

            foreach (DataGridViewColumn column in grid.Columns)
            {
                int header = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, true);
                if (column.AutoSizeMode == DataGridViewAutoSizeColumnMode.Fill)
                {
                    column.MinimumWidth = Math.Max(header, dataWidth);
                    continue;
                }

                // 同步缩放用户手动调整过的列宽，表头始终保留一行所需的宽度。
                int width = (int)Math.Round(column.Width * (double)DeviceDpi / _gridDpi);
                column.MinimumWidth = Math.Max(2, header);
                column.Width = Math.Clamp(width, column.MinimumWidth, 65536);
            }
        }
        _gridDpi = DeviceDpi;
        _watchCharWidth = 0;
        _dataFont?.Dispose();
        _dataFont = font;
    }

    private void BuildScrollGrid()
    {
        var g = _dgvScroll;
        g.Visible = false;
        ConfigureGrid(g,
            (ColRxSeq, "#", 58),
            (ColRxTime, "时间 (ms)", 106),
            (ColRxDir, "方向", 56),
            (ColRxCh, "通道", 56),
            (ColRxId, "帧 ID", 92),
            (ColRxExt, "扩展", 56),
            (ColRxRtr, "远程", 56),
            (ColRxDlc, "DLC", 48),
            (ColRxData, "数据 (HEX)", 240));

        g.CellValueNeeded += DgvScroll_CellValueNeeded;
        g.MouseDown += Grid_MouseDown;
    }

    private void BuildWatchGrid()
    {
        var g = _dgvWatch;
        ConfigureGrid(g,
            (ColWId, "帧 ID", 100),
            (ColWDir, "方向", 60),
            (ColWCh, "通道", 56),
            (ColWExt, "格式", 60),
            (ColWRtr, "类型", 60),
            (ColWDlc, "DLC", 48),
            (ColWData, "数据 (HEX)", 250),
            (ColWPeriod, "周期 ms", 74),
            (ColWCount, "计数", 76),
            (ColWSilent, "静默 ms", 78));

        _watchDataColIndex = g.Columns[ColWData]!.Index;
        _watchSilentColIndex = g.Columns[ColWSilent]!.Index;

        g.FontChanged += (_, _) => _watchCharWidth = 0;
        g.DpiChangedAfterParent += (_, _) => _watchCharWidth = 0;
        g.CellValueNeeded += DgvWatch_CellValueNeeded;
        g.CellFormatting += DgvWatch_CellFormatting;
        g.CellPainting += DgvWatch_CellPainting;
        g.MouseDown += Grid_MouseDown;
    }

    private void BuildMenu()
    {
        _miAddToSend.Text = "加入发送列表（用它的实际时间间隔）";
        _miCopyData.Text = "复制数据(HEX)";
        _cms.Items.AddRange([_miAddToSend, _miCopyData]);
        _cms.Opening += (_, _) =>
        {
            bool has = CurrentFrame() is not null;
            _miAddToSend.Enabled = has;
            _miCopyData.Enabled = has;
        };
        _cms.ItemClicked += Cms_ItemClicked;
    }

    // ------------------------------------------------------------------

    private void Grid_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || sender is not DataGridView g) return;
        var hit = g.HitTest(e.X, e.Y);
        if (hit.RowIndex >= 0) g.CurrentCell = g.Rows[hit.RowIndex].Cells[Math.Max(0, hit.ColumnIndex)];
    }

    /// <summary>当前选中的那一帧（两种视图都支持）。</summary>
    private (CanFrame Frame, int Index)? CurrentFrame()
    {
        if (_rdoWatch.Checked)
        {
            int i = _dgvWatch.CurrentRow?.Index ?? -1;
            if (i < 0 || i >= _watchSnapshot.Length) return null;
            var e = _watchSnapshot[i];
            return (new CanFrame(e.Id, e.Extended, e.Remote, e.Dlc, e.Data, CanSendType.Normal), i);
        }

        int j = _dgvScroll.CurrentRow?.Index ?? -1;
        var rx = j >= 0 ? _ring.At(j) : null;
        return rx is null ? null : (rx.Frame, j);
    }

    private void Cms_ItemClicked(object? sender, ToolStripItemClickedEventArgs e)
    {
        var cur = CurrentFrame();
        if (cur is null) return;

        if (e.ClickedItem == _miCopyData)
        {
            try { Clipboard.SetText(cur.Value.Frame.DataHex); } catch { /* 剪贴板被别的进程占着 */ }
            return;
        }

        if (e.ClickedItem != _miAddToSend) return;

        // 间隔取该帧与前一帧的实际时间差——「抓包 → 回放」那个工作流
        int interval = 100;
        if (_rdoScroll.Checked)
        {
            var prev = _ring.At(cur.Value.Index - 1);
            var now = _ring.At(cur.Value.Index);
            // 两个都是未校准的发送帧（时间戳为 0）时算不出差值，保持默认间隔
            if (prev is not null && now is not null && prev.TimeStampRaw > 0 && now.TimeStampRaw > 0)
            {
                double delta = (now.TimeStampRaw - prev.TimeStampRaw) * 0.1;
                if (delta > 0) interval = Math.Max(1, (int)Math.Round(delta));
            }
        }
        else if (cur.Value.Index >= 0 && cur.Value.Index < _watchSnapshot.Length)
        {
            double p = _watchSnapshot[cur.Value.Index].PeriodMs;
            if (p > 0) interval = Math.Max(1, (int)Math.Round(p));
        }

        AddToSendListRequested?.Invoke(cur.Value.Frame.WithSendType(CanSendType.Normal), interval);
    }

    // ------------------------------------------------------------------

    private void Refresh1()
    {
        if (!CanRefresh) return;

        long total = _ring.Total;
        int idCount = _watch.Count;
        if (_rdoScroll.Checked)
            RefreshScroll(total);
        else
            RefreshWatch(idCount);

        UpdateCountLabel(total, idCount, _watch.Overflowed);
    }

    private void RefreshScroll(long total)
    {
        if (total == _lastScrollTotal && !_scrollToLatest) return;

        int count = _ring.Count;
        if (_dgvScroll.RowCount != count)
            _dgvScroll.RowCount = count;

        // 缓冲区填满后行数不再增长，新报文仍会替换旧行。
        if (total != _lastScrollTotal)
            _dgvScroll.Invalidate();

        if (_chkAutoScroll.Checked && count > 0 && _dgvScroll.FirstDisplayedScrollingRowIndex != count - 1)
        {
            try { _dgvScroll.FirstDisplayedScrollingRowIndex = count - 1; }
            catch (InvalidOperationException) { }
        }

        _lastScrollTotal = total;
        _scrollToLatest = false;
    }

    private void RefreshWatch(int idCount)
    {
        if (idCount != _watchSnapshot.Length)
        {
            _watchSnapshot = _watch.Snapshot();
            _dgvWatch.RowCount = _watchSnapshot.Length;
            _watchRestyle = true;
        }

        long now = Stopwatch.GetTimestamp();
        RefreshWatchRows(now, refreshData: true);
        _lastWatchRefreshTicks = now;
    }

    private void AnimateWatch()
    {
        if (CanRefresh && _rdoWatch.Checked)
            RefreshWatchRows(Stopwatch.GetTimestamp(), refreshData: false);
    }

    private void RefreshWatchRows(long now, bool refreshData)
    {
        long previousPaint = _watchPaintTicks;
        _watchPaintTicks = now;
        bool restyle = _watchRestyle;
        _watchRestyle = false;
        if (restyle) _dgvWatch.Invalidate();

        bool animating = false;
        int first = _dgvWatch.FirstDisplayedScrollingRowIndex;
        if (first >= 0)
        {
            int end = Math.Min(_watchSnapshot.Length, first + _dgvWatch.DisplayedRowCount(includePartialRow: true));
            for (int i = first; i < end; i++)
            {
                long seen = Volatile.Read(ref _watchSnapshot[i].LastSeenTicks);
                bool newData = seen > _lastWatchRefreshTicks;
                if (newData && !refreshData) continue;

                long silentTicks = now - seen;
                int shade = WatchShade(silentTicks);
                animating |= silentTicks >= FadeStartTicks && shade < FadedShade;
                if (!restyle && (newData || shade != WatchShade(previousPaint - seen)))
                    _dgvWatch.InvalidateRow(i);
            }

            // 静默时间和数据仍按原来的刷新节奏更新。
            if (refreshData && !restyle)
                _dgvWatch.InvalidateColumn(_watchSilentColIndex);
        }

        if (_fadeTimer.Enabled != animating) _fadeTimer.Enabled = animating;
    }

    private void UpdateCountLabel(long total, int ids, int overflowed)
    {
        var counts = (total, ids, overflowed);
        if (counts == _lastStatusCounts) return;

        _lblCount.Text = $"接收 {total:N0} 帧   ID {ids:N0} 个" +
                         (overflowed > 0 ? $"（{overflowed} 个 ID 超出上限被忽略）" : "");
        _lastStatusCounts = counts;
    }

    // ---- 滚动列表 ----

    private void DgvScroll_CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        var rx = _ring.At(e.RowIndex);
        if (rx is null) { e.Value = string.Empty; return; }

        var f = rx.Frame;
        e.Value = _dgvScroll.Columns[e.ColumnIndex]!.Name switch
        {
            ColRxSeq => (e.RowIndex + 1).ToString(),
            ColRxTime => rx.TimeMsText,
            ColRxDir => rx.DirectionText,
            ColRxCh => rx.ChannelText,
            ColRxId => f.IdHex,
            ColRxExt => f.Extended ? "扩展" : "标准",
            ColRxRtr => f.Remote ? "远程" : "数据",
            ColRxDlc => f.Dlc.ToString(),
            ColRxData => f.DataHex,
            _ => string.Empty,
        };
    }

    // ---- ID 监视 ----

    private static int WatchShade(long silentTicks)
    {
        if (silentTicks <= FadeStartTicks) return 0;
        if (silentTicks >= FadeEndTicks) return FadedShade;
        return (int)((silentTicks - FadeStartTicks) * FadedShade / (FadeEndTicks - FadeStartTicks));
    }

    private static Color Blend(Color start, Color end, int shade)
    {
        if (shade <= 0) return start;
        if (shade >= FadedShade) return end;
        int original = FadedShade - shade;
        return Color.FromArgb(
            (start.R * original + end.R * shade) / FadedShade,
            (start.G * original + end.G * shade) / FadedShade,
            (start.B * original + end.B * shade) / FadedShade);
    }

    private void DgvWatch_CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _watchSnapshot.Length) { e.Value = string.Empty; return; }
        var w = _watchSnapshot[e.RowIndex];

        e.Value = _dgvWatch.Columns[e.ColumnIndex]!.Name switch
        {
            ColWId => HexUtil.FormatId(w.Id, w.Extended),
            ColWDir => w.IsTx ? "发送" : "接收",
            ColWCh => w.Channel == 0 ? "CAN1" : "CAN2",
            ColWExt => w.Extended ? "扩展" : "标准",
            ColWRtr => w.Remote ? "远程" : "数据",
            ColWDlc => w.Dlc.ToString(),
            ColWPeriod => w.PeriodMs > 0 ? w.PeriodMs.ToString("N1") : "–",
            ColWCount => w.Count.ToString("N0"),
            ColWSilent => ((Stopwatch.GetTimestamp() - w.LastSeenTicks) * 1000.0 / Stopwatch.Frequency)
                          .ToString("N0"),
            ColWData => HexUtil.Format(w.Data, w.Dlc),
            _ => string.Empty,
        };
    }

    /// <summary>按静默时长设置整行文字颜色。</summary>
    private void DgvWatch_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _watchSnapshot.Length) return;
        var w = _watchSnapshot[e.RowIndex];
        int shade = WatchShade(_watchPaintTicks - w.LastSeenTicks);
        var style = e.CellStyle;
        style.ForeColor = Blend(SystemColors.ControlText, Color.Silver, shade);

        // 选中时仍保留高对比的文字，只做较轻的渐淡。
        var selection = _dgvWatch.DefaultCellStyle;
        style.SelectionForeColor = Blend(selection.SelectionForeColor, selection.SelectionBackColor, shade / 3);
    }

    private void DgvWatch_CellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex != _watchDataColIndex || (uint)e.RowIndex >= (uint)_watchSnapshot.Length ||
            e.FormattedValue is not string data || data.Length == 0 || e.Graphics is not Graphics graphics)
            return;

        var row = _watchSnapshot[e.RowIndex];
        var style = e.CellStyle ?? _dgvWatch.DefaultCellStyle;
        var font = style.Font ?? _dgvWatch.Font;
        bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
        Color normal = selected ? style.SelectionForeColor : style.ForeColor;
        int shade = WatchShade(_watchPaintTicks - row.LastSeenTicks);
        Color changed = Blend(Color.Red, FadedChangedColor, shade);

        if (_watchCharWidth == 0)
            _watchCharWidth = TextRenderer.MeasureText(graphics, "0", font, Size.Empty, TextFormatFlags.NoPadding).Width;

        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix
                                      | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter
                                      | TextFormatFlags.PreserveGraphicsClipping;

        // 相邻的同色字节一起绘制，数据没变化时只需画一次。
        int count = (data.Length + 1) / 3;
        int first = 0;
        while (first < count)
        {
            bool highlight = row.Changed[first];
            int end = first + 1;
            while (end < count && row.Changed[end] == highlight)
                end++;

            int offset = first * 3;
            int left = e.CellBounds.Left + LogicalToDeviceUnits(3) + offset * _watchCharWidth;
            if (left >= e.CellBounds.Right) break;

            var bounds = Rectangle.FromLTRB(left, e.CellBounds.Top, e.CellBounds.Right, e.CellBounds.Bottom);
            TextRenderer.DrawText(graphics, data.AsSpan(offset, (end - first) * 3 - 1), font, bounds,
                highlight ? changed : normal, flags);
            first = end;
        }

        e.Handled = true;
    }
}
