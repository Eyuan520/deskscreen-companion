using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcCompanion.Core.Vdd;

/// <summary>
/// 查找并摆放 Virtual Display Driver 创建的虚拟显示器。
/// 通过 EnumDisplayDevices / EnumDisplaySettings / ChangeDisplaySettingsEx 操作，
/// 不需要每次连接都提权：分辨率与位置调整属于用户会话内的显示设置。
/// </summary>
public static class VirtualDisplayController
{
    private const int EnumCurrentSettings = -1;
    private const uint EddGetDeviceInterfaceName = 0x00000001;
    private const int DisplayDeviceAttachedToDesktop = 0x00000001;
    private const int DisplayDevicePrimaryDevice = 0x00000004;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const uint SdcTopologyExtend = 0x00000010;
    private const uint SdcApply = 0x00000080;
    private const uint SdcAllowChanges = 0x00000400;
    private const int DispChangeSuccessful = 0;
    private const int DmPosition = 0x00000020;
    private const int DmPelsWidth = 0x00080000;
    private const int DmPelsHeight = 0x00100000;
    private const int DmDisplayFrequency = 0x00400000;

    /// <summary>返回当前已附着到桌面的虚拟显示器。</summary>
    public static bool TryGetVirtualDisplay(out VddDisplayInfo info)
    {
        info = null!;
        var adapter = FindAdapter(requireAttached: true);
        if (adapter is null || !TryGetCurrentMode(adapter.Value.DeviceName, out var current))
        {
            return false;
        }

        info = new VddDisplayInfo(
            adapter.Value.DeviceName,
            current.Left,
            current.Top,
            current.Width,
            current.Height,
            current.RefreshRate);
        return true;
    }

    public static bool IsDisplayActive() => TryGetVirtualDisplay(out _);

    /// <summary>
    /// 把虚拟显示器调整到平板请求的分辨率，并摆放在主屏右侧。
    /// 返回调整后的显示器信息；驱动未安装或显示器不可用时返回 null。
    /// </summary>
    public static VddDisplayInfo? Apply(int requestedWidth, int requestedHeight, int maxWidth)
    {
        var adapter = FindAdapter(requireAttached: false);
        if (adapter is null)
        {
            return null;
        }

        if (!TryGetCurrentMode(adapter.Value.DeviceName, out var current))
        {
            return null;
        }

        var modes = EnumerateModes(adapter.Value.DeviceName);
        var selected = VirtualDisplayModes.Select(modes, requestedWidth, requestedHeight, maxWidth);
        if (selected is null)
        {
            return null;
        }

        var primary = GetPrimaryRect();
        var left = primary.Right;
        var top = primary.Top;

        if (current.Width == selected.Width &&
            current.Height == selected.Height &&
            current.RefreshRate == selected.RefreshRate &&
            current.Left == left &&
            current.Top == top)
        {
            return new VddDisplayInfo(
                adapter.Value.DeviceName,
                left,
                top,
                selected.Width,
                selected.Height,
                selected.RefreshRate);
        }

        var devMode = current.DevMode;
        devMode.dmFields = DmPosition | DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
        devMode.dmPositionX = left;
        devMode.dmPositionY = top;
        devMode.dmPelsWidth = selected.Width;
        devMode.dmPelsHeight = selected.Height;
        devMode.dmDisplayFrequency = selected.RefreshRate;

        var result = ChangeDisplaySettingsExW(
            adapter.Value.DeviceName,
            ref devMode,
            IntPtr.Zero,
            CdsUpdateRegistry,
            IntPtr.Zero);
        if (result != DispChangeSuccessful)
        {
            return null;
        }

        // 对单个显示器设置完成后通知系统应用整个拓扑。
        ChangeDisplaySettingsExApply(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        Thread.Sleep(200);

        if (!TryGetCurrentMode(adapter.Value.DeviceName, out var applied))
        {
            return null;
        }

        return new VddDisplayInfo(
            adapter.Value.DeviceName,
            applied.Left,
            applied.Top,
            applied.Width,
            applied.Height,
            applied.RefreshRate);
    }

    private static (string DeviceName, bool Attached)? FindAdapter(bool requireAttached)
    {
        for (uint index = 0; ; index++)
        {
            var device = CreateDisplayDevice();
            if (!EnumDisplayDevicesW(null, index, ref device, EddGetDeviceInterfaceName))
            {
                return null;
            }

            if (!IsNamedVirtualAdapter(ref device))
            {
                continue;
            }

            var attached = (device.StateFlags & DisplayDeviceAttachedToDesktop) != 0;
            if (requireAttached && !attached)
            {
                continue;
            }

            return (device.DeviceName, attached);
        }
    }

    /// <summary>
    /// 首次安装后 Windows 可能把虚拟显示器设为复制模式，此时它不会作为独立输出出现。
    /// 使用 CCD 的“扩展”拓扑让所有已连接显示器成为独立桌面；失败时回退到系统自带的
    /// DisplaySwitch，保证首次安装后无需用户手动切换显示模式。
    /// </summary>
    public static bool EnsureExtendedTopology(Action<string>? log = null)
    {
        var ccdResult = -1;
        try
        {
            ccdResult = SetDisplayConfig(
                0,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                SdcTopologyExtend | SdcApply | SdcAllowChanges);
            if (ccdResult == 0)
            {
                log?.Invoke("已通过 SetDisplayConfig 切换为扩展显示。");
                return true;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"SetDisplayConfig 扩展失败：{ex.Message}");
        }

        var switchOk = false;
        try
        {
            var startInfo = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "DisplaySwitch.exe"),
                "/extend")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(startInfo);
            if (process is not null)
            {
                process.WaitForExit(5_000);
                switchOk = process.HasExited && process.ExitCode == 0;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"DisplaySwitch 扩展失败：{ex.Message}");
        }

        log?.Invoke($"切换扩展显示：SetDisplayConfig={ccdResult} DisplaySwitch={switchOk}");
        return ccdResult == 0 || switchOk;
    }

    /// <summary>
    /// 只把适配器自身的标题/ID 作为虚拟显示器判定依据。
    /// 复制模式下虚拟显示器的 EDID 会出现在主显卡的监视器列表中，不能据此认定已激活。
    /// </summary>
    private static bool IsNamedVirtualAdapter(ref DisplayDevice device) =>
        MatchesVirtualDisplay(device.DeviceString) ||
        MatchesVirtualDisplay(device.DeviceID) ||
        MatchesVirtualDisplay(device.DeviceKey);

    private static bool MatchesVirtualDisplay(string? value) =>
        !string.IsNullOrEmpty(value) &&
        (value.Contains("Virtual Display Driver", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("VDD by MTT", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("MTT1337", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("MttVDD", StringComparison.OrdinalIgnoreCase));

    private static bool TryGetCurrentMode(string deviceName, out CurrentMode mode)
    {
        var devMode = CreateDevMode();
        if (!EnumDisplaySettingsW(deviceName, EnumCurrentSettings, ref devMode))
        {
            mode = default;
            return false;
        }

        mode = new CurrentMode(
            devMode.dmPositionX,
            devMode.dmPositionY,
            devMode.dmPelsWidth,
            devMode.dmPelsHeight,
            devMode.dmDisplayFrequency,
            devMode);
        return true;
    }

    private static IReadOnlyList<DisplayModeOption> EnumerateModes(string deviceName)
    {
        var modes = new List<DisplayModeOption>();
        for (var index = 0; index < 512; index++)
        {
            var devMode = CreateDevMode();
            if (!EnumDisplaySettingsW(deviceName, index, ref devMode))
            {
                break;
            }

            modes.Add(new DisplayModeOption(
                devMode.dmPelsWidth,
                devMode.dmPelsHeight,
                devMode.dmDisplayFrequency));
        }

        return VirtualDisplayModes.Normalize(modes);
    }

    private static (int Left, int Top, int Right, int Bottom) GetPrimaryRect()
    {
        for (uint index = 0; ; index++)
        {
            var device = CreateDisplayDevice();
            if (!EnumDisplayDevicesW(null, index, ref device, 0))
            {
                break;
            }

            if ((device.StateFlags & DisplayDevicePrimaryDevice) == 0)
            {
                continue;
            }

            if (TryGetCurrentMode(device.DeviceName, out var current))
            {
                return (
                    current.Left,
                    current.Top,
                    current.Left + current.Width,
                    current.Top + current.Height);
            }
        }

        return (0, 0, 1920, 1080);
    }

    private static DisplayDevice CreateDisplayDevice() =>
        new() { cb = Marshal.SizeOf<DisplayDevice>() };

    private static DevMode CreateDevMode() =>
        new() { dmSize = (short)Marshal.SizeOf<DevMode>() };

    private readonly record struct CurrentMode(
        int Left,
        int Top,
        int Width,
        int Height,
        int RefreshRate,
        DevMode DevMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public int StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;

        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;

        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDisplayDevicesW(
        string? device,
        uint devNumber,
        ref DisplayDevice displayDevice,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDisplaySettingsW(
        string deviceName,
        int modeNumber,
        ref DevMode devMode);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int ChangeDisplaySettingsExW(
        string? deviceName,
        ref DevMode devMode,
        IntPtr hwnd,
        uint flags,
        IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int ChangeDisplaySettingsExApply(
        string? deviceName,
        IntPtr devMode,
        IntPtr hwnd,
        uint flags,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        IntPtr pathArray,
        uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        uint flags);
}
