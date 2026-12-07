using System.Globalization;
using System.Xml.Linq;

namespace PcCompanion.Core.Vdd;

/// <summary>
/// 生成 Virtual Display Driver 的 vdd_settings.xml。
/// 驱动启动时读取 <c>C:\VirtualDisplayDriver\vdd_settings.xml</c>，
/// 因此安装阶段一次性写入平板可能用到的分辨率，之后切换分辨率不需要再次提权或重启设备。
/// </summary>
public static class VddSettingsDocument
{
    /// <summary>覆盖小米 Pad 6 Pro（16:10）与常见 16:9 平板/显示器的默认模式。</summary>
    public static readonly (int Width, int Height)[] DefaultResolutions =
    {
        (1920, 1200),
        (2560, 1600),
        (2880, 1800),
        (1920, 1080),
        (2560, 1440),
        (1280, 800),
        // 竖屏使用。
        (1200, 1920),
        (1600, 2560),
        (800, 1280),
    };

    public static readonly int[] DefaultRefreshRates = { 60, 90, 120 };

    /// <summary>合并已有配置并补齐所需分辨率，保留用户已配置的显示器数量与其他选项。</summary>
    public static string Merge(string existingXml, IEnumerable<(int Width, int Height)> resolutions)
    {
        var document = XDocument.Parse(existingXml, LoadOptions.PreserveWhitespace);
        var root = document.Root ?? throw new InvalidOperationException("vdd_settings.xml 缺少根节点。");

        var monitors = root.Element("monitors");
        if (monitors is null)
        {
            monitors = new XElement("monitors", new XElement("count", 1));
            root.AddFirst(monitors);
        }
        else if (monitors.Element("count") is null)
        {
            monitors.Add(new XElement("count", 1));
        }

        var global = root.Element("global");
        if (global is null)
        {
            global = new XElement("global");
            root.Add(global);
        }

        var existingRates = global.Elements("g_refresh_rate")
            .Select(element => ParseInt(element.Value))
            .Where(value => value is > 0)
            .ToHashSet();
        foreach (var rate in DefaultRefreshRates.Where(rate => existingRates.Add(rate)).OrderBy(rate => rate))
        {
            global.Add(new XElement("g_refresh_rate", rate));
        }

        var resolutionRoot = root.Element("resolutions");
        if (resolutionRoot is null)
        {
            resolutionRoot = new XElement("resolutions");
            root.Add(resolutionRoot);
        }

        var existingModes = resolutionRoot.Elements("resolution")
            .Select(element => (
                Width: ParseInt(element.Element("width")?.Value),
                Height: ParseInt(element.Element("height")?.Value)))
            .Where(mode => mode.Width > 0 && mode.Height > 0)
            .ToHashSet();

        foreach (var (width, height) in resolutions)
        {
            if (width <= 0 || height <= 0 || !existingModes.Add((width, height)))
            {
                continue;
            }

            resolutionRoot.Add(
                new XElement(
                    "resolution",
                    new XElement("width", width),
                    new XElement("height", height),
                    new XElement("refresh_rate", 60)));
        }

        return document.Declaration is null
            ? document.ToString()
            : document.Declaration + Environment.NewLine + document.ToString();
    }

    /// <summary>把默认模式转成协议与选择器使用的模式列表。</summary>
    public static IReadOnlyList<DisplayModeOption> BuildDefaultModeOptions()
    {
        return DefaultResolutions
            .Select(mode => new DisplayModeOption(mode.Width, mode.Height, 60))
            .ToArray();
    }

    private static int ParseInt(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : 0;
}
