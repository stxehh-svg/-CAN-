using System.Globalization;
using CanTool.Native;

namespace CanTool.Ui;

internal sealed class CanSetupDialog : Form
{
    private readonly ComboBox _cmbBaud = new();
    private readonly ComboBox _cmbMode = new();
    private readonly ComboBox _cmbFilter = new();
    private readonly CheckBox _chkCustomTiming = new();
    private readonly NumericUpDown _numBrp = new() { Minimum = 1, Maximum = 64 };
    private readonly NumericUpDown _numTseg1 = new() { Minimum = 1, Maximum = 16 };
    private readonly NumericUpDown _numTseg2 = new() { Minimum = 1, Maximum = 8 };
    private readonly NumericUpDown _numSjw = new() { Minimum = 1, Maximum = 4 };
    private readonly CheckBox _chkTripleSampling = new();
    private readonly Label _lblActualBaud = new();
    private readonly Label _lblSamplePoint = new();
    private readonly Label _lblTq = new();
    private readonly Label _lblQuanta = new();
    private readonly Label _lblRegisters = new();
    private readonly Label _lblValidation = new();
    private readonly Button _btnOk = new();
    private readonly Button _btnCancel = new();

    internal BaudRate Baud { get; private set; } = BaudRateTable.Default;
    internal byte Mode => (byte)_cmbMode.SelectedIndex;
    internal byte Filter => (byte)(_cmbFilter.SelectedIndex + 1);
    internal string ModeText => _cmbMode.Text;
    internal string FilterText => _cmbFilter.Text;
    internal string BaudText => FormatBitRate(CanBitTiming.FromBaudRate(Baud).BitRateKbps);

    internal string TimingText
    {
        get
        {
            var timing = CanBitTiming.FromBaudRate(Baud);
            return $"采样点 {Number(timing.SamplePointPercent)}%，TQ {Number(timing.TimeQuantumNs)} ns，" +
                   $"{timing.QuantaPerBit} TQ/位，BTR0/BTR1 {Registers(Baud)}";
        }
    }

    internal CanSetupDialog()
    {
        BuildLayout();
        UpdateCustomInputs();
        WireEvents();
    }

    private BaudRate SelectedPreset => BaudRateTable.CanOpenPresets[_cmbBaud.SelectedIndex];

    private void BuildLayout()
    {
        SuspendLayout();
        Text = "CAN 连接配置";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _cmbBaud.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var baud in BaudRateTable.CanOpenPresets)
            _cmbBaud.Items.Add(baud.Name == BaudRateTable.DefaultName ? "1 Mbit/s" : $"{baud.Name[..^1]} kbit/s");
        _cmbBaud.SelectedIndex = Array.IndexOf(BaudRateTable.CanOpenPresets, BaudRateTable.Default);

        _cmbMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMode.Items.AddRange(["正常", "只听", "自测(回环)"]);
        _cmbMode.SelectedIndex = 0;
        _cmbFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbFilter.Items.AddRange(["接收所有类型", "只收标准帧", "只收扩展帧"]);
        _cmbFilter.SelectedIndex = 0;

        _chkCustomTiming.Text = "自定义位时序";
        _chkCustomTiming.AutoSize = true;
        _chkCustomTiming.Anchor = AnchorStyles.Left;
        _chkTripleSampling.Text = "三次采样";
        _chkTripleSampling.AutoSize = true;
        _chkTripleSampling.Anchor = AnchorStyles.Left;

        _btnOk.Text = "确定";
        _btnOk.AutoSize = true;
        _btnOk.MinimumSize = new Size(82, 28);
        _btnCancel.Text = "取消";
        _btnCancel.AutoSize = true;
        _btnCancel.MinimumSize = new Size(82, 28);
        _btnCancel.DialogResult = DialogResult.Cancel;
        _btnCancel.CausesValidation = false;
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(480, 0),
            Margin = Padding.Empty,
            Padding = new Padding(12),
            ColumnCount = 4,
            RowCount = 10,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int i = 0; i < layout.RowCount; i++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        void AddPair(string label, Control field, int col, int row)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, col, row);
            field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            field.Margin = new Padding(3, 5, 12, 5);
            layout.Controls.Add(field, col + 1, row);
        }

        AddPair("预设波特率", _cmbBaud, 0, 0);
        AddPair("工作模式", _cmbMode, 2, 0);
        AddPair("滤波方式", _cmbFilter, 0, 1);
        layout.Controls.Add(_chkCustomTiming, 2, 1);
        layout.SetColumnSpan(_chkCustomTiming, 2);

        AddPair("BRP", _numBrp, 0, 2);
        AddPair("TSEG1 (TQ)", _numTseg1, 2, 2);
        AddPair("TSEG2 (TQ)", _numTseg2, 0, 3);
        AddPair("SJW (TQ)", _numSjw, 2, 3);
        layout.Controls.Add(_chkTripleSampling, 1, 4);

        AddPair("实际波特率", _lblActualBaud, 0, 5);
        AddPair("采样点", _lblSamplePoint, 2, 5);
        AddPair("时间量子", _lblTq, 0, 6);
        AddPair("每位 TQ 数", _lblQuanta, 2, 6);
        AddPair("BTR0/BTR1", _lblRegisters, 0, 7);
        layout.SetColumnSpan(_lblRegisters, 3);
        foreach (var label in new[] { _lblActualBaud, _lblSamplePoint, _lblTq, _lblQuanta, _lblRegisters })
            label.AutoSize = true;

        _lblValidation.ForeColor = Color.Firebrick;
        _lblValidation.TextAlign = ContentAlignment.MiddleLeft;
        _lblValidation.AutoSize = true;
        _lblValidation.Anchor = AnchorStyles.Left;
        _lblValidation.MinimumSize = new Size(0, 20);
        layout.Controls.Add(_lblValidation, 0, 8);
        layout.SetColumnSpan(_lblValidation, 4);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false
        };
        buttons.Controls.AddRange([_btnCancel, _btnOk]);
        layout.Controls.Add(buttons, 0, 9);
        layout.SetColumnSpan(buttons, 4);

        Controls.Add(layout);
        ResumeLayout(performLayout: true);
    }

    private void WireEvents()
    {
        _cmbBaud.SelectedIndexChanged += (_, _) => LoadPreset();
        _chkCustomTiming.CheckedChanged += (_, _) => UpdateCustomInputs();
        foreach (var input in new[] { _numBrp, _numTseg1, _numTseg2, _numSjw })
        {
            input.TextChanged += (_, _) => UpdatePreview();
        }
        _chkTripleSampling.CheckedChanged += (_, _) => UpdatePreview();
        _btnOk.Click += (_, _) => AcceptSettings();
    }

    private void LoadPreset()
    {
        var timing = CanBitTiming.FromBaudRate(SelectedPreset);
        _numBrp.Value = timing.Brp;
        _numTseg1.Value = timing.Tseg1;
        _numTseg2.Value = timing.Tseg2;
        _numSjw.Value = timing.Sjw;
        _chkTripleSampling.Checked = timing.TripleSampling;
        UpdatePreview();
    }

    private void UpdateCustomInputs()
    {
        bool custom = _chkCustomTiming.Checked;
        _cmbBaud.Enabled = !custom;
        _numBrp.Enabled = _numTseg1.Enabled = _numTseg2.Enabled = _numSjw.Enabled = custom;
        _chkTripleSampling.Enabled = custom;
        LoadPreset();
    }

    private bool TryReadTiming(out BaudRate baud, out CanBitTiming timing, out string error)
    {
        baud = SelectedPreset;
        if (!_chkCustomTiming.Checked)
        {
            timing = CanBitTiming.FromBaudRate(baud);
            error = string.Empty;
            return true;
        }

        static int EnteredValue(NumericUpDown input) => int.TryParse(input.Text, out int value) ? value : 0;

        timing = new CanBitTiming(
            EnteredValue(_numBrp), EnteredValue(_numTseg1), EnteredValue(_numTseg2),
            EnteredValue(_numSjw), _chkTripleSampling.Checked);
        if (!timing.TryValidate(out error)) return false;

        baud = timing.ToBaudRate();
        return true;
    }

    private void UpdatePreview()
    {
        bool valid = TryReadTiming(out var baud, out var timing, out string error);
        _lblActualBaud.Text = valid ? FormatBitRate(timing.BitRateKbps) : "—";
        _lblSamplePoint.Text = valid ? $"{Number(timing.SamplePointPercent)}%" : "—";
        _lblTq.Text = valid ? $"{Number(timing.TimeQuantumNs)} ns" : "—";
        _lblQuanta.Text = valid ? timing.QuantaPerBit.ToString(CultureInfo.InvariantCulture) : "—";
        _lblRegisters.Text = valid ? Registers(baud) : "—";
        _lblValidation.Text = error;
        _btnOk.Enabled = valid;
    }

    private void AcceptSettings()
    {
        if (!TryReadTiming(out var baud, out _, out _))
        {
            UpdatePreview();
            return;
        }

        Baud = baud;
        DialogResult = DialogResult.OK;
    }

    private static string FormatBitRate(double kbps) =>
        kbps >= 1000 ? $"{Number(kbps / 1000)} Mbit/s" : $"{Number(kbps)} kbit/s";

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Registers(BaudRate baud) => $"0x{baud.T0:X2} / 0x{baud.T1:X2}";
}
