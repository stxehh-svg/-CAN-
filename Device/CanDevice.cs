using System.Text;
using CanTool.Native;

namespace CanTool.Device;

/// <summary>适配器的开关与双通道管理。</summary>
internal sealed unsafe class CanDevice : IDisposable
{
    private readonly CanChannel[] _channels =
    [
        new CanChannel(0, CanNative.Channel1),
        new CanChannel(0, CanNative.Channel2),
    ];

    private uint _deviceInd;
    private int _opened;      // 0/1
    private int _closed;      // 幂等保护
    private string _boardInfo = string.Empty;

    internal bool IsOpen => Volatile.Read(ref _opened) == 1;
    internal string BoardInfoText => _boardInfo;
    internal CanChannel Channel(int index) => _channels[index];

    /// <summary>同一台 PC 上插了几个适配器。用于设备索引下拉框与"没插设备"的早期提示。</summary>
    internal static int FindDeviceCount()
    {
        var buf = new VCI_BOARD_INFO[50];
        fixed (VCI_BOARD_INFO* p = &buf[0])
        {
            uint n = CanNative.VCI_FindUsbDevice2(p);
            if (n == CanNative.DeviceGone || n > 50) return 0;
            return (int)n;
        }
    }

    /// <summary>只枚举设备，确认所选索引可用。</summary>
    internal static bool TryFindDevice(uint deviceInd, out string error)
    {
        int count = FindDeviceCount();
        if (count == 0)
        {
            error = "未检测到创芯适配器。请检查 USB 连接和驱动。";
            return false;
        }

        if (deviceInd >= (uint)count)
        {
            error = $"未找到索引 {deviceInd} 的适配器。当前检测到 {count} 台，可选索引为 0 到 {count - 1}。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>复位 USB 设备，等同于插拔一次。会重新枚举，可能影响其他正在使用该设备的软件。</summary>
    internal static void ResetUsb(uint deviceInd)
        => CanNative.VCI_UsbDeviceReset(CanNative.DeviceTypeUsbCan2, deviceInd, 0);

    /// <summary>
    /// 只读探测：打开设备 → 读板卡信息 → 关闭。
    /// <b>不初始化 CAN、不启动、不发任何帧</b>，所以不会影响总线上其他节点。
    /// 返回一句人读的描述或错误说明。
    /// </summary>
    internal static unsafe string Probe(uint deviceInd)
    {
        uint r = CanNative.VCI_OpenDevice(CanNative.DeviceTypeUsbCan2, deviceInd, 0);
        if (r == CanNative.DeviceGone) return $"设备索引 {deviceInd} 不存在";
        if (r != CanNative.Ok) return "打开失败，可能被其他程序占用（USB-CAN Tool / CANTest / CANpro）";

        try
        {
            var info = new VCI_BOARD_INFO();
            uint br = CanNative.VCI_ReadBoardInfo(CanNative.DeviceTypeUsbCan2, deviceInd, &info);
            if (br != CanNative.Ok) return "已打开，但读取板卡信息失败";

            string type = FixedToString(info.str_hw_Type, 40);
            string serial = FixedToString(info.str_Serial_Num, 20);
            return $"已打开并确认可读：{type} / HW {info.hw_Version >> 8}.{info.hw_Version & 0xFF}"
                 + $" / FW {info.fw_Version >> 8}.{info.fw_Version & 0xFF}"
                 + $" / 接口库 {info.in_Version >> 8}.{info.in_Version & 0xFF}"
                 + $" / SN {serial} / {info.can_Num} 通道";
        }
        finally
        {
            CanNative.VCI_CloseDevice(CanNative.DeviceTypeUsbCan2, deviceInd);
        }
    }

    /// <summary>
    /// 打开设备并把两个通道都初始化+启动。两个通道都开是为了接收监视能同时看两路；
    /// 发送列表只用界面选中的那一路。
    /// </summary>
    /// <param name="confirmUsbReset">
    /// 打开失败时是否允许复位 USB 设备重试。由界面弹二次确认框决定——
    /// 设备层不碰 UI，所以做成回调。
    /// </param>
    internal bool Open(uint deviceInd, BaudRate baud, byte mode, byte filter, Func<string, bool> confirmUsbReset, out string error)
    {
        error = string.Empty;
        if (IsOpen) { error = "设备已经打开了"; return false; }

        if (!TryFindDevice(deviceInd, out error)) return false;

        _deviceInd = deviceInd;
        for (int i = 0; i < _channels.Length; i++) _channels[i] = new CanChannel(deviceInd, (uint)i);

        uint r = CanNative.VCI_OpenDevice(CanNative.DeviceTypeUsbCan2, _deviceInd, 0);
        if (r == CanNative.DeviceGone)
        {
            error = $"设备索引 {_deviceInd} 不存在。若只插了一台设备，索引应是 0。";
            return false;
        }
        if (r != CanNative.Ok)
        {
            // 一个设备只能打开一次（说明书 2.2.1）。最常见的原因就是别的程序占着。
            const string busy = "打开设备失败。设备可能已被其他程序占用（例如厂商的 USB-CAN Tool、"
                              + "周立功 CANTest/CANpro/ZCANpro），或上一次关闭不干净。\n\n"
                              + "是否复位 USB 设备后重试？（等同于拔插一次 USB）";
            if (confirmUsbReset(busy))
            {
                ResetUsb(_deviceInd);
                Thread.Sleep(500);
                r = CanNative.VCI_OpenDevice(CanNative.DeviceTypeUsbCan2, _deviceInd, 0);
            }
            if (r != CanNative.Ok)
            {
                error = "打开设备失败。请关闭可能占用设备的其他软件后重试。";
                return false;
            }
        }

        Volatile.Write(ref _opened, 1);
        Volatile.Write(ref _closed, 0);
        _boardInfo = ReadBoardInfo();

        // 逐通道 清缓冲 → 初始化 → 启动。任一步失败都必须把设备关掉再返回，
        // 绝不留下一个"已打开但没初始化"的设备——那会让下一次打开也失败。
        var cfg = new VCI_INIT_CONFIG
        {
            AccCode = 0x00000000,
            AccMask = 0xFFFFFFFF,   // 全收。要按 ID 过滤请用 VCI_SetReference 的智能滤波表，不要动这里
            Reserved = 0,
            Filter = filter,        // 1=接收所有类型 2=只收标准帧 3=只收扩展帧
            Timing0 = baud.T0,
            Timing1 = baud.T1,
            Mode = mode,            // 0=正常 1=只听 2=自发自收
        };

        for (int i = 0; i < _channels.Length; i++)
        {
            var ch = _channels[i];
            ch.ClearBuffer();

            uint ir = ch.Init(cfg);
            if (ir == CanNative.DeviceGone) { Close(); error = "初始化时设备已掉线"; return false; }
            if (ir != CanNative.Ok)
            {
                Close();
                error = $"{ch.Name} 通道初始化失败。\n\n"
                      + $"当前波特率：{baud.Name}（T0=0x{baud.T0:X2}, T1=0x{baud.T1:X2}）。\n"
                      + "若是 40K/80K/200K/400K/666K 或 33.33K/66.66K/83.33K 这类扩展档位，"
                      + "有可能是本机固件不支持该档位，请换用常规波特率试试。";
                return false;
            }

            uint sr = ch.Start();
            if (sr == CanNative.DeviceGone) { Close(); error = "启动时设备已掉线"; return false; }
            if (sr != CanNative.Ok)
            {
                ch.Reset();
                Close();
                error = $"{ch.Name} 通道启动失败。";
                return false;
            }
        }

        return true;
    }

    private string ReadBoardInfo()
    {
        var info = new VCI_BOARD_INFO();
        uint r = CanNative.VCI_ReadBoardInfo(CanNative.DeviceTypeUsbCan2, _deviceInd, &info);
        if (r != CanNative.Ok) return "（读取设备信息失败）";

        // info 是栈上局部结构体，它的 fixed 缓冲本来就不可移动，所以不需要 fixed 语句，
        // 缓冲名会隐式转换成指针。
        string serial = FixedToString(info.str_Serial_Num, 20);
        string type = FixedToString(info.str_hw_Type, 40);
        return $"HW {info.hw_Version >> 8}.{info.hw_Version & 0xFF} / "
             + $"FW {info.fw_Version >> 8}.{info.fw_Version & 0xFF} / "
             + $"{type} / SN {serial} / {info.can_Num} 通道";
    }

    private static string FixedToString(byte* p, int max)
    {
        int len = 0;
        while (len < max && p[len] != 0) len++;
        return Encoding.ASCII.GetString(p, len).Trim();
    }

    /// <summary>幂等：无论调用几次，实际只关一次。</summary>
    internal void Close()
    {
        if (!IsOpen) return;
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;

        for (int i = 0; i < _channels.Length; i++)
        {
            try { _channels[i].Reset(); } catch { /* 关设备途中出错就没必要上报了 */ }
        }

        CanNative.VCI_CloseDevice(CanNative.DeviceTypeUsbCan2, _deviceInd);
        Volatile.Write(ref _opened, 0);
        _boardInfo = string.Empty;
    }

    public void Dispose() => Close();
}
