using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CanTool.Core;

/// <summary>发送列表的一条，落盘形态。字段用可读的十六进制字符串，方便手改和比对。</summary>
internal sealed class StoredItem
{
    public bool Enabled { get; set; } = true;

    /// <summary>帧 ID，十六进制字符串，不带 0x。</summary>
    public string Id { get; set; } = "000";

    public bool Extended { get; set; }
    public bool Remote { get; set; }
    public int Dlc { get; set; } = 8;

    /// <summary>数据域，空格分隔的十六进制。</summary>
    public string Data { get; set; } = "00 00 00 00 00 00 00 00";

    public int IntervalMs { get; set; } = 100;

    /// <summary>"normal" 或 "single"。</summary>
    public string SendType { get; set; } = "normal";
}

internal sealed class StoredList
{
    public int Version { get; set; } = 1;
    public string SavedAt { get; set; } = "";
    public List<StoredItem> Items { get; set; } = [];
}

/// <summary>
/// 发送列表的存取。
///
/// 两个用途：
///   · 会话自动保存 —— 关软件时写 %APPDATA%\CanTool\session.json，下次启动自动读回来
///   · 手动导入导出 —— 用户选路径，用来存多个列表变体或跟别人交换
/// 两者用同一个格式。
/// </summary>
internal static class ListStore
{
    internal const string FileExtension = ".json";

    /// <summary>
    /// 不带 BOM 的 UTF-8。
    /// 注意 <c>Encoding.UTF8</c> 是<b>带 BOM</b> 的——.NET 自己读回去没问题（会自动剥掉），
    /// 所以往返测试发现不了；但 Python 的 json.load、不少严格的 JSON 解析器会直接拒绝带 BOM 的文件。
    /// 这个文件是要给人手改、也可能喂给别的工具的，所以必须不带 BOM。
    /// </summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,                                  // 可读、可手改
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,

        // 写成 camelCase（JSON 的通行写法），读的时候不区分大小写。
        // 读不区分大小写很关键：这个文件是给人手改、也可能被别的工具生成的，
        // 属性名大小写对不上时 STJ 默认会静默不赋值（然后所有条目都退回初始值），
        // 表现为"文件明明有内容却读出来是空的"——这种静默失败最难查。
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>会话文件位置。放 %APPDATA% 而不是程序目录，免得程序装在只读位置时写不进去。</summary>
    internal static string SessionPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "CanTool",
        "session" + FileExtension);

    // ---- 转换 ----

    internal static StoredItem FromSendItem(SendItem item)
    {
        var f = item.Frame;
        return new StoredItem
        {
            Enabled = item.Enabled,
            Id = f.Id.ToString(f.Extended ? "X8" : "X3", CultureInfo.InvariantCulture),
            Extended = f.Extended,
            Remote = f.Remote,
            Dlc = f.Dlc,
            Data = HexUtil.Format(f.Data, f.Dlc),
            IntervalMs = item.IntervalMs,
            SendType = f.SendType == CanSendType.SingleShot ? "single" : "normal",
        };
    }

    /// <summary>还原成帧。失败时给出人读的原因（导入时连同条目序号一起报给用户）。</summary>
    internal static bool TryToFrame(StoredItem s, out CanFrame frame, out string error)
    {
        frame = null!;
        error = string.Empty;

        if (s.Dlc is < 0 or > 8) { error = $"DLC {s.Dlc} 越界（应为 0-8）"; return false; }
        if (!HexUtil.TryParseId(s.Id, s.Extended, out uint id, out error)) return false;

        // 容忍数据域的字节数与 DLC 不一致：按 DLC 截断或补零，比直接拒绝更实用
        if (!TryParseDataLoose(s.Data, out byte[] data, out error)) return false;

        var padded = new byte[8];
        Array.Copy(data, padded, Math.Min(data.Length, 8));

        frame = new CanFrame(
            id,
            s.Extended,
            s.Remote,
            (byte)s.Dlc,
            padded,
            string.Equals(s.SendType, "single", StringComparison.OrdinalIgnoreCase)
                ? CanSendType.SingleShot
                : CanSendType.Normal);
        return true;
    }

    private static bool TryParseDataLoose(string? text, out byte[] data, out string error)
    {
        data = new byte[8];
        error = string.Empty;

        var sb = new System.Text.StringBuilder();
        foreach (char c in text ?? string.Empty)
        {
            if (char.IsWhiteSpace(c) || c is '-' or '_' or ',') continue;
            sb.Append(c);
        }
        var s = sb.ToString();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];

        if (s.Length % 2 != 0) { error = $"数据域「{text}」的十六进制位数是奇数"; return false; }
        if (s.Length > 16) { error = $"数据域「{text}」超过 8 字节"; return false; }

        for (int i = 0; i < s.Length / 2; i++)
        {
            if (!byte.TryParse(s.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out data[i]))
            {
                error = $"数据域第 {i + 1} 个字节「{s.Substring(i * 2, 2)}」不是合法十六进制";
                return false;
            }
        }
        return true;
    }

    // ---- 读写 ----

    internal static void Save(string path, IEnumerable<SendItem> items)
    {
        var stored = new StoredList
        {
            Version = 1,
            SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Items = [.. items.Select(FromSendItem)],
        };

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // 先写临时文件再替换：中途崩了也不会把好文件写坏
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(stored, Options), Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>读回列表。文件不存在返回 false 且不报错（首次运行就是这种情况）。</summary>
    internal static bool TryLoad(string path, out List<SendItem> items, out string error)
    {
        items = [];
        error = string.Empty;

        if (!File.Exists(path)) return false;

        StoredList? stored;
        try
        {
            // 读的时候用 File.ReadAllText 自动探测编码，所以别人给的带 BOM 的文件也能吃进来
            stored = JsonSerializer.Deserialize<StoredList>(File.ReadAllText(path), Options);
        }
        catch (Exception ex)
        {
            error = $"解析失败：{ex.Message}";
            return false;
        }

        if (stored is null) { error = "文件内容是空的"; return false; }
        if (stored.Items is null) { error = "文件里没有 items 数组"; return false; }
        // items 为空数组是合法情况（用户清空过列表），交给调用方按"空列表"处理

        var bad = new List<string>();
        int id = 1;
        for (int i = 0; i < stored.Items.Count; i++)
        {
            var s = stored.Items[i];
            if (!TryToFrame(s, out var frame, out string why))
            {
                bad.Add($"第 {i + 1} 条：{why}");
                continue;
            }
            var item = new SendItem(id++, frame, s.IntervalMs, s.Enabled);
            items.Add(item);
        }

        if (bad.Count > 0) error = string.Join("\n", bad.Take(8));

        // 文件解析成功就算成功——空的 items 是合法的（用户清空过列表），
        // 不能当成失败，否则下次启动会把示例数据又塞回来。
        // 坏条目跳过并通过 error 如实上报，不静默吞掉。
        return true;
    }

    /// <summary>导出时的默认文件名。</summary>
    internal static string SuggestExportName()
        => $"发送列表_{DateTime.Now:yyyyMMdd_HHmmss}{FileExtension}";
}
