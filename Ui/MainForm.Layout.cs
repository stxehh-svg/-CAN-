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
        MinimumSize = new Size(980, 600);
        ClientSize = new Size(1180, 740);
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Microsoft YaHei UI", 9f);

        // 行高全部显式给定，不用 AutoSize 行：AutoSize 行会跟着子控件的首选高度走，
        // 一旦子控件（尤其是嵌套的 AutoSize 容器）算大了，就会把下面几行顶出窗口外。
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(6, 6, 6, 0),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));       // 设备连接
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));       // 发送列表 | 帧编辑

        root.Controls.Add(BuildConnectionGroup(), 0, 0);
        root.Controls.Add(BuildMiddleArea(), 0, 1);

        Controls.Add(root);
        Controls.Add(_status);

        BuildStatusStrip();
        BuildGrids();

        _uiTimer.Tick += UiTimer_Tick;

        ResumeLayout(performLayout: true);
    }

    // ------------------------------------------------------------------

    private GroupBox BuildConnectionGroup()
    {
        // 固定高度 + Dock=Fill 的确定性布局。
        // 之前用 AutoSize 的 GroupBox 套 Dock=Fill 的 AutoSize FlowLayoutPanel，
        // 这种"AutoSize 父容器 + Dock=Fill 的 AutoSize 子控件"会算出一个偏大的首选高度，
        // 把下面的行顶出窗口。
        var box = new GroupBox
        {
            Text = "设备连接",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 4, 8, 4),
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 2,
        };
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

        // 只有 DeviceType=4 这一种（CANalyst-II / USBCAN-2A / USBCAN-2C）。
        // 资料里另有 VCI_USBCAN_E_U=20 / VCI_USBCAN_2E_U=21，但本机设备是 4，留占位不启用。
        _cmbDeviceType.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbDeviceType.Items.Add("USBCAN-2A/2C / CANalyst-II (Type=4)");
        _cmbDeviceType.SelectedIndex = 0;
        _cmbDeviceType.Width = 240;
        _cmbDeviceType.Enabled = false;

        _numDeviceInd.Minimum = 0;
        _numDeviceInd.Maximum = 49;
        _numDeviceInd.Width = 52;
        _tips.SetToolTip(_numDeviceInd, "同一台电脑插多台设备时用。只插一台就是 0。");

        static void SetupSummary(Label label, int width)
        {
            label.Size = new Size(width, 23);
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Margin = new Padding(2, 2, 2, 0);
            label.AutoEllipsis = true;
        }

        SetupSummary(_lblAppliedBaud, 112);
        SetupSummary(_lblAppliedMode, 86);
        SetupSummary(_lblAppliedFilter, 104);

        _rdoCan1.Text = "发送用 CAN1";
        _rdoCan1.AutoSize = true;
        _rdoCan2.Text = "发送用 CAN2";
        _rdoCan2.AutoSize = true;
        _rdoCan1.Checked = true;

        _btnOpen.Text = "打开设备";
        _btnOpen.Width = 92;
        _btnOpen.Height = 27;
        _btnClose.Text = "关闭设备";
        _btnClose.Width = 92;
        _btnClose.Height = 27;
        _btnClose.Enabled = false;
        _btnClearDevice.Text = "复位 USB";
        _btnClearDevice.Width = 82;
        _btnClearDevice.Height = 27;
        _tips.SetToolTip(_btnClearDevice, "等同于拔插一次 USB。设备打不开时可以先试它。");

        _btnRxWindow.Text = "接收监窗";
        _btnRxWindow.Width = 92;
        _btnRxWindow.Height = 27;
        _tips.SetToolTip(_btnRxWindow,
            "打开/关闭独立的接收监视窗口。\n" +
            "可以拖到第二个显示器、随意调整大小——发送窗口不受影响。");

        _lblBoardInfo.AutoSize = true;
        _lblBoardInfo.ForeColor = Color.DimGray;
        _lblBoardInfo.Margin = new Padding(14, 9, 3, 3);

        _lblState.AutoSize = true;
        _lblState.Font = new Font(Font, FontStyle.Bold);
        _lblState.ForeColor = Color.Firebrick;
        _lblState.Text = "● 未连接";
        _lblState.Margin = new Padding(14, 9, 3, 3);

        // 每个单元格是一个不换行的 FlowLayoutPanel，里面排"标签 + 控件"
        static FlowLayoutPanel Cell(params Control[] controls)
        {
            var f = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 3, 10, 0),
            };
            f.Controls.AddRange(controls);
            return f;
        }

        static Label Lbl(string text) => new()
        {
            Text = text,
            AutoSize = true,
            Margin = new Padding(2, 6, 2, 3),
        };

        grid.Controls.Add(Cell(Lbl("设备类型"), _cmbDeviceType), 0, 0);
        grid.Controls.Add(Cell(Lbl("设备索引"), _numDeviceInd), 1, 0);
        grid.Controls.Add(Cell(Lbl("波特率"), _lblAppliedBaud), 2, 0);
        grid.Controls.Add(Cell(Lbl("模式"), _lblAppliedMode), 3, 0);
        grid.Controls.Add(Cell(Lbl("滤波"), _lblAppliedFilter), 4, 0);

        grid.Controls.Add(Cell(_rdoCan1, _rdoCan2), 0, 1);
        grid.SetColumnSpan(grid.GetControlFromPosition(0, 1)!, 2);

        grid.Controls.Add(Cell(_btnOpen, _btnClose, _btnClearDevice, _btnRxWindow), 2, 1);
        grid.Controls.Add(Cell(_lblState, _lblBoardInfo), 3, 1);
        grid.SetColumnSpan(grid.GetControlFromPosition(3, 1)!, 2);

        box.Controls.Add(grid);
        return box;
    }

    // ------------------------------------------------------------------

    private Control BuildMiddleArea()
    {
        var mid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 6, 0, 0),
        };
        mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));   // 发送列表
        mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));   // 帧编辑（窄了会裁切，给足）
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
        _dgvSend.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _dgvSend.MultiSelect = false;
        _dgvSend.AutoGenerateColumns = false;
        _dgvSend.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        _dgvSend.BackgroundColor = SystemColors.Window;
        _dgvSend.Font = new Font("Microsoft YaHei UI", 9f);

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

        // 两行固定高度，而不是 AutoSize + 自动换行：
        // AutoSize 的 FlowLayoutPanel 会把首选高度传给外层表格的行，把别的区域顶出窗口。
        var tool = new Panel { Dock = DockStyle.Bottom, Height = 70, Padding = new Padding(0, 2, 0, 0) };
        var toolTop = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 32,
            WrapContents = false,
            Margin = new Padding(0),
        };
        var toolBottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 32,
            WrapContents = false,
            Margin = new Padding(0),
        };
        tool.Controls.Add(toolBottom);
        tool.Controls.Add(toolTop);

        void Btn(Button b, string text, int w = 76)
        {
            b.Text = text;
            b.Width = w;
            b.Height = 27;
            b.Margin = new Padding(2, 2, 4, 2);
        }

        _chkLoopSend.Text = "循环发送";
        _chkLoopSend.AutoSize = true;
        _chkLoopSend.Margin = new Padding(4, 7, 8, 2);
        Btn(_btnSendList, "列表发送", 84);
        Btn(_btnStop, "停止", 62);
        Btn(_btnSendFrame, "单帧发送", 88);
        Btn(_btnUp, "上移", 58);
        Btn(_btnDown, "下移", 58);
        Btn(_btnDel, "删除", 58);
        Btn(_btnClearList, "清空列表", 84);
        Btn(_btnSetIntervalAll, "统一间隔", 84);
        Btn(_btnImport, "导入...", 74);
        Btn(_btnExport, "导出...", 74);

        _tips.SetToolTip(_btnImport,
            "从 JSON 文件读入一张发送列表。\n" +
            "会问你是「替换当前列表」还是「追加到末尾」。");
        _tips.SetToolTip(_btnExport, "把当前发送列表存成 JSON 文件，可以留作多个变体或发给别人。");

        _tips.SetToolTip(_chkLoopSend, "勾选后，点「列表发送」持续发送各启用行。每行按自己的周期计时。");
        _tips.SetToolTip(_btnSendList, "发送列表中已勾选的帧。勾选「循环发送」时持续发送，否则只发送一遍。");
        _tips.SetToolTip(_btnStop, "停止当前的列表发送。");
        _tips.SetToolTip(_btnSendFrame, "发送编辑框里的当前帧一次。列表发送期间也可以插播。");

        // 第一行：发送控制 + 导入导出；第二行：列表操作 + 批量设间隔。
        // 导入导出放第一行是因为第二行已经排满——之前放第二行时「导出...」被挤出窗口外。
        toolTop.Controls.AddRange([_chkLoopSend, _btnSendList, _btnStop, _btnSendFrame]);
        _btnImport.Margin = new Padding(16, 2, 4, 2);   // 和发送控制拉开，免得误点
        toolTop.Controls.Add(_btnImport);
        toolTop.Controls.Add(_btnExport);

        _numIntervalAll.Minimum = 0;
        _numIntervalAll.Maximum = 3_600_000;
        _numIntervalAll.Value = 100;
        _numIntervalAll.Width = 66;
        _numIntervalAll.Margin = new Padding(12, 3, 2, 2);
        _tips.SetToolTip(_btnSetIntervalAll, "把所有行的间隔都设成左边的值。");

        toolBottom.Controls.AddRange([_btnUp, _btnDown, _btnDel, _btnClearList]);
        toolBottom.Controls.Add(_numIntervalAll);
        toolBottom.Controls.Add(_btnSetIntervalAll);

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
        Add(_slHint, string.Empty, 420);
        _slDevice.ForeColor = Color.Firebrick;
    }
}
