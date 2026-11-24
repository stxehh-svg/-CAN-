using CanTool.Core;

namespace CanTool.Device;

/// <summary>
/// 发送接缝。真实实现打到底层驱动，假实现用来在没有硬件的情况下测调度器节奏、
/// 丢帧计数和「边发边改」的无撕裂读保证。
/// </summary>
internal interface ICanTransmitter
{
    /// <returns>1 = 已成功入队；0 = 被丢弃（内部 20 帧缓冲满或仲裁失败）；-1 = 设备掉线。</returns>
    int Transmit(in CanFrame frame);
}
