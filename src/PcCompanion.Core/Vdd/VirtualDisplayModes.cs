namespace PcCompanion.Core.Vdd;

public sealed record DisplayModeOption(int Width, int Height, int RefreshRate);

/// <summary>
/// 按平板分辨率挑选虚拟显示器可用模式。
/// 优先完全匹配；否则选择宽高比最接近、面积最接近的模式，避免扩展屏被拉伸。
/// </summary>
public static class VirtualDisplayModes
{
    public static DisplayModeOption? Select(
        IReadOnlyList<DisplayModeOption> modes,
        int requestedWidth,
        int requestedHeight,
        int maxWidth)
    {
        if (modes.Count == 0)
        {
            return null;
        }

        var desiredWidth = requestedWidth > 0 ? requestedWidth : 1920;
        var desiredHeight = requestedHeight > 0 ? requestedHeight : 1200;
        if (maxWidth > 0 && desiredWidth > maxWidth)
        {
            desiredHeight = Math.Max(1, (int)Math.Round(desiredHeight * (double)maxWidth / desiredWidth));
            desiredWidth = maxWidth;
        }

        var exact = modes
            .Where(mode => mode.Width == desiredWidth && mode.Height == desiredHeight)
            .OrderByDescending(mode => RefreshScore(mode.RefreshRate))
            .FirstOrDefault();
        if (exact is not null)
        {
            return exact;
        }

        var targetAspect = (double)desiredWidth / desiredHeight;
        var targetArea = (double)desiredWidth * desiredHeight;
        return modes
            .OrderBy(mode => Math.Abs((double)mode.Width / mode.Height - targetAspect))
            .ThenBy(mode => Math.Abs((double)mode.Width * mode.Height - targetArea))
            .ThenByDescending(mode => mode.Width)
            .ThenByDescending(mode => RefreshScore(mode.RefreshRate))
            .First();
    }

    /// <summary>把同一分辨率的多档刷新率归并，保留最接近 60Hz 的一档。</summary>
    public static IReadOnlyList<DisplayModeOption> Normalize(IEnumerable<DisplayModeOption> modes)
    {
        return modes
            .Where(mode => mode.Width > 0 && mode.Height > 0)
            .GroupBy(mode => (mode.Width, mode.Height))
            .Select(group => group
                .OrderByDescending(mode => RefreshScore(mode.RefreshRate))
                .First())
            .OrderBy(mode => mode.Width)
            .ThenBy(mode => mode.Height)
            .ToArray();
    }

    private static int RefreshScore(int refreshRate) =>
        refreshRate switch
        {
            <= 0 => 0,
            60 => 1000,
            < 60 => 500 + refreshRate,
            _ => 500 - (refreshRate - 60),
        };
}
