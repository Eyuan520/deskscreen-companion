using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace PcCompanion.Core.Mirror;

/// <summary>
/// Media Foundation H.264 硬编码器。启用低延迟模式后逐帧输出 Annex B 码流，
/// 不在编码器内部缓冲帧，保证镜像的端到端延迟。
/// </summary>
public sealed class H264Encoder : IDisposable
{
    private static readonly Guid MajorTypeKey = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid SubTypeKey = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid AvgBitrateKey = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid FrameSizeKey = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRateKey = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid InterlaceModeKey = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid Mpeg2ProfileKey = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static readonly Guid MaxKeyframeSpacingKey = new("c7e5e5fb-1d1a-4f9a-bb1b-2c0f8b8dbb6e");
    private static readonly Guid PixelAspectRatioKey = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid AllSamplesIndependentKey = new("c9173739-5e56-461c-b713-46fb995cb95f");
    private static readonly Guid LowLatencyKey = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");

    private const uint MessageNotifyBeginStreaming = 0x10000000;
    private const uint MessageNotifyStartOfStream = 0x10000002;
    private const uint MessageNotifyEndOfStream = 0x10000001;
    private const uint MessageNotifyEndStreaming = 0x10000003;
    private const uint MessageCommandFlush = 0x00000000;

    /// <summary>提供的输出缓冲不足以容纳关键帧时，编码器返回该错误码。</summary>
    private const int MfEBufferTooLarge = unchecked((int)0xC00D36B1);

    /// <summary>编码器要求重新协商输出类型。</summary>
    private const int MfETransformStreamChange = unchecked((int)0xC00D36E5);

    private readonly IMFTransform _transform;
    private readonly int _width;
    private readonly int _height;
    private readonly int _fps;
    private readonly int _frameBytes;
    private long _frameIndex;
    private int _outputBufferSize;
    private bool _started;
    private bool _disposed;

    public H264Encoder(int width, int height, int fps, int bitrateKbps)
    {
        _width = width;
        _height = height;
        _fps = Math.Clamp(fps, 1, 60);
        _frameBytes = width * height * 3 / 2;
        _outputBufferSize = Math.Max(_frameBytes, 4 << 20);

        MediaFoundationLifetime.Acquire();
        try
        {
            _transform = ActivateEncoder();
            _transform.Attributes.Set(LowLatencyKey, 1u);

            var outputType = MediaFactory.MFCreateMediaType();
            outputType.Set(MajorTypeKey, MediaTypeGuids.Video);
            outputType.Set(SubTypeKey, VideoFormatGuids.H264);
            outputType.Set(AvgBitrateKey, (uint)Math.Clamp(bitrateKbps, 500, 60_000) * 1000u);
            outputType.Set(FrameSizeKey, Pack(width, height));
            outputType.Set(FrameRateKey, Pack(_fps, 1));
            outputType.Set(InterlaceModeKey, 2u);
            // Baseline profile：无 B 帧，解码端无需重排序，延迟最低且兼容性最好。
            outputType.Set(Mpeg2ProfileKey, 66u);
            outputType.Set(MaxKeyframeSpacingKey, (uint)_fps);
            outputType.Set(PixelAspectRatioKey, Pack(1, 1));
            _transform.SetOutputType(0, outputType, 0);
            outputType.Dispose();

            var inputType = MediaFactory.MFCreateMediaType();
            inputType.Set(MajorTypeKey, MediaTypeGuids.Video);
            inputType.Set(SubTypeKey, VideoFormatGuids.NV12);
            inputType.Set(FrameSizeKey, Pack(width, height));
            inputType.Set(FrameRateKey, Pack(_fps, 1));
            inputType.Set(InterlaceModeKey, 2u);
            inputType.Set(PixelAspectRatioKey, Pack(1, 1));
            inputType.Set(AllSamplesIndependentKey, 1u);
            _transform.SetInputType(0, inputType, 0);
            inputType.Dispose();

            _transform.ProcessMessage((TMessageType)MessageNotifyBeginStreaming, UIntPtr.Zero);
            _transform.ProcessMessage((TMessageType)MessageNotifyStartOfStream, UIntPtr.Zero);
            _started = true;
        }
        catch
        {
            MediaFoundationLifetime.Release();
            throw;
        }
    }

    public int Width => _width;

    public int Height => _height;

    /// <summary>
    /// 编码一帧 NV12。返回 Annex B 码流；编码器暂时没有输出时返回 null。
    /// </summary>
    public byte[]? Encode(byte[] nv12)
    {
        if (_disposed || nv12.Length < _frameBytes)
        {
            return null;
        }

        using var buffer = MediaFactory.MFCreateMemoryBuffer(_frameBytes);
        buffer.Lock(out var pointer, out _, out _);
        Marshal.Copy(nv12, 0, pointer, _frameBytes);
        buffer.Unlock();
        buffer.CurrentLength = _frameBytes;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = _frameIndex * 10_000_000L / _fps;
        sample.SampleDuration = 10_000_000L / _fps;
        _transform.ProcessInput(0, sample, 0);
        _frameIndex++;

        byte[]? result = null;
        var retries = 0;
        while (true)
        {
            using var outputBuffer = MediaFactory.MFCreateMemoryBuffer(_outputBufferSize);
            using var outputSample = MediaFactory.MFCreateSample();
            outputSample.AddBuffer(outputBuffer);
            var data = new OutputDataBuffer { StreamID = 0, Sample = outputSample };
            var status = _transform.ProcessOutput(ProcessOutputFlags.None, 1, ref data, out _);
            if (status.Code == MfETransformStreamChange)
            {
                // 编码器要求重新协商输出类型，沿用新的可用类型继续。
                var negotiated = _transform.GetOutputAvailableType(0, 0);
                if (negotiated is not null)
                {
                    _transform.SetOutputType(0, negotiated, 0);
                    negotiated.Dispose();
                }

                continue;
            }

            if (status.Code == MfEBufferTooLarge && retries < 3)
            {
                // 关键帧体积超过预估缓冲，扩容后重新取同一帧输出。
                _outputBufferSize *= 2;
                retries++;
                continue;
            }

            if (status.Failure)
            {
                break;
            }

            var produced = data.Sample;
            if (produced is null)
            {
                break;
            }

            var contiguous = produced.ConvertToContiguousBuffer();
            if (contiguous is null)
            {
                break;
            }

            using (contiguous)
            {
                contiguous.Lock(out var outputPointer, out _, out var length);
                try
                {
                    if (length > 0)
                    {
                        var payload = new byte[length];
                        Marshal.Copy(outputPointer, payload, 0, length);
                        if (result is null)
                        {
                            result = payload;
                        }
                        else
                        {
                            var merged = new byte[result.Length + payload.Length];
                            result.CopyTo(merged, 0);
                            payload.CopyTo(merged, result.Length);
                            result = merged;
                        }
                    }
                }
                finally
                {
                    contiguous.Unlock();
                }
            }
        }

        return result;
    }

    /// <summary>请求编码器丢弃已缓冲的输入，用于断流后恢复。</summary>
    public void Flush()
    {
        if (_disposed || !_started)
        {
            return;
        }

        try
        {
            _transform.ProcessMessage((TMessageType)MessageCommandFlush, UIntPtr.Zero);
        }
        catch (Exception)
        {
            // 编码器已不可用时忽略。
        }
    }

    private static IMFTransform ActivateEncoder()
    {
        var candidates = MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, 0, null, null);
        IMFTransform? encoder = null;
        var fallback = (IMFActivate?)null;
        foreach (var activate in candidates)
        {
            var name = activate.GetString(new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3")) ?? string.Empty;
            if (name.Contains("H264", StringComparison.OrdinalIgnoreCase))
            {
                encoder = activate.ActivateObject<IMFTransform>();
                break;
            }

            fallback ??= activate;
        }

        if (encoder is null && fallback is not null)
        {
            encoder = fallback.ActivateObject<IMFTransform>();
        }

        return encoder ?? throw new InvalidOperationException("系统未提供可用的 H.264 硬件编码器。");
    }

    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_started)
        {
            try
            {
                _transform.ProcessMessage((TMessageType)MessageNotifyEndOfStream, UIntPtr.Zero);
                _transform.ProcessMessage((TMessageType)MessageNotifyEndStreaming, UIntPtr.Zero);
            }
            catch (Exception)
            {
                // 已停止。
            }

            _started = false;
        }

        _transform.Dispose();
        MediaFoundationLifetime.Release();
    }
}

/// <summary>
/// Media Foundation 需要成对调用 MFStartup / MFShutdown，按引用计数保证多个编码器实例安全。
/// </summary>
internal static class MediaFoundationLifetime
{
    private static readonly object Gate = new();
    private static int _count;

    public static void Acquire()
    {
        lock (Gate)
        {
            if (_count == 0)
            {
                var result = MediaFactory.MFStartup(false);
                if (result.Failure)
                {
                    throw new InvalidOperationException($"Media Foundation 初始化失败：0x{result.Code:X8}");
                }
            }

            _count++;
        }
    }

    public static void Release()
    {
        lock (Gate)
        {
            if (_count == 0)
            {
                return;
            }

            _count--;
            if (_count == 0)
            {
                MediaFactory.MFShutdown();
            }
        }
    }
}
