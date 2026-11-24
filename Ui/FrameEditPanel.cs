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
        AutoScroll = true;          // 面板窄的时候滚动，而不是把内容裁掉

        // 两列：标签列 AutoSize，内容列 Percent 100。
        // 内容列里的控件用 Anchor=Left|Right 而不是固定 Width，这样面板变窄时它们跟着缩，
        // 不会被裁切（之前的版本给 cmbSendType 定了 250px 固定宽，直接把面板撑爆了）。
        //
        // 行高全部用绝对值，且整张表 AutoSize=false：
        // 「AutoSize 容器 + Dock=Fill 的 AutoSize 子控件」会算出虚高的首选高度，
        // 一路向上传播把外层表格的行顶大，最后整个布局溢出窗口。
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 7,
            AutoSize = false,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        table.RowStyles[5] = new RowStyle(SizeType.Absolute, 40);   // 按钮行
        table.RowStyles[6] = new RowStyle(SizeType.Absolute, 44);   // 提示行

        _txtId.Width = 96;
        _txtId.CharacterCasing = CharacterCasing.Upper;
        _txtId.Font = new Font("Consolas", 9.5f);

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
        _txtData.Font = new Font("Consolas", 9.5f);
        _txtData.PlaceholderText = "01 02 03 04 05 06 07 08";

        _numInterval.Minimum = 0;
        _numInterval.Maximum = 3_600_000;
        _numInterval.Value = 100;
        _numInterval.Width = 76;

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
        _lblHint.MaximumSize = new Size(300, 0);
        _lblHint.Text = "双击下方发送列表中的一行，即可载入到这里编辑";

        void Style(Button b, string text, int width)
        {
            b.Text = text;
            b.Width = width;
            b.Height = 28;
            b.Margin = new Padding(0, 3, 6, 3);
        }
        // 按钮文字取短，让这一行在窄列里也放得下（完整含义靠 ToolTip 补）
        Style(BtnApply, "更 新", 80);
        Style(BtnInsert, "插 入", 68);
        Style(BtnAdd, "添 加", 68);
        Style(BtnDelete, "删 除", 68);
        _tips.SetToolTip(BtnApply, "把编辑框里的内容写回选中的那一行。循环发送从下一圈起用新数据。");
        _tips.SetToolTip(BtnInsert, "把编辑框内容作为新行插入到当前行之后。");
        _tips.SetToolTip(BtnAdd, "把编辑框内容作为新行追加到列表末尾。");
        _tips.SetToolTip(BtnDelete, "删除当前选中的行。");
        BtnApply.Font = new Font(Font, FontStyle.Bold);

        int r = 0;

        void AddRow(string label, Control content, Control? extra = null)
        {
            table.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 9, 6, 3),
            }, 0, r);

            if (extra is null)
            {
                content.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                content.Margin = new Padding(0, 3, 0, 3);
                table.Controls.Add(content, 1, r);
            }
            else
            {
                // 内容 + 附属控件（勾选框之类）排一行，附属控件靠右。
                // 同样用绝对行高的子表，避免 AutoSize 传播。
                var row = new TableLayoutPanel
                {
                    ColumnCount = 2,
                    RowCount = 1,
                    Dock = DockStyle.Fill,
                    AutoSize = false,
                    Margin = new Padding(0),
                };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                content.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                content.Margin = new Padding(0, 4, 0, 4);
                extra.Anchor = AnchorStyles.Right;
                extra.Margin = new Padding(8, 7, 2, 3);
                row.Controls.Add(content, 0, 0);
                row.Controls.Add(extra, 1, 0);
                table.Controls.Add(row, 1, r);
                r++;
                return;
            }
            r++;
        }

        AddRow("帧 ID", _txtId, _chkExt);

        // 数据域独占一行，撑满
        AddRow("数据", _txtData);

        // DLC / 远程 / 启用 挤一行
        var misc = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), WrapContents = false };
        misc.Controls.Add(_numDlc);
        misc.Controls.Add(new Label { Text = "字节", AutoSize = true, Margin = new Padding(3, 9, 12, 3) });
        misc.Controls.Add(_chkRtr);
        misc.Controls.Add(_chkEnabled);
        table.Controls.Add(new Label
        {
            Text = "DLC",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 9, 6, 3),
        }, 0, r);
        table.Controls.Add(misc, 1, r);
        r++;

        AddRow("间隔", _numInterval, new Label { Text = "ms", AutoSize = true, Margin = new Padding(6, 9, 2, 3) });

        AddRow("发送方式", _cmbSendType);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            Margin = new Padding(0, 6, 0, 0),
            WrapContents = true,
            Dock = DockStyle.Fill,
        };
        buttons.Controls.AddRange([BtnApply, BtnInsert, BtnAdd, BtnDelete]);
        table.Controls.Add(buttons, 0, r);
        table.SetColumnSpan(buttons, 2);
        r++;

        table.Controls.Add(_lblHint, 0, r);
        table.SetColumnSpan(_lblHint, 2);

        Controls.Add(table);
    }

    private readonly ToolTip _tips = new();

    // ------------------------------------------------------------------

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
