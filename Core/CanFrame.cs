using CanTool.Native;

namespace CanTool.Core;

internal enum CanSendType : byte
{
    /// <summary>正常发送：发送失败会自动重发，重发超时时间 1 秒。多节点通信必须用这个。</summary>
    Normal = 0,

    /// <summary>单次发送：只发一次，仲裁失败不重发。仅建议单节点做信号发生器时使用。</summary>
    SingleShot = 1,
}

/// <summary>
/// 一帧 CAN 报文。<b>不可变</b>——所有字段 readonly，Data 在构造时克隆，任何地方都没有 setter。
///
/// 不可变性是「边发边改」安全的基础：不存在被改到一半的帧，读者要么拿到旧的完整对象，
/// 要么拿到新的完整对象。改动一律走 With* 方法产生新实例，再由 SendItem 用 Volatile.Write 发布。
/// </summary>
internal sealed class CanFrame
{
    internal const int MaxDlc = 8;

    internal readonly uint Id;
    internal readonly bool Extended;
    internal readonly bool Remote;
    internal readonly byte Dlc;

    /// <summary>长度恒为 8；前 Dlc 个字节有效。构造时克隆，外部拿不到可变引用。</summary>
    internal readonly byte[] Data;

    internal readonly CanSendType SendType;

    internal CanFrame(uint id, bool extended, bool remote, byte dlc, byte[] data, CanSendType sendType)
    {
        if (dlc > MaxDlc) throw new ArgumentOutOfRangeException(nameof(dlc), dlc, "DLC 不能超过 8");
        if (data.Length < MaxDlc) throw new ArgumentException("Data 数组长度必须是 8", nameof(data));

        Id = id;
        Extended = extended;
        Remote = remote;
        Dlc = dlc;
        Data = (byte[])data.Clone();
        SendType = sendType;
    }

    /// <summary>造一帧空数据，用于新增行。</summary>
    internal static CanFrame Empty()
        => new(0x123, extended: false, remote: false, dlc: 8, new byte[MaxDlc], CanSendType.Normal);

    // ---- With* 派生方法：每个可编辑字段一个，全部返回新实例 ----

    internal CanFrame WithData(byte[] data) => new(Id, Extended, Remote, Dlc, data, SendType);
    internal CanFrame WithId(uint id, bool extended) => new(id, extended, Remote, Dlc, Data, SendType);
    internal CanFrame WithDlc(byte dlc) => new(Id, Extended, Remote, dlc, Data, SendType);
    internal CanFrame WithFlags(bool extended, bool remote) => new(Id, extended, remote, Dlc, Data, SendType);
    internal CanFrame WithSendType(CanSendType st) => new(Id, Extended, Remote, Dlc, Data, st);

    // ---- 显示 ----

    internal string IdHex => HexUtil.FormatId(Id, Extended);
    internal string DataHex => Remote ? string.Empty : HexUtil.Format(Data, Dlc);
    internal string FormatText => Extended ? "扩展" : "标准";
    internal string TypeText => Remote ? "远程" : "数据";
    internal string SendTypeText => SendType == CanSendType.SingleShot ? "单次" : "正常";

    // ---- 与驱动结构体互转 ----

    /// <summary>拷进驱动结构体。注意 DataLen 无条件赋值——远程帧也必须带 DLC。</summary>
    internal unsafe void ToNative(ref VCI_CAN_OBJ obj)
    {
        obj.ID = Id;
        obj.TimeStamp = 0;
        obj.TimeFlag = 0;
        obj.SendType = (byte)SendType;
        obj.RemoteFlag = Remote ? (byte)1 : (byte)0;
        obj.ExternFlag = Extended ? (byte)1 : (byte)0;
        obj.DataLen = Dlc;              // ← 远程帧也必须设，否则发出 DLC=0 的错误帧
        fixed (byte* p = obj.Data)
        {
            for (int i = 0; i < MaxDlc; i++) p[i] = i < Data.Length ? Data[i] : (byte)0;
        }
    }

    internal static unsafe CanFrame FromNative(ref VCI_CAN_OBJ obj)
    {
        var data = new byte[MaxDlc];
        fixed (byte* p = obj.Data)
        {
            for (int i = 0; i < MaxDlc; i++) data[i] = p[i];
        }
        byte dlc = obj.DataLen > MaxDlc ? (byte)MaxDlc : obj.DataLen;
        return new CanFrame(
            obj.ID,
            extended: obj.ExternFlag != 0,
            remote: obj.RemoteFlag != 0,
            dlc,
            data,
            (CanSendType)obj.SendType);
    }
}

/// <summary>帧的传输方向。</summary>
internal enum FrameDirection
{
    /// <summary>从总线收到的。</summary>
    Rx,

    /// <summary>本机发出去的。</summary>
    Tx,
}

/// <summary>监视窗口里的一帧，附带时间标识、通道和方向。</summary>
internal sealed class RxFrame
{
    internal readonly CanFrame Frame;

    /// <summary>
    /// 0.1ms 为单位、自适配器上电起算（约 4.97 天回绕）。
    /// 接收帧是驱动给的硬件时间戳；发送帧由 <see cref="AdapterClock"/> 合成——见那里的说明。
    /// </summary>
    internal readonly uint TimeStampRaw;

    internal readonly int Channel;         // 0 = CAN1, 1 = CAN2
    internal readonly FrameDirection Direction;

    internal RxFrame(CanFrame frame, uint timeStampRaw, int channel, FrameDirection direction = FrameDirection.Rx)
    {
        Frame = frame;
        TimeStampRaw = timeStampRaw;
        Channel = channel;
        Direction = direction;
    }

    internal bool IsTx => Direction == FrameDirection.Tx;

    /// <summary>换算成毫秒。未校准的发送帧（TimeStampRaw == 0）显示为 – 而不是假的 0.0。</summary>
    internal string TimeMsText => TimeStampRaw == 0 ? "–" : (TimeStampRaw * 0.1).ToString("F1");

    internal string ChannelText => Channel == CanNative.Channel2 ? "CAN2" : "CAN1";
    internal string DirectionText => IsTx ? "发送" : "接收";
}
