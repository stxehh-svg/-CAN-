using System.Runtime.InteropServices;

namespace CanTool.Native;

// 与 ControlCAN.h 逐字段对应。
//
// 为什么用 unsafe fixed 缓冲而不是 [MarshalAs(UnmanagedType.ByValArray)]：
// fixed 让结构体保持 blittable —— sizeof(T) 可用、数组能以 T* 零拷贝传递，
// 无需每次调用做 Marshal.StructureToPtr/PtrToStructure 往返。接收时一次要传
// 2500 个元素的数组，非 blittable 结构体会逐元素 marshal 甚至直接失败。
// 厂商自带 C# 示例（C#_Example(VS2019)\WindowsApplication1\Form1.cs）用的就是这个写法。
//
// 不要加 [StructLayout(Pack = 1)]：默认顺序布局已与 C 端尺寸一致，
// 强制 Pack=1 是给后来新增结构体的人埋雷。尺寸由 Program.cs 的启动断言校验。

/// <summary>CAN 帧。sizeof == 24。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VCI_CAN_OBJ
{
    public uint ID;             // 裸 ID：标准帧 11 位 / 扩展帧 29 位，由 ExternFlag 区分。
                                // 不要按某些 ZLG 风格示例那样把 0x80000000 或进 ID。
    public uint TimeStamp;      // 0.1ms 为单位，自适配器上电起算；仅接收帧有意义
    public byte TimeFlag;       // 为 1 时 TimeStamp 有效；仅接收帧有意义

    // 发送帧类型。=0 正常发送（发送失败会自动重发，重发超时时间 1 秒）；
    // =1 单次发送（只发一次，仲裁失败不重发）。
    // API 手册 2.1.3 节明确警告：多节点通信时务必设为 0，否则会出现发送丢帧。
    // ⚠ 厂商 C# 示例把本字段注释为「发送标志。保留，未用」，与手册矛盾 —— 以手册为准。
    public byte SendType;

    public byte RemoteFlag;     // 0=数据帧 1=远程帧
    public byte ExternFlag;     // 0=标准帧(11位) 1=扩展帧(29位)
    public byte DataLen;        // DLC。远程帧也必须设置，否则会发出 DLC=0 的错误帧。
    public fixed byte Data[8];
    public fixed byte Reserved[3];
}

/// <summary>初始化参数。sizeof == 16。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct VCI_INIT_CONFIG
{
    public uint AccCode;
    public uint AccMask;
    public uint Reserved;
    public byte Filter;         // 1=接收所有类型 2=只收标准帧 3=只收扩展帧
    public byte Timing0;        // BTR0，见 BaudRateTable
    public byte Timing1;        // BTR1
    public byte Mode;           // 0=正常 1=只听 2=自发自收（回环自测）
}

/// <summary>设备信息。sizeof == 80。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VCI_BOARD_INFO
{
    public ushort hw_Version;
    public ushort fw_Version;
    public ushort dr_Version;
    public ushort in_Version;
    public ushort irq_Num;
    public byte can_Num;
    public fixed byte str_Serial_Num[20];
    public fixed byte str_hw_Type[40];
    // C 头里是 USHORT Reserved[4]（同样 8 字节）；用 byte[8] 规避对齐解释上的歧义
    public fixed byte Reserved[8];
}

/// <summary>智能滤波表记录。sizeof == 12。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct VCI_FILTER_RECORD
{
    public uint ExtFrame;       // 1=扩展帧 0=标准帧
    public uint Start;
    public uint End;
}
