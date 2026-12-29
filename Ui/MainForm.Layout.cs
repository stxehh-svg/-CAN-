namespace CanTool.Ui;

// 控件构造。手写而不用 .Designer.cs：布局密集且以 TableLayoutPanel 为主，
// Designer 文件加手工改动会成倍增加审阅成本。
//
// 接收监视不在本窗口里——它是独立的 RxForm，可以从这里打开/关闭。

internal sealed partial class MainForm
{
    // ---- 设备连接 ----
    private readonly ComboBox _cmbDeviceType = new();
    private readonly NumericUpDown _numDeviceInd = new();
    private readonly Label _lblAppliedBaud = new();
    private readonly Label _lblAppliedMode = new();
    private readonly Label _lblAppliedFilter = new();
    private readonly RadioButton _rdoCan1 = new();
    private readonly RadioButton _rdoCan2 = new();
    private readonly Button _btnOpen = new();
    private readonly Button _btnClose = new();
    private readonly Button _btnClearDevice = new();
    private readonly Button _btnRxWindow = new();
    private readonly Label _lblBoardInfo = new();
    private readonly Label _lblState = new();

    // ---- 发送列表 ----
    private readonly DataGridView _dgvSend = new();
    private readonly CheckBox _chkLoopSend = new();
    private readonly Button _btnSendList = new();
    private readonly Button _btnStop = new();
    private readonly Button _btnSendFrame = new();
    private readonly Button _btnUp = new();
    private readonly Button _btnDown = new();
    private readonly Button _btnDel = new();
    private readonly Button _btnClearList = new();
    private readonly NumericUpDown _numIntervalAll = new();
    private readonly Button _btnSetIntervalAll = new();
    private readonly Button _btnImport = new();
    private readonly Button _btnExport = new();

    // ---- 帧编辑 ----
    private readonly FrameEditPanel _edit = new();

    // ---- 状态栏 ----
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _slDevice = new();
    private readonly ToolStripStatusLabel _slSent = new();
    private readonly ToolStripStatusLabel _slDropped = new();
    private readonly ToolStripStatusLabel _slRx = new();
    private readonly ToolStripStatusLabel _slLate = new();
    private readonly ToolStripStatusLabel _slHint = new();

    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 100 };

    /// <summary>列表有改动、待落盘。用防抖定时器写，避免连点「更新」时疯狂写盘。</summary>
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 3000 };
    private bool _dirty;

    private readonly ToolTip _tips = new();

    private void BuildLayout()
    {
        SuspendLayout();

        Text = "CAN 发送列表上位机  —  CANalyst-II / USBCAN-2A/2C";
        StartPosition = FormStartPosition.CenterScreen;
        // 手写布局以 96 DPI 为基准，缩放由 WinForms 统一处理。
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1180, 740);

        var root = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(6, 9, 6, 0),
        };
        root.Controls.Add(BuildMiddleArea());
        root.Controls.Add(BuildConnectionGroup());

        Controls.Add(root);
        Controls.Add(_status);

        BuildStatusStrip();
        BuildGrids();
        ConfigureDisplayFonts();

        _uiTimer.Tick += UiTimer_Tick;

        ResumeLayout(performLayout: true);
    }

    // ------------------------------------------------------------------

    protected override void OnLoad(EventArgs e)
    {
        // 缩放后的初始窗口连同标题栏和边框都要放得进工作区。
        var area = Screen.FromControl(this).WorkingArea;
        var min = LogicalToDeviceUnits(new Size(800, 420));
        MinimumSize = new Size(Math.Min(min.Width, area.Width), Math.Min(min.Height, area.Height));
        if (!area.Contains(Bounds))
        {
            int width = Math.Min(Width, area.Width);
            int height = Math.Min(Height, area.Height);
            Bounds = new Rectangle(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2,
                width, height);
        }
        base.OnLoad(e);
    }

    private void ConfigureDisplayFonts()
    {
        // 自定义的等宽和粗体字体不会继承窗体字号。换屏时统一更新，表格按列共享字体。
        Font? hex = null, bold = null;
        void ApplyFonts()
        {
            var nextHex = new Font("Consolas", Font.SizeInPoints * (9.5f / 9f));
            var nextBold = new Font(Font, FontStyle.Bold);
            _lblState.Font = nextBold;
            _edit.SetDisplayFonts(nextHex, nextBold);
            _dgvSend.Columns[ColId]!.DefaultCellStyle.Font = nextHex;
            _dgvSend.Columns[ColData]!.DefaultCellStyle.Font = nextHex;
            int rowHeight = Math.Max(Font.Height, nextHex.Height) + LogicalToDeviceUnits(7);
            _dgvSend.RowTemplate.Height = rowHeight;
            foreach (DataGridViewRow row in _dgvSend.Rows) row.Height = rowHeight;

            hex?.Dispose();
            bold?.Dispose();
            hex = nextHex;
            bold = nextBold;
        }

        ApplyFonts();
        FontChanged += (_, _) => ApplyFonts();
        Disposed += (_, _) =>
        {
            hex?.Dispose();
            bold?.Dispose();
        };
    }

    private GroupBox BuildConnectionGroup()
    {
        var box = new GroupBox
        {
            Text = "设备连接",
            Dock = DockStyle.Top,
            Padding = new Padding(8, 4, 8, 4),
        };

        // 只有 DeviceType=4 这一种（CANalyst-II / USBCAN-2A / USBCAN-2C）。
        // 资料里另有 VCI_USBCAN_E_U=20 / VCI_USBCAN_2E_U=21，但本机设备是 4，留占位不启用。
        _cmbDeviceType.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbDeviceType.Items.Add("USBCAN-2A/2C / CANalyst-II (Type=4)");
        _cmbDeviceType.SelectedIndex = 0;
        _cmbDeviceType.Width = 264;
        _cmbDeviceType.Enabled = false;

        _numDeviceInd.Minimum = 0;
        _numDeviceInd.Maximum = 49;
        _numDeviceInd.Width = 52;
        _tips.SetToolTip(_numDeviceInd, "同一台电脑插多台设备时用。只插一台就是 0。");

        static void SetupSummary(Label label, int width)
        {
            label.AutoSize = true;
            label.MinimumSize = new Size(width, 0);
        }

        SetupSummary(_lblAppliedBaud, 96);
        SetupSummary(_lblAppliedMode, 72);
        SetupSummary(_lblAppliedFilter, 86);

        _rdoCan1.Text = "发送用 CAN1";
        _rdoCan1.AutoSize = true;
        _rdoCan2.Text = "发送用 CAN2";
        _rdoCan2.AutoSize = true;
        _rdoCan1.Checked = true;

        SetupButton(_btnOpen, "打开设备", 92);
        SetupButton(_btnClose, "关闭设备", 92);
        _btnClose.Enabled = false;
        SetupButton(_btnClearDevice, "复位 USB", 82);
        _tips.SetToolTip(_btnClearDevice, "等同于拔插一次 USB。设备打不开时可以先试它。");

        SetupButton(_btnRxWindow, "接收监窗", 92);
        _tips.SetToolTip(_btnRxWindow,
            "打开/关闭独立的接收监视窗口。\n" +
            "可以拖到第二个显示器、随意调整大小——发送窗口不受影响。");

        _lblBoardInfo.AutoSize = true;
        _lblBoardInfo.ForeColor = Color.DimGray;
        _lblBoardInfo.Anchor = AnchorStyles.Left;

        _lblState.AutoSize = true;
        _lblState.ForeColor = Color.Firebrick;
        _lblState.Text = "● 未连接";
        _lblState.Anchor = AnchorStyles.Left;

        // 标签和值保持在一起。操作行独立换行，按钮宽度不会挤占上方的模式和滤波。
        static FlowLayoutPanel Cell(params Control[] controls)
        {
            var cell = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Margin = new Padding(0, 0, 10, 0),
                Anchor = AnchorStyles.Left,
            };
            foreach (var control in controls) control.Anchor = AnchorStyles.Left;
            cell.Controls.AddRange(controls);
            return cell;
        }

        static Label Lbl(string text) => new() { Text = text, AutoSize = true };

        var rows = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
        };
        var summary = Cell(Lbl("波特率"), _lblAppliedBaud, Lbl("模式"), _lblAppliedMode,
            Lbl("滤波"), _lblAppliedFilter);
        rows.Controls.AddRange([
            Cell(Lbl("设备类型"), _cmbDeviceType),
            Cell(Lbl("设备索引"), _numDeviceInd),
            summary,
            Cell(_rdoCan1, _rdoCan2),
            Cell(_btnOpen, _btnClose, _btnClearDevice, _btnRxWindow),
            _lblState, _lblBoardInfo,
        ]);
        rows.SetFlowBreak(summary, true);

        // GroupBox 的首选高度不包含子面板换行后的增量，按实际排版结果留出空间。
        rows.SizeChanged += (_, _) => box.Height = rows.Bottom + box.Padding.Bottom;
        box.Controls.Add(rows);
        return box;
    }

    private static void SetupButton(Button button, string text, int width)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.MinimumSize = new Size(width, 27);
        button.Margin = new Padding(2, 2, 4, 2);
    }

    // ------------------------------------------------------------------

    private Control BuildMiddleArea()
    {
        var mid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, 6, 0, 0),
        };
        mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));   // 发送列表
        mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));   // 帧编辑
        mid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        mid.Controls.Add(BuildSendGroup(), 0, 0);
        mid.Controls.Add(BuildEditGroup(), 1, 0);
        return mid;
    }

    private GroupBox BuildSendGroup()
    {
        var box = new GroupBox { Text = "发送列表", Dock = DockStyle.Fill };

        _dgvSend.Dock = DockStyle.Fill;
        _dgvSend.AllowUserToAddRows = false;
        _dgvSend.AllowUserToDeleteRows = false;
        _dgvSend.AllowUserToResizeRows = false;
        _dgvSend.RowHeadersVisible = false;
        _dgvSend.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _dgvSend.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        _dgvSend.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _dgvSend.MultiSelect = false;
        _dgvSend.AutoGenerateColumns = false;
        _dgvSend.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        _dgvSend.BackgroundColor = SystemColors.Window;

        void AddText(string name, string header, bool readOnly, int width, string? fillWeight = null)
        {
            var col = new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                ReadOnly = readOnly,
                Width = width,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            if (fillWeight is not null)
            {
                col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                col.FillWeight = int.Parse(fillWeight);
            }
            _dgvSend.Columns.Add(col);
        }

        AddText(ColSeq, "#", true, 38);
        _dgvSend.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = ColEnabled,
            HeaderText = "启用",
            Width = 46,
            ReadOnly = false,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        AddText(ColId, "帧 ID", true, 74);
        _dgvSend.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = ColExt, HeaderText = "扩展", Width = 46, ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        _dgvSend.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = ColRtr, HeaderText = "远程", Width = 46, ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        AddText(ColData, "数据 (HEX)", true, 220, fillWeight: "100");
        AddText(ColInterval, "间隔 ms", false, 68);
        if (_dgvSend.Columns[ColInterval] is { } intervalColumn)
            intervalColumn.ToolTipText = "勾选循环发送时为本行周期（0 ms 按 1 ms）。发送一遍时为本行发送后的等待时间。";
        AddText(ColSendType, "发送方式", true, 62);
        AddText(ColSent, "已发", true, 62);
        AddText(ColStatus, "状态", true, 44);

        // DataGridView 的列不是子控件。保留数据列显示 8 个字节所需的宽度，
        // 窗口更窄时让表格水平滚动，切换显示器时也保留用户调整过的列宽。
        void ScaleColumns(int oldDpi, int newDpi)
        {
            foreach (DataGridViewColumn column in _dgvSend.Columns)
            {
                if (column.AutoSizeMode == DataGridViewAutoSizeColumnMode.Fill)
                    column.MinimumWidth = (int)Math.Round(188 * newDpi / 96d);
                else
                    column.Width = Math.Clamp((int)Math.Round(column.Width * (double)newDpi / oldDpi),
                        column.MinimumWidth, 65536);
            }
        }
        ScaleColumns(96, DeviceDpi);
        DpiChanged += (_, e) => ScaleColumns(e.DeviceDpiOld, e.DeviceDpiNew);

        var tool = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(0, 2, 0, 0),
        };

        _chkLoopSend.Text = "循环发送";
        _chkLoopSend.AutoSize = true;
        _chkLoopSend.Anchor = AnchorStyles.Left;
        _chkLoopSend.Margin = new Padding(4, 2, 8, 2);
        SetupButton(_btnSendList, "列表发送", 72);
        SetupButton(_btnStop, "停止", 52);
        SetupButton(_btnSendFrame, "单帧发送", 72);
        SetupButton(_btnUp, "上移", 48);
        SetupButton(_btnDown, "下移", 48);
        SetupButton(_btnDel, "删除", 48);
        SetupButton(_btnClearList, "清空列表", 72);
        SetupButton(_btnSetIntervalAll, "统一间隔", 72);
        SetupButton(_btnImport, "导入...", 58);
        SetupButton(_btnExport, "导出...", 58);

        _tips.SetToolTip(_btnImport,
            "从 JSON 文件读入一张发送列表。\n" +
            "会问你是「替换当前列表」还是「追加到末尾」。");
        _tips.SetToolTip(_btnExport, "把当前发送列表存成 JSON 文件，可以留作多个变体或发给别人。");

        _tips.SetToolTip(_chkLoopSend, "勾选后，点「列表发送」持续发送各启用行。每行按自己的周期计时。");
        _tips.SetToolTip(_btnSendList, "发送列表中已勾选的帧。勾选「循环发送」时持续发送，否则只发送一遍。");
        _tips.SetToolTip(_btnStop, "停止当前的列表发送。");
        _tips.SetToolTip(_btnSendFrame, "发送编辑框里的当前帧一次。列表发送期间也可以插播。");

        _btnImport.Margin = new Padding(10, 2, 4, 2);
        tool.Controls.AddRange([_chkLoopSend, _btnSendList, _btnStop, _btnSendFrame, _btnImport, _btnExport]);
        tool.SetFlowBreak(_btnExport, true);

        _numIntervalAll.Minimum = 0;
        _numIntervalAll.Maximum = 3_600_000;
        _numIntervalAll.Value = 100;
        _numIntervalAll.Width = 80;
        _numIntervalAll.Margin = new Padding(12, 3, 2, 2);
        _tips.SetToolTip(_btnSetIntervalAll, "把所有行的间隔都设成左边的值。");

        tool.Controls.AddRange([_btnUp, _btnDown, _btnDel, _btnClearList, _numIntervalAll, _btnSetIntervalAll]);

        box.Controls.Add(_dgvSend);
        box.Controls.Add(tool);
        return box;
    }

    private GroupBox BuildEditGroup()
    {
        var box = new GroupBox { Text = "帧编辑", Dock = DockStyle.Fill };
        box.Controls.Add(_edit);
        return box;
    }

    private void BuildStatusStrip()
    {
        _status.Dock = DockStyle.Bottom;

        void Add(ToolStripStatusLabel l, string text, int width = 0)
        {
            l.Text = text;
            l.AutoSize = width == 0;
            if (width > 0) l.Width = width;
            _status.Items.Add(l);
        }

        Add(_slDevice, "● 未连接");
        Add(_slSent, "已发 0", 110);
        Add(_slDropped, "丢弃 0", 110);
        Add(_slRx, "接收 0", 120);
        Add(_slLate, "错过周期 0", 100);
        Add(_slHint, string.Empty);
        _slHint.Spring = true;
        _slDevice.ForeColor = Color.Firebrick;
    }
}
