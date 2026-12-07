namespace PcCompanion.Core.Vdd;

/// <summary>
/// 为扩展屏视频会话准备虚拟显示器：检查驱动、切换分辨率并摆放到主屏右侧。
/// 多个连接共用一个虚拟显示器，因此准备过程串行执行。
/// </summary>
public sealed class VddExtensionService
{
    private readonly object _gate = new();
    private readonly Action<string>? _log;
    private VddDisplayInfo? _current;

    public VddExtensionService(Action<string>? log = null)
    {
        _log = log;
    }

    public VddDisplayInfo? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public VddPrepareResult Prepare(int requestedWidth, int requestedHeight, int maxWidth)
    {
        lock (_gate)
        {
            var status = VddDriverInstaller.Detect();
            if (!status.Installed)
            {
                return VddPrepareResult.Failure(
                    VddErrorCodes.NotInstalled,
                    status.State == VddDriverState.MissingDisplay
                        ? "电脑上的扩展屏驱动尚未就绪，请重启电脑后重试。"
                        : "电脑尚未安装扩展屏驱动，请在电脑的「桌面伴侣」窗口点击「安装扩展屏驱动」。");
            }

            var display = VirtualDisplayController.Apply(requestedWidth, requestedHeight, maxWidth);
            if (display is null)
            {
                // 首次安装或用户切换过显示模式时，虚拟显示器可能处于复制模式，先切换为扩展。
                // 系统应用新拓扑是异步的，需要持续轮询等待虚拟显示器出现。
                _log?.Invoke("虚拟显示器未激活，正在切换为扩展显示…");
                VirtualDisplayController.EnsureExtendedTopology(_log);
                for (var attempt = 0; attempt < 12 && display is null; attempt++)
                {
                    Thread.Sleep(400);
                    display = VirtualDisplayController.Apply(requestedWidth, requestedHeight, maxWidth);
                }
            }

            if (display is null)
            {
                return VddPrepareResult.Failure(
                    VddErrorCodes.VirtualDisplayUnavailable,
                    "虚拟显示器未就绪，请确认扩展屏驱动正常后重试。");
            }

            _current = display;
            return VddPrepareResult.Success(display);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _current = null;
        }
    }
}
