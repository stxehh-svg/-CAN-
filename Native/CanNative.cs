using System.Runtime.InteropServices;

namespace CanTool.Native;

// ControlCAN.dll 的 P/Invoke 声明。
//
// 数组类参数一律声明为 T* 而非 ref：我们总是传显式 fixed 住缓冲区的地址，
// 这样 pin 的作用域在调用点可见，而不是隐式藏在 marshaler 里。
//
// 返回类型一律 uint（C 侧是 DWORD，无符号）。-1 用命名哨兵 DeviceGone 表达，
// 比 result > 0 式的判断可读得多，也不容易把 0 误当成功。
//
// 注意：这个 API 是纯数值的，没有任何 string 需要 marshal，
// 所以根本不存在 CharSet/ANSI 编码坑 —— 不要"顺手"给它加一个。

internal static class CanNative
{
    private const string Dll = "ControlCAN.dll";
    private const CallingConvention Cc = CallingConvention.StdCall;  // x64 忽略；x86 下才起作用

    internal const uint DeviceTypeUsbCan2 = 4;   // USBCAN-2A / USBCAN-2C / CANalyst-II

    internal const uint Ok = 1;
    internal const uint Fail = 0;

    /// <summary>设备不存在或 USB 掉线（C 侧的 -1）。</summary>
    internal const uint DeviceGone = 0xFFFFFFFF;

    internal const int Channel1 = 0;
    internal const int Channel2 = 1;
    internal const int ChannelCount = 2;

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern uint VCI_OpenDevice(uint deviceType, uint deviceInd, uint reserved);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern uint VCI_CloseDevice(uint deviceType, uint deviceInd);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern unsafe uint VCI_InitCAN(uint deviceType, uint deviceInd, uint canInd, VCI_INIT_CONFIG* config);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern unsafe uint VCI_ReadBoardInfo(uint deviceType, uint deviceInd, VCI_BOARD_INFO* info);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern uint VCI_StartCAN(uint deviceType, uint deviceInd, uint canInd);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern uint VCI_ResetCAN(uint deviceType, uint deviceInd, uint canInd);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern uint VCI_ClearBuffer(uint deviceType, uint deviceInd, uint canInd);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern uint VCI_GetReceiveNum(uint deviceType, uint deviceInd, uint canInd);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern unsafe uint VCI_Transmit(uint deviceType, uint deviceInd, uint canInd, VCI_CAN_OBJ* send, uint len);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern unsafe uint VCI_Receive(uint deviceType, uint deviceInd, uint canInd, VCI_CAN_OBJ* recv, uint len, int waitTime);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern uint VCI_UsbDeviceReset(uint deviceType, uint deviceInd, uint reserved);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern unsafe uint VCI_FindUsbDevice2(VCI_BOARD_INFO* info);

    [DllImport(Dll, CallingConvention = Cc)]
    internal static extern unsafe uint VCI_SetReference(uint deviceType, uint deviceInd, uint canInd, uint refType, void* data);

    internal const uint RefTypeAddFilter = 1;
    internal const uint RefTypeEnableFilter = 2;
    internal const uint RefTypeClearFilter = 3;
}
