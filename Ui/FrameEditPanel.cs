using System.Globalization;
using CanTool.Core;

namespace CanTool.Ui;

/// <summary>编辑面板上填好并校验通过的一组值。</summary>
internal sealed record FrameEditValues(
    uint Id,
    bool Extended,
    bool Remote,
    byte Dlc,
    byte[] Data,
    int IntervalMs,
    CanSendType SendType,
    bool Enabled)
{
    internal CanFrame ToFrame() => new(Id, Extended, Remote, Dlc, Data, SendType);
}

/// <summary>
/// 帧编辑面板。双击发送列表某行会把该帧载入这里，改完点「更新」写回那一行
/// ——这就是资料《附件14：重点功能：将接收的报文保存为文件再发送》第 5 页描述的交互。
///
/// 面板自己不碰 SendList，只解析校验并抛事件，由 MainForm 决定怎么写回去。
/// </summary>
internal sealed class FrameEditPanel : UserControl
{
    private readonly TextBox _txtId = new();
    private readonly CheckBox _chkExt = new();
    private readonly CheckBox _chkRtr = new();
    private readonly NumericUpDown _numDlc = new();
    private readonly TextBox _txtData = new();
    private readonly NumericUpDown _numInterval = new();
    private readonly ComboBox _cmbSendType = new();
    private readonly CheckBox _chkEnabled = new();
    private readonly Label _lblHint = new();

    internal Button BtnApply { get; } = new();
    internal Button BtnInsert { get; } = new();
    internal Button BtnAdd { get; } = new();
    internal Button BtnDelete { get; } = new();

    // 注意：面板不持有「当前编辑哪一行」这种状态。
    // 早先这里有个 TargetItemId、MainForm 里又有一个 _editTarget，两个状态源不一致导致
    // 「添加一行 → 改数据 → 点更新」这条最自然的操作路径会写错行。
    // 现在唯一的状态源是发送表格的当前选中行（MainForm.CurrentItem），面板只负责解析校验。

    internal FrameEditPanel()
    {
        Build();
    }

    private void Build()
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(6);
        AutoScroll = true;

        // 表格随内容向下长，外层只在可用高度不足时滚动。
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 7,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < table.RowCount; i++)
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _txtId.CharacterCasing = CharacterCasing.Upper;

        _chkExt.Text = "扩展帧";
        _chkExt.AutoSize = true;
        _chkRtr.Text = "远程帧";
        _chkRtr.AutoSize = true;
        _chkEnabled.Text = "启用";
        _chkEnabled.AutoSize = true;
        _chkEnabled.Checked = true;

        _numDlc.Minimum = 0;
        _numDlc.Maximum = 8;
        _numDlc.Value = 8;
        _numDlc.Width = 46;
        _numDlc.ValueChanged += (_, _) => NormalizeDataToDlc();

        _txtData.MaxLength = 24;
        _txtData.CharacterCasing = CharacterCasing.Upper;
        _txtData.PlaceholderText = "01 02 03 04 05 06 07 08";

        _numInterval.Minimum = 0;
        _numInterval.Maximum = 3_600_000;
        _numInterval.Value = 100;

        // 下拉项用短文本：长文本会强行抬高 ComboBox 的最小宽度，把面板撑爆。
        // 完整说明放进 ToolTip。
        _cmbSendType.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbSendType.Items.AddRange(["正常发送", "单次发送"]);
        _cmbSendType.SelectedIndex = 0;

        // 引用说明书 2.1.3 原文，防止有人照厂商示例的「保留，未用」注释"修正"回去
        _tips.SetToolTip(_cmbSendType,
            "SendType。说明书 2.1.3 原文：\n" +
            "=0 正常发送（发送失败会自动重发，重发超时时间为 1 秒）\n" +
            "=1 单次发送（只发送一次，仲裁失败不会自动重发）\n\n" +
            "多节点通信时，务必将 SendType 强制设为 0，否则将会出现发送丢帧的情况。\n" +
            "（厂商 C# 示例把本字段注释为「保留，未用」，与手册矛盾——以手册为准。）");
        _tips.SetToolTip(_chkRtr, "远程帧。注意远程帧也必须设置 DLC。");

        _lblHint.AutoSize = true;
        _lblHint.ForeColor = Color.DimGray;
        _lblHint.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _lblHint.Text = "选择左侧发送列表中的一行，即可在这里编辑";

        static void Style(Button button, string text, int width)
        {
            button.Text = text;
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.MinimumSize = new Size(width, 28);
            button.Margin = new Padding(0, 3, 6, 3);
        }
        Style(BtnApply, "更 新", 80);
        Style(BtnInsert, "插 入", 68);
        Style(BtnAdd, "添 加", 68);
        Style(BtnDelete, "删 除", 68);
        _tips.SetToolTip(BtnApply, "把编辑框里的内容写回选中的那一行。循环发送从下一圈起用新数据。");
        _tips.SetToolTip(BtnInsert, "把编辑框内容作为新行插入到当前行之后。");
        _tips.SetToolTip(BtnAdd, "把编辑框内容作为新行追加到列表末尾。");
        _tips.SetToolTip(BtnDelete, "删除当前选中的行。");

        void AddRow(int row, string label, Control content, Control? extra = null)
        {
            table.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 3, 6, 3),
            }, 0, row);

            content.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            content.Margin = new Padding(0, 4, 0, 4);
            table.Controls.Add(content, 1, row);
            if (extra is null)
            {
                table.SetColumnSpan(content, 2);
                return;
            }
            extra.Anchor = AnchorStyles.Left;
            extra.Margin = new Padding(8, 3, 2, 3);
            table.Controls.Add(extra, 2, row);
        }

        AddRow(0, "帧 ID", _txtId, _chkExt);
        AddRow(1, "数据", _txtData);

        var misc = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
        };
        _numDlc.Margin = Padding.Empty;
        _chkRtr.Anchor = _chkEnabled.Anchor = AnchorStyles.Left;
        misc.Controls.AddRange([
            _numDlc,
            new Label { Text = "字节", AutoSize = true, Anchor = AnchorStyles.Left },
            _chkRtr, _chkEnabled,
        ]);
        AddRow(2, "DLC", misc);
        AddRow(3, "间隔", _numInterval, new Label { Text = "ms", AutoSize = true });
        AddRow(4, "发送方式", _cmbSendType);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 6, 0, 0),
            WrapContents = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
        };
        buttons.Controls.AddRange([BtnApply, BtnInsert, BtnAdd, BtnDelete]);
        table.Controls.Add(buttons, 0, 5);
        table.SetColumnSpan(buttons, table.ColumnCount);
        table.Controls.Add(_lblHint, 0, 6);
        table.SetColumnSpan(_lblHint, table.ColumnCount);

        Controls.Add(table);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // 滚动条出现后可用宽度变小，表格可能再换一行。按最终高度更新滚动范围。
        if (VerticalScroll.Visible) AdjustFormScrollbars(AutoScroll);
    }

    private readonly ToolTip _tips = new();

    // ------------------------------------------------------------------

    internal void SetDisplayFonts(Font hex, Font bold)
    {
        _txtId.Font = _txtData.Font = hex;
        BtnApply.Font = bold;
    }

    internal void LoadFrom(SendItem item)
    {
        var f = item.Frame;

        _txtId.Text = HexUtil.FormatId(f.Id, f.Extended);
        _chkExt.Checked = f.Extended;
        _chkRtr.Checked = f.Remote;
        _numDlc.Value = f.Dlc;
        _txtData.Text = f.DataHex;
        _numInterval.Value = Math.Clamp(item.IntervalMs, 0, 3_600_000);
        _chkEnabled.Checked = item.Enabled;
        _cmbSendType.SelectedIndex = f.SendType == CanSendType.SingleShot ? 1 : 0;

        SetHint($"已载入 #{item.Id}", isError: false);
    }

    /// <summary>从接收到的帧创建一条新的编辑内容（用于"收到的帧加入发送列表"）。</summary>
    internal void LoadFrom(RxFrame rx, int defaultIntervalMs)
    {
        var f = rx.Frame;

        _txtId.Text = HexUtil.FormatId(f.Id, f.Extended);
        _chkExt.Checked = f.Extended;
        _chkRtr.Checked = f.Remote;
        _numDlc.Value = f.Dlc;
        _txtData.Text = f.DataHex;
        _numInterval.Value = Math.Clamp(defaultIntervalMs, 0, 3_600_000);
        _chkEnabled.Checked = true;
        _cmbSendType.SelectedIndex = 0;

        SetHint("已从接收帧载入，可改完点「添加到列表」", isError: false);
    }

    /// <summary>DLC 变了就把数据域截到对应字节数，省掉最常见的"长度不一致"报错。</summary>
    private void NormalizeDataToDlc()
    {
        int want = (int)_numDlc.Value;
        var bytes = ParseLoose(_txtData.Text);
        if (bytes.Count == want) return;

        var arr = new byte[8];
        for (int i = 0; i < want && i < bytes.Count; i++) arr[i] = bytes[i];
        _txtData.Text = HexUtil.Format(arr, want);
    }

    private static List<byte> ParseLoose(string text)
    {
        var result = new List<byte>(8);
        var sb = new System.Text.StringBuilder();
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c) || c is '-' or '_' or ',') continue;
            sb.Append(c);
        }
        var s = sb.ToString();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];

        for (int i = 0; i + 1 < s.Length; i += 2)
        {
            if (byte.TryParse(s.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                result.Add(b);
            else
                break;
        }
        return result;
    }

    /// <summary>解析并校验。任何一项不合法都返回 false 且不产生副作用。</summary>
    internal bool TryGetValues(out FrameEditValues values, out string error)
    {
        values = null!;

        bool extended = _chkExt.Checked;
        if (!HexUtil.TryParseId(_txtId.Text, extended, out uint id, out error)) return false;
        if (!HexUtil.TryParseData(_txtData.Text, (int)_numDlc.Value, out byte[] data, out error)) return false;

        values = new FrameEditValues(
            id,
            extended,
            _chkRtr.Checked,
            (byte)_numDlc.Value,
            data,
            (int)_numInterval.Value,
            _cmbSendType.SelectedIndex == 1 ? CanSendType.SingleShot : CanSendType.Normal,
            _chkEnabled.Checked);
        return true;
    }

    internal int IntervalMs => (int)_numInterval.Value;

    internal void SetHint(string text, bool isError)
    {
        _lblHint.Text = text;
        _lblHint.ForeColor = isError ? Color.Firebrick : Color.DimGray;
    }

    internal void FocusId()
    {
        _txtId.Focus();
        _txtId.SelectAll();
    }
}
