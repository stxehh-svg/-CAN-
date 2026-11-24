using CanTool.Core;
using CanTool.Native;

namespace CanTool.Device;

/// <summary>一个 CAN 通道的收发操作。</summary>
internal sealed unsafe class CanChannel : ICanTransmitter
{
    /// <summary>驱动为每个通道设了约 2500 帧接收缓存；接收数组按此大小分配，一次读空。</summary>
    internal const int RxBufferFrames = 2500;

    private readonly uint _deviceInd;
    private readonly uint _canInd;

    /// <summary>常驻接收缓冲。2500 × 24 = 60KB，属大对象堆 —— 开设备时分配一次，绝不在每次调用里分配。</summary>
    private readonly VCI_CAN_OBJ[] _rxBuf = new VCI_CAN_OBJ[RxBufferFrames];

    internal CanChannel(uint deviceInd, uint canInd)
    {
        _deviceInd = deviceInd;
        _canInd = canInd;
    }

    internal int Index => (int)_canInd;
    internal string Name => _canInd == CanNative.Channel2 ? "CAN2" : "CAN1";

    internal uint Init(in VCI_INIT_CONFIG config)
    {
        var cfg = config;                       // 取本地副本以便取地址（in 参数不能直接取址）
        return CanNative.VCI_InitCAN(CanNative.DeviceTypeUsbCan2, _deviceInd, _canInd, &cfg);
    }

    internal uint Start() => CanNative.VCI_StartCAN(CanNative.DeviceTypeUsbCan2, _deviceInd, _canInd);

    internal uint Reset() => CanNative.VCI_ResetCAN(CanNative.DeviceTypeUsbCan2, _deviceInd, _canInd);

    internal uint ClearBuffer() => CanNative.VCI_ClearBuffer(CanNative.DeviceTypeUsbCan2, _deviceInd, _canInd);

    /// <summary>
    /// 发一帧。每次只发 1 帧——厂商说明书的建议（"建议设为 1，每次发送单帧，以提高发送效率"），
    /// 而且批量突发正是冲垮那个 20 帧内部缓冲的写法。
    /// </summary>
    public int Transmit(in CanFrame frame)
    {
        // obj 是栈上局部变量：&obj 无需 fixed、零 pin、零 GC 交互。
        // 发送调用点是延迟预算最紧的地方，刻意做到零分配。
        VCI_CAN_OBJ obj = default;
        frame.ToNative(ref obj);

        uint r = CanNative.VCI_Transmit(CanNative.DeviceTypeUsbCan2, _deviceInd, _canInd, &obj, 1);
        if (r == CanNative.DeviceGone) return -1;
        return r == 1 ? 1 : 0;      // r == 0 表示内部 20 帧缓冲没收下，不是成功
    }

    /// <summary>
    /// 把接收缓存里的帧全部读出来追加到 <paramref name="sink"/>。
    /// 说明书说可以忽略 VCI_GetReceiveNum 直接循环调 VCI_Receive，这里就这么做。
    /// </summary>
    /// <returns>读到的帧数；-1 表示设备掉线。</returns>
    internal int DrainReceived(List<RxFrame> sink)
    {
        int total = 0;
        while (true)
        {
            uint n;
            fixed (VCI_CAN_OBJ* p = &_rxBuf[0])
            {
                // WaitTime 是保留参数，驱动忽略它
                n = CanNative.VCI_Receive(CanNative.DeviceTypeUsbCan2, _deviceInd, _canInd, p, RxBufferFrames, 0);
            }

            if (n == CanNative.DeviceGone) return -1;
            if (n == 0) break;                       // 真的空了，调用方可以睡一下

            for (uint i = 0; i < n; i++)
            {
                var raw = _rxBuf[i];
                var frame = CanFrame.FromNative(ref raw);
                sink.Add(new RxFrame(frame, raw.TimeStamp, (int)_canInd));
                total++;
            }
        }
        return total;
    }
}
