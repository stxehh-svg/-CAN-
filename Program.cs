using System.Runtime.InteropServices;
using System.Text;
using CanTool.Native;

namespace CanTool;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // --check [报告文件]：只跑启动自检并把结果写出来，不开界面。
        // 便于脚本验证，也便于在没有图形环境的地方排查。
        // 本程序是 WinExe，没有自己的控制台，所以结果同时尽力写到控制台和指定的文件。
        int checkIdx = Array.FindIndex(args, a => string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase));
        if (checkIdx >= 0)
        {
            string? reportPath = checkIdx + 1 < args.Length && !args[checkIdx + 1].StartsWith('-')
                ? args[checkIdx + 1]
                : null;
            Environment.ExitCode = RunCheck(reportPath);
            return;
        }

        ApplicationConfiguration.Initialize();

        if (!Preflight(out string error))
        {
            MessageBox.Show(error, "启动自检失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.Run(new Ui.MainForm());
    }

    private static int RunCheck(string? reportPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== CanTool 启动自检 ===");
        sb.AppendLine($"程序目录：{AppContext.BaseDirectory}");

        bool ok = Preflight(out string error);
        if (ok)
        {
            sb.AppendLine("自检通过：ControlCAN.dll 存在且是 x64，结构体布局与 C 头文件一致。");
            int count;
            try { count = Device.CanDevice.FindDeviceCount(); }
            catch (Exception ex) { count = -1; sb.AppendLine($"查询适配器数量失败：{ex.Message}"); }
            sb.AppendLine(count >= 0
                ? $"适配器数量：{count}（0 表示没插或驱动没装）"
                : "适配器数量：查询失败");

            // 设备在的话顺便做一次只读探测：打开 → 读板卡信息 → 关闭。
            // 不初始化 CAN、不启动、不发任何帧，所以不会影响总线。
            if (count > 0)
            {
                string info = Device.CanDevice.Probe(0);
                sb.AppendLine($"板卡信息：{info}");
            }
        }
        else
        {
            sb.AppendLine("自检失败：");
            sb.AppendLine(error);
        }

        string report = sb.ToString();
        try { Console.Write(report); } catch { /* WinExe 没有控制台时会抛，忽略 */ }
        if (reportPath is not null)
        {
            try { File.WriteAllText(reportPath, report, Encoding.UTF8); } catch { /* 写不了就算了 */ }
        }
        return ok ? 0 : 1;
    }

    /// <summary>
    /// 启动自检。两件事都能在点第一个按钮之前把最难查的故障变成一条明确的提示：
    ///   1. 结构体尺寸 —— 布局错了会静默损坏每一帧，断言把"为什么字节全错位"从一周排查变成一行报错；
    ///   2. DLL 架构 —— 混入 x86 副本会在首次调用时抛 BadImageFormatException。
    /// </summary>
    private static bool Preflight(out string error)
    {
        error = string.Empty;
        var sb = new StringBuilder();

        string dllPath = Path.Combine(AppContext.BaseDirectory, "ControlCAN.dll");
        if (!File.Exists(dllPath))
        {
            error = $"找不到 ControlCAN.dll。\n\n应位于：\n{dllPath}\n\n"
                  + "请把《CAN分析仪资料》里 二次开发库文件\\x64(64bit)\\ControlCAN.dll 放到程序目录下。";
            return false;
        }

        if (!CheckPeMachine(dllPath, out ushort machine))
        {
            error = $"无法解析 {dllPath} 的 PE 头，文件可能已损坏。";
            return false;
        }
        if (machine != 0x8664)
        {
            string what = machine == 0x014C ? "32 位 (x86)" : $"架构 0x{machine:X4}";
            error = $"ControlCAN.dll 是{what}的，但本程序是 64 位编译，加载时必然失败。\n\n"
                  + "请换用 二次开发库文件\\x64(64bit)\\ControlCAN.dll。";
            return false;
        }

        if (!CheckStructLayouts(out string layoutError))
        {
            error = "驱动结构体布局与 C 头文件不一致，收发数据会错位。\n\n" + layoutError;
            return false;
        }

        return true;
    }

    private static unsafe bool CheckStructLayouts(out string error)
    {
        error = string.Empty;
        var sb = new StringBuilder();

        void Check(string name, int actual, int expected)
        {
            if (actual != expected) sb.AppendLine($"  {name}：应为 {expected} 字节，实际 {actual} 字节");
        }

        Check("VCI_CAN_OBJ", sizeof(VCI_CAN_OBJ), 24);
        Check("VCI_INIT_CONFIG", sizeof(VCI_INIT_CONFIG), 16);
        Check("VCI_BOARD_INFO", sizeof(VCI_BOARD_INFO), 80);
        Check("VCI_FILTER_RECORD", Marshal.SizeOf<VCI_FILTER_RECORD>(), 12);

        error = sb.ToString();
        return sb.Length == 0;
    }

    /// <summary>读 PE 头的 Machine 字段（e_lfanew@0x3C → PE 签名 → Machine@+4）。</summary>
    private static bool CheckPeMachine(string path, out ushort machine)
    {
        machine = 0;
        try
        {
            using var fs = File.OpenRead(path);
            var head = new byte[0x40];
            if (fs.Read(head, 0, head.Length) < head.Length) return false;

            int lfanew = BitConverter.ToInt32(head, 0x3C);
            if (lfanew <= 0 || lfanew > fs.Length - 6) return false;

            fs.Seek(lfanew, SeekOrigin.Begin);
            var pe = new byte[6];
            if (fs.Read(pe, 0, 6) < 6) return false;
            if (pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0) return false;

            machine = BitConverter.ToUInt16(pe, 4);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
