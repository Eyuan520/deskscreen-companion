using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace PcCompanion.Core.Mirror;

/// <summary>
/// 基于 DXGI Desktop Duplication 的主屏采集。不依赖任何显示驱动，也不需要安装虚拟显示器。
/// 采集结果以 BGRA 像素输出，供后续转换为 NV12 并编码。
/// </summary>
public sealed class DesktopDuplicator : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIOutputDuplication _duplication;
    private readonly ID3D11Texture2D _staging;
    private readonly int _monitorIndex;
    private bool _hasFrame;
    private bool _disposed;
    private byte[]? _pointerShape;
    private OutduplPointerShapeInfo _pointerShapeInfo;
    private bool _hasPointerShape;
    private bool _pointerForceOpaque;

    private const uint PointerShapeColor = 2;
    private const uint PointerShapeMaskedColor = 4;
    private const uint PointerShapeMonochrome = 1;

    private DesktopDuplicator(
        ID3D11Device device,
        ID3D11DeviceContext context,
        IDXGIOutputDuplication duplication,
        ID3D11Texture2D staging,
        int width,
        int height,
        int monitorIndex,
        int left,
        int top)
    {
        _device = device;
        _context = context;
        _duplication = duplication;
        _staging = staging;
        Width = width;
        Height = height;
        _monitorIndex = monitorIndex;
        Left = left;
        Top = top;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>显示器在虚拟桌面中的左上角 X 坐标，用于触控坐标映射。</summary>
    public int Left { get; }

    /// <summary>显示器在虚拟桌面中的左上角 Y 坐标，用于触控坐标映射。</summary>
    public int Top { get; }

    public int MonitorIndex => _monitorIndex;

    /// <summary>诊断用：最近一帧是否报告光标可见。</summary>
    public bool LastPointerVisible { get; private set; }

    /// <summary>诊断用：最近一帧报告的光标形状字节数。</summary>
    public int LastPointerShapeBytes { get; private set; }

    /// <summary>诊断用：是否已缓存光标形状。</summary>
    public bool HasPointerShape => _hasPointerShape;

    /// <summary>诊断用：最近一次光标形状读取失败的原因。</summary>
    public string? LastPointerError { get; private set; }

    /// <summary>诊断用：首次绘制光标时的形状细节。</summary>
    public string? LastPointerDetail { get; private set; }

    private bool _pointerInfoLogged;

    public static DesktopDuplicator Create(int monitorIndex) => CreateCore(monitorIndex, null);

    /// <summary>
    /// 按虚拟桌面坐标查找显示器。扩展屏使用平板请求的分辨率与摆放位置，
    /// 直接匹配坐标比依赖显示器序号更稳定。
    /// </summary>
    public static DesktopDuplicator CreateForBounds(int left, int top, int width, int height) =>
        CreateCore(-1, (candidateLeft, candidateTop, candidateWidth, candidateHeight) =>
            candidateLeft == left &&
            candidateTop == top &&
            candidateWidth == width &&
            candidateHeight == height);

    private static DesktopDuplicator CreateCore(
        int monitorIndex,
        Func<int, int, int, int, bool>? boundsPredicate)
    {
        var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
        var creation = D3D11.D3D11CreateDevice(
            null!,
            DriverType.Hardware,
            flags,
            null!,
            out var device,
            out _,
            out var context);
        if (creation.Failure || device is null || context is null)
        {
            throw new InvalidOperationException($"D3D11 设备创建失败：0x{creation.Code:X8}");
        }

        IDXGIAdapter1? adapter = null;
        IDXGIOutput? output = null;
        var matches = 0;
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; adapter is null; i++)
            {
                var adapterResult = factory.EnumAdapters1(i, out var candidate);
                if (adapterResult.Failure || candidate is null)
                {
                    break;
                }

                var matched = false;
                for (uint j = 0; !matched; j++)
                {
                    var outputResult = candidate.EnumOutputs(j, out var candidateOutput);
                    if (outputResult.Failure || candidateOutput is null)
                    {
                        break;
                    }

                    var description = candidateOutput.Description;
                    if (description.AttachedToDesktop)
                    {
                        var outputBounds = description.DesktopCoordinates;
                        var candidateLeft = outputBounds.Left;
                        var candidateTop = outputBounds.Top;
                        var candidateWidth = outputBounds.Right - outputBounds.Left;
                        var candidateHeight = outputBounds.Bottom - outputBounds.Top;
                        var isTarget = boundsPredicate is null
                            ? matches++ == monitorIndex
                            : boundsPredicate(candidateLeft, candidateTop, candidateWidth, candidateHeight);
                        if (isTarget)
                        {
                            adapter = candidate;
                            output = candidateOutput;
                            matched = true;
                            break;
                        }
                    }

                    candidateOutput.Dispose();
                }

                if (!matched)
                {
                    candidate.Dispose();
                }
            }

            if (adapter is null || output is null)
            {
                throw new InvalidOperationException(boundsPredicate is null
                    ? $"未找到显示器 {monitorIndex}，请确认显示器已连接并处于活动状态。"
                    : "未找到虚拟显示器，请确认扩展屏驱动已正确安装并启用。");
            }

            var bounds = output.Description.DesktopCoordinates;
            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            if (width <= 0 || height <= 0)
            {
                throw new InvalidOperationException("显示器尺寸无效，无法开始镜像。");
            }

            // duplication 需要移交给 DesktopDuplicator 长期持有，因此不能用 using 提前释放。
            using var output1 = output.QueryInterface<IDXGIOutput1>();
            var duplication = output1.DuplicateOutput(device);

            var stagingDesc = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None,
            };
            var staging = device.CreateTexture2D(stagingDesc);

            output.Dispose();
            adapter.Dispose();

            return new DesktopDuplicator(
                device,
                context,
                duplication,
                staging,
                width,
                height,
                monitorIndex,
                bounds.Left,
                bounds.Top);
        }
        catch
        {
            output?.Dispose();
            adapter?.Dispose();
            context.Dispose();
            device.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 采集一帧。桌面没有更新而超时时返回 null（不算错误）。
    /// </summary>
    public byte[]? TryCapture(int timeoutMs, out long capturedAtMs)
    {
        capturedAtMs = 0;
        if (_disposed)
        {
            return null;
        }

        var acquire = _duplication.AcquireNextFrame((uint)timeoutMs, out var frameInfo, out var resource);
        if (acquire.Failure)
        {
            // DXGI_ERROR_WAIT_TIMEOUT：桌面画面没有变化。
            return null;
        }

        try
        {
            using var texture = resource.QueryInterface<ID3D11Texture2D>();
            _context.CopyResource(_staging, texture);
            var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var rowPitch = (int)mapped.RowPitch;
                var targetPitch = Width * 4;
                var bytes = new byte[targetPitch * Height];
                for (var row = 0; row < Height; row++)
                {
                    Marshal.Copy(
                        IntPtr.Add(mapped.DataPointer, row * rowPitch),
                        bytes,
                        row * targetPitch,
                        targetPitch);
                }

                // 桌面复制不包含光标，需要按系统报告的光标位置与形状自行叠加。
                LastPointerVisible = frameInfo.PointerPosition.Visible;
                LastPointerShapeBytes = (int)frameInfo.PointerShapeBufferSize;
                if (frameInfo.PointerShapeBufferSize > 0)
                {
                    UpdatePointerShape(frameInfo.PointerShapeBufferSize);
                }

                if (LastPointerVisible)
                {
                    DrawPointer(bytes, targetPitch, frameInfo.PointerPosition.Position.X, frameInfo.PointerPosition.Position.Y);
                }

                capturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _hasFrame = true;
                return bytes;
            }
            finally
            {
                _context.Unmap(_staging, 0);
            }
        }
        finally
        {
            resource.Dispose();
            _duplication.ReleaseFrame();
        }
    }

    /// <summary>
    /// 读取系统当前光标形状。形状只在形状变化时由 DXGI 提供新数据，
    /// 因此缓存后每帧只按新位置重绘。
    /// </summary>
    private void UpdatePointerShape(uint bufferSize)
    {
        var buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            var result = _duplication.GetFramePointerShape(
                bufferSize,
                buffer,
                out var requiredSize,
                out var info);
            if (result.Failure || requiredSize == 0)
            {
                LastPointerError = $"GetFramePointerShape failed=0x{result.Code:X8} required={requiredSize}";
                return;
            }

            if (_pointerShape is null || _pointerShape.Length < requiredSize)
            {
                _pointerShape = new byte[requiredSize];
            }

            Marshal.Copy(buffer, _pointerShape, 0, (int)requiredSize);
            _pointerShapeInfo = info;
            _hasPointerShape = true;
            LastPointerError = null;

            // 部分光标形状的 alpha 通道全为 0（旧式箭头），此时按不透明处理，否则会整块跳过。
            _pointerForceOpaque = false;
            if (info.Type == PointerShapeColor || info.Type == PointerShapeMaskedColor)
            {
                var maxAlpha = 0;
                for (var i = 3; i < (int)requiredSize; i += 4)
                {
                    if (_pointerShape[i] > maxAlpha)
                    {
                        maxAlpha = _pointerShape[i];
                    }
                }

                _pointerForceOpaque = maxAlpha == 0;
            }
        }
        catch (Exception ex)
        {
            _hasPointerShape = false;
            LastPointerError = ex.Message;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>按光标热点把形状合成到 BGRA 帧上。</summary>
    private void DrawPointer(byte[] target, int targetPitch, int positionX, int positionY)
    {
        var shape = _pointerShape;
        if (!_hasPointerShape || shape is null)
        {
            return;
        }

        var info = _pointerShapeInfo;
        var width = (int)info.Width;
        var height = (int)info.Height;
        var pitch = (int)info.Pitch;
        if (!_pointerInfoLogged)
        {
            _pointerInfoLogged = true;
            LastPointerDetail = $"type={info.Type} w={width} h={height} pitch={pitch} " +
                                $"hot=({info.HotSpot.X},{info.HotSpot.Y}) pos=({positionX},{positionY}) " +
                                $"shapeLen={shape.Length}";
        }

        if (width <= 0 || height <= 0 || pitch <= 0)
        {
            return;
        }

        var left = positionX - info.HotSpot.X;
        var top = positionY - info.HotSpot.Y;

        if (info.Type == PointerShapeColor || info.Type == PointerShapeMaskedColor)
        {
            DrawColorPointer(target, targetPitch, shape, left, top, width, height, pitch,
                xor: info.Type == PointerShapeMaskedColor);
            return;
        }

        if (info.Type == PointerShapeMonochrome)
        {
            DrawMonochromePointer(target, targetPitch, shape, left, top, width, height, pitch);
        }
    }

    private void DrawColorPointer(
        byte[] target,
        int targetPitch,
        byte[] shape,
        int left,
        int top,
        int width,
        int height,
        int pitch,
        bool xor)
    {
        for (var row = 0; row < height; row++)
        {
            var y = top + row;
            if (y < 0 || y >= Height)
            {
                continue;
            }

            var sourceRow = row * pitch;
            var targetRow = y * targetPitch;
            for (var col = 0; col < width; col++)
            {
                var x = left + col;
                if (x < 0 || x >= Width)
                {
                    continue;
                }

                var source = sourceRow + col * 4;
                if (source + 3 >= shape.Length)
                {
                    continue;
                }

                var blue = shape[source];
                var green = shape[source + 1];
                var red = shape[source + 2];
                var alpha = _pointerForceOpaque ? (byte)255 : shape[source + 3];
                var destination = targetRow + x * 4;

                if (xor)
                {
                    // MASKED_COLOR：与桌面异或，alpha 为 0 时跳过。
                    if (alpha == 0)
                    {
                        continue;
                    }

                    target[destination] ^= blue;
                    target[destination + 1] ^= green;
                    target[destination + 2] ^= red;
                    continue;
                }

                if (alpha == 0)
                {
                    continue;
                }

                if (alpha == 255)
                {
                    target[destination] = blue;
                    target[destination + 1] = green;
                    target[destination + 2] = red;
                    continue;
                }

                // 半透明光标边缘按 alpha 混合，避免出现锯齿硬边。
                var inverse = 255 - alpha;
                target[destination] = (byte)((blue * alpha + target[destination] * inverse) / 255);
                target[destination + 1] = (byte)((green * alpha + target[destination + 1] * inverse) / 255);
                target[destination + 2] = (byte)((red * alpha + target[destination + 2] * inverse) / 255);
            }
        }
    }

    private void DrawMonochromePointer(
        byte[] target,
        int targetPitch,
        byte[] shape,
        int left,
        int top,
        int width,
        int height,
        int pitch)
    {
        // 单色光标的高度是实际高度的两倍：上半为 AND 掩码，下半为 XOR 掩码。
        var cursorHeight = height / 2;
        var maskRowBytes = (width + 7) / 8;
        for (var row = 0; row < cursorHeight; row++)
        {
            var y = top + row;
            if (y < 0 || y >= Height)
            {
                continue;
            }

            var andBase = row * pitch;
            var xorBase = (row + cursorHeight) * pitch;
            var targetRow = y * targetPitch;
            for (var col = 0; col < width; col++)
            {
                var x = left + col;
                if (x < 0 || x >= Width)
                {
                    continue;
                }

                var byteIndex = col >> 3;
                if (byteIndex >= maskRowBytes)
                {
                    continue;
                }

                var bit = 0x80 >> (col & 7);
                var andSet = (shape[andBase + byteIndex] & bit) != 0;
                var xorSet = (shape[xorBase + byteIndex] & bit) != 0;
                var destination = targetRow + x * 4;

                if (!andSet && !xorSet)
                {
                    // 黑色
                    target[destination] = 0;
                    target[destination + 1] = 0;
                    target[destination + 2] = 0;
                }
                else if (!andSet && xorSet)
                {
                    // 白色
                    target[destination] = 255;
                    target[destination + 1] = 255;
                    target[destination + 2] = 255;
                }
                else if (andSet && xorSet)
                {
                    // 反色
                    target[destination] = (byte)(255 - target[destination]);
                    target[destination + 1] = (byte)(255 - target[destination + 1]);
                    target[destination + 2] = (byte)(255 - target[destination + 2]);
                }
                // andSet && !xorSet：保留桌面像素
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {            return;
        }

        _disposed = true;
        if (_hasFrame)
        {
            try
            {
                _duplication.ReleaseFrame();
            }
            catch (Exception)
            {
                // 已释放或无待释放帧。
            }

            _hasFrame = false;
        }

        _staging.Dispose();
        _duplication.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
