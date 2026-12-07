using System.Threading.Tasks;

namespace PcCompanion.Core.Mirror;

/// <summary>
/// 把 DXGI 采集到的 BGRA 位图转换为 H.264 编码器需要的 NV12（BT.601 视频范围），
/// 并在同一次遍历中完成等比缩小，避免额外的中间缓冲。
/// </summary>
public static class BgraToNv12Converter
{
    /// <summary>
    /// 计算目标尺寸：宽度不超过 <paramref name="maxWidth"/>，高度按比例，且宽高都对齐到 16 的倍数。
    /// </summary>
    public static (int Width, int Height) ComputeTargetSize(int sourceWidth, int sourceHeight, int maxWidth)
    {
        var width = maxWidth > 0 ? Math.Min(sourceWidth, maxWidth) : sourceWidth;
        width = Math.Max(16, width & ~15);
        var height = (int)Math.Round(sourceHeight * (double)width / sourceWidth);
        height = Math.Max(16, (height + 15) & ~15);
        return (width, height);
    }

    /// <summary>
    /// 转换为 NV12。返回的数组长度为 width * height * 3 / 2，可复用传入的 <paramref name="destination"/>。
    /// </summary>
    public static byte[] Convert(
        byte[] bgra,
        int sourceWidth,
        int sourceHeight,
        int width,
        int height,
        byte[]? destination = null)
    {
        var required = width * height * 3 / 2;
        var nv12 = destination is not null && destination.Length == required ? destination : new byte[required];
        var uvPlaneOffset = width * height;
        var sourceStride = sourceWidth * 4;
        var scaleX = (double)sourceWidth / width;
        var scaleY = (double)sourceHeight / height;
        var sameSize = sourceWidth == width && sourceHeight == height;

        Parallel.For(0, height, row =>
        {
            var y0 = (int)(row * scaleY);
            var y1 = Math.Min(sourceHeight, Math.Max(y0 + 1, (int)((row + 1) * scaleY)));
            var yOffset = row * width;
            for (var col = 0; col < width; col++)
            {
                int red, green, blue;
                if (sameSize)
                {
                    var index = y0 * sourceStride + col * 4;
                    blue = bgra[index];
                    green = bgra[index + 1];
                    red = bgra[index + 2];
                }
                else
                {
                    var x0 = (int)(col * scaleX);
                    var x1 = Math.Min(sourceWidth, Math.Max(x0 + 1, (int)((col + 1) * scaleX)));
                    long sumBlue = 0, sumGreen = 0, sumRed = 0;
                    for (var sy = y0; sy < y1; sy++)
                    {
                        var index = sy * sourceStride + x0 * 4;
                        for (var sx = x0; sx < x1; sx++, index += 4)
                        {
                            sumBlue += bgra[index];
                            sumGreen += bgra[index + 1];
                            sumRed += bgra[index + 2];
                        }
                    }

                    var count = Math.Max(1, (y1 - y0) * (x1 - x0));
                    blue = (int)(sumBlue / count);
                    green = (int)(sumGreen / count);
                    red = (int)(sumRed / count);
                }

                nv12[yOffset + col] = (byte)(((66 * red + 129 * green + 25 * blue + 128) >> 8) + 16);

                // NV12 的 UV 采样在 2x2 目标块上，使用块内首像素的色度即可满足桌面内容。
                if ((row & 1) == 0 && (col & 1) == 0)
                {
                    var uvIndex = uvPlaneOffset + (row >> 1) * width + col;
                    nv12[uvIndex] = (byte)Math.Clamp(((112 * blue - 74 * green - 38 * red + 128) >> 8) + 128, 0, 255);
                    nv12[uvIndex + 1] = (byte)Math.Clamp(((112 * red - 94 * green - 18 * blue + 128) >> 8) + 128, 0, 255);
                }
            }
        });

        return nv12;
    }
}
