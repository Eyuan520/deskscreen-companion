using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace PcCompanion.Core.Vdd;

/// <summary>
/// 安装与检测内置的 Virtual Display Driver（MIT，SignPath 签名）。
/// 安装需要管理员权限，由桌面控制台通过 UAC 启动当前程序的 <c>--vdd-install</c> 模式完成。
/// </summary>
public static class VddDriverInstaller
{
    public const string InstallDirectory = @"C:\VirtualDisplayDriver";
    public const string HardwareId = @"Root\MttVDD";

    private const string InfFileName = "MttVDD.inf";
    private const string DriverFilesResourcePrefix = "PcCompanion.Vdd.";
    private const string DriverVersion = "26.12.3";

    private static readonly string[] DriverFiles = { "MttVDD.cat", "MttVDD.dll", "MttVDD.inf", "vdd_settings.xml" };

    private static readonly Guid DisplayClassGuid = new("4d36e968-e325-11ce-bfc1-08002be10318");

    public static string DriverSourceNote =>
        $"Virtual Display Driver {DriverVersion}（MIT，SignPath 签名）";

    /// <summary>非提权进程即可调用的状态检测。</summary>
    public static VddStatus Detect()
    {
        try
        {
            var registered = IsDriverRegistered();
            var present = IsDevicePresent();
            var active = VirtualDisplayController.TryGetVirtualDisplay(out var display);

            if (active)
            {
                return new VddStatus(
                    VddDriverState.Installed,
                    $"驱动已安装 · {display.Width}×{display.Height} @ {display.RefreshRate}Hz",
                    true,
                    display.Width,
                    display.Height,
                    display.RefreshRate);
            }

            if (present || registered)
            {
                return new VddStatus(
                    VddDriverState.MissingDisplay,
                    registered && !present
                        ? "驱动已安装，虚拟显示器设备未启动"
                        : "驱动已安装，虚拟显示器未出现在桌面上",
                    false,
                    0,
                    0,
                    0);
            }

            return VddStatus.NotInstalled();
        }
        catch (Exception ex)
        {
            return new VddStatus(VddDriverState.Error, $"检测扩展屏驱动失败：{ex.Message}", false, 0, 0, 0);
        }
    }

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>在管理员进程中执行安装。写入驱动文件、配置并创建根枚举设备。</summary>
    public static VddInstallResult Install()
    {
        if (!IsElevated())
        {
            return new VddInstallResult(false, "安装扩展屏驱动需要管理员权限。");
        }

        try
        {
            var directory = EnsureDriverDirectory();
            var infPath = Path.Combine(directory, InfFileName);
            var settingsChanged = WriteSettings(directory);
            var devicePresent = IsDevicePresent();
            var rebootRequired = false;

            if (!devicePresent)
            {
                if (!CreateRootDevice(infPath, out var createError))
                {
                    return new VddInstallResult(false, createError);
                }
            }

            if (!TryUpdateDriver(infPath, out rebootRequired))
            {
                // 设备已存在时驱动更新失败不一定是错误，继续检查显示器是否已经可用。
                if (!devicePresent || !VirtualDisplayController.IsDisplayActive())
                {
                    return new VddInstallResult(
                        false,
                        $"驱动安装失败：{new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                }
            }

            if (settingsChanged && devicePresent)
            {
                RestartDevice();
            }

            var active = WaitForDisplay(TimeSpan.FromSeconds(12));
            var status = Detect();
            var message = active
                ? $"扩展屏驱动已安装并启用（{status.Width}×{status.Height}）。"
                : "驱动已安装，虚拟显示器尚未出现；如仍不可用请重启电脑。";
            return new VddInstallResult(true, message, rebootRequired || (!active && !status.Installed));
        }
        catch (UnauthorizedAccessException ex)
        {
            return new VddInstallResult(false, $"没有写入系统目录的权限：{ex.Message}");
        }
        catch (IOException ex)
        {
            return new VddInstallResult(false, $"写入驱动文件失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            return new VddInstallResult(false, $"安装扩展屏驱动失败：{ex.Message}");
        }
    }

    /// <summary>在管理员进程中删除驱动：移除虚拟显示器设备、清理驱动包与安装目录。</summary>
    public static VddInstallResult Uninstall()
    {
        if (!IsElevated())
        {
            return new VddInstallResult(false, "删除扩展屏驱动需要管理员权限。");
        }

        try
        {
            // 先读取驱动包名，设备移除后注册表项可能已经消失。
            var infPath = FindDriverInfPath();
            var removed = RemoveDevices();
            var packageDeleted = infPath is not null && TryDeleteDriverPackage(infPath);
            var filesDeleted = TryDeleteInstallDirectory();
            var status = Detect();

            if (status.Installed)
            {
                return new VddInstallResult(
                    false,
                    "扩展屏驱动未能完全删除，请在 Windows 设备管理器中卸载“Virtual Display Driver”后重试。",
                    RebootRequired: true);
            }

            var message = removed > 0 || packageDeleted
                ? "扩展屏驱动已删除。"
                : "未检测到已安装的扩展屏驱动，已清理残留文件。";
            if (!filesDeleted)
            {
                message += $"驱动目录 {InstallDirectory} 仍被占用，可稍后手动删除。";
            }

            return new VddInstallResult(true, message);
        }
        catch (Exception ex)
        {
            return new VddInstallResult(false, $"删除扩展屏驱动失败：{ex.Message}");
        }
    }

    private static string EnsureDriverDirectory()
    {
        Directory.CreateDirectory(InstallDirectory);
        foreach (var fileName in DriverFiles)
        {
            var target = Path.Combine(InstallDirectory, fileName);
            var content = ReadResource(fileName);
            if (File.Exists(target))
            {
                var existing = File.ReadAllBytes(target);
                if (existing.AsSpan().SequenceEqual(content))
                {
                    continue;
                }
            }

            File.WriteAllBytes(target, content);
        }

        return InstallDirectory;
    }

    /// <summary>把默认分辨率合并进驱动配置，返回配置是否发生变化。</summary>
    private static bool WriteSettings(string directory)
    {
        var path = Path.Combine(directory, "vdd_settings.xml");
        var existing = File.Exists(path) ? File.ReadAllText(path) : null;
        string baseXml;
        if (!string.IsNullOrWhiteSpace(existing))
        {
            try
            {
                baseXml = VddSettingsDocument.Merge(existing, VddSettingsDocument.DefaultResolutions);
            }
            catch (Exception)
            {
                baseXml = VddSettingsDocument.Merge(
                    ReadResourceText("vdd_settings.xml"),
                    VddSettingsDocument.DefaultResolutions);
            }
        }
        else
        {
            baseXml = VddSettingsDocument.Merge(
                ReadResourceText("vdd_settings.xml"),
                VddSettingsDocument.DefaultResolutions);
        }

        if (existing is not null && string.Equals(existing, baseXml, StringComparison.Ordinal))
        {
            return false;
        }

        File.WriteAllText(path, baseXml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return true;
    }

    private static bool IsDriverRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ROOT\MttVDD");
            return key is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsDevicePresent()
    {
        var deviceInfoSet = IntPtr.Zero;
        try
        {
            var classGuid = DisplayClassGuid;
            deviceInfoSet = SetupDiGetClassDevsW(ref classGuid, null, IntPtr.Zero, DigcfPresent);
            if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
            {
                return false;
            }

            var buffer = new byte[2048];
            for (uint index = 0; ; index++)
            {
                var data = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(deviceInfoSet, index, ref data))
                {
                    break;
                }

                if (!SetupDiGetDeviceRegistryPropertyW(
                        deviceInfoSet,
                        ref data,
                        SpdrpHardwareId,
                        out _,
                        buffer,
                        (uint)buffer.Length,
                        out var requiredSize))
                {
                    continue;
                }

                var value = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(requiredSize, buffer.Length));
                foreach (var hardwareId in value.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (string.Equals(hardwareId, HardwareId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (deviceInfoSet != IntPtr.Zero && deviceInfoSet != new IntPtr(-1))
            {
                SetupDiDestroyDeviceInfoList(deviceInfoSet);
            }
        }
    }

    /// <summary>移除所有虚拟显示器设备节点，返回成功移除的数量。</summary>
    /// <summary>遍历显示类中硬件 ID 为 Root\MttVDD 的设备节点。</summary>
    private static void ForEachMatchingDevice(uint flags, Action<IntPtr, SpDevInfoData> handler)
    {
        var deviceInfoSet = IntPtr.Zero;
        try
        {
            var classGuid = DisplayClassGuid;
            deviceInfoSet = SetupDiGetClassDevsW(ref classGuid, null, IntPtr.Zero, flags);
            if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
            {
                return;
            }

            var buffer = new byte[2048];
            for (uint index = 0; ; index++)
            {
                var data = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(deviceInfoSet, index, ref data))
                {
                    break;
                }

                if (!SetupDiGetDeviceRegistryPropertyW(
                        deviceInfoSet,
                        ref data,
                        SpdrpHardwareId,
                        out _,
                        buffer,
                        (uint)buffer.Length,
                        out var requiredSize))
                {
                    continue;
                }

                var value = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(requiredSize, buffer.Length));
                if (!value.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                        .Any(id => string.Equals(id, HardwareId, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                handler(deviceInfoSet, data);
            }
        }
        catch (Exception)
        {
            // 枚举失败时按未找到设备处理。
        }
        finally
        {
            if (deviceInfoSet != IntPtr.Zero && deviceInfoSet != new IntPtr(-1))
            {
                SetupDiDestroyDeviceInfoList(deviceInfoSet);
            }
        }
    }

    private static string? ReadDeviceStringProperty(IntPtr deviceInfoSet, SpDevInfoData data, uint property)
    {
        var local = data;
        var buffer = new byte[1024];
        if (!SetupDiGetDeviceRegistryPropertyW(
                deviceInfoSet,
                ref local,
                property,
                out _,
                buffer,
                (uint)buffer.Length,
                out var requiredSize))
        {
            return null;
        }

        return Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(requiredSize, buffer.Length)).TrimEnd('\0');
    }

    /// <summary>移除所有虚拟显示器设备节点，返回成功移除的数量。</summary>
    private static int RemoveDevices()
    {
        var removed = 0;
        // 不带 DIGCF_PRESENT，已拔出但仍注册的残留设备节点同样需要清理。
        ForEachMatchingDevice(0, (deviceInfoSet, data) =>
        {
            var local = data;
            if (SetupDiCallClassInstaller(DifRemove, deviceInfoSet, ref local))
            {
                removed++;
            }
        });
        return removed;
    }

    /// <summary>读取驱动包名（如 oem254.inf），用于从驱动仓库中彻底删除。</summary>
    private static string? FindDriverInfPath()
    {
        string? driverKey = null;
        ForEachMatchingDevice(0, (deviceInfoSet, data) =>
            driverKey ??= ReadDeviceStringProperty(deviceInfoSet, data, SpdrpDriver));

        if (driverKey is not null && TryReadInfPath(driverKey, out var infPath))
        {
            return infPath;
        }

        // 设备节点已移除时，改为在显示类键中按硬件 ID 查找驱动包。
        try
        {
            using var classRoot = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Control\Class\{{{DisplayClassGuid}}}");
            if (classRoot is null)
            {
                return null;
            }

            foreach (var name in classRoot.GetSubKeyNames())
            {
                using var key = classRoot.OpenSubKey(name);
                if (key?.GetValue("MatchingDeviceId") is string matching &&
                    string.Equals(matching, HardwareId, StringComparison.OrdinalIgnoreCase) &&
                    key.GetValue("InfPath") is string inf &&
                    !string.IsNullOrWhiteSpace(inf))
                {
                    return inf;
                }
            }
        }
        catch (Exception)
        {
            // 注册表读取失败时退化为只移除设备节点。
        }

        return null;
    }

    /// <summary>驱动键形如 {class-guid}\0002，转换为类键后读取 InfPath。</summary>
    private static bool TryReadInfPath(string driverKey, out string infPath)
    {
        infPath = string.Empty;
        var separator = driverKey.LastIndexOf('\\');
        if (separator <= 0)
        {
            return false;
        }

        var classId = driverKey[..separator].Trim('{', '}');
        var subKey = driverKey[(separator + 1)..];
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Control\Class\{{{classId}}}\{subKey}");
            if (key?.GetValue("InfPath") is string value && !string.IsNullOrWhiteSpace(value))
            {
                infPath = value;
                return true;
            }
        }
        catch (Exception)
        {
        }

        return false;
    }

    private static bool TryDeleteDriverPackage(string infName)
    {
        foreach (var arguments in new[]
                 {
                     $"/delete-driver {infName} /uninstall /force",
                     $"/delete-driver {infName} /force",
                 })
        {
            try
            {
                var startInfo = new ProcessStartInfo("pnputil.exe", arguments)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(startInfo);
                if (process is null)
                {
                    continue;
                }

                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit(60_000);
                if (process.ExitCode == 0)
                {
                    return true;
                }
            }
            catch (Exception)
            {
                // 驱动仓库清理失败不影响设备节点已移除的结果。
            }
        }

        return false;
    }

    private static bool TryDeleteInstallDirectory()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!Directory.Exists(InstallDirectory))
                {
                    return true;
                }

                Directory.Delete(InstallDirectory, recursive: true);
                return true;
            }
            catch (Exception)
            {
                Thread.Sleep(500);
            }
        }

        return !Directory.Exists(InstallDirectory);
    }

    private static bool CreateRootDevice(string infPath, out string error)
    {
        error = string.Empty;
        var classBuffer = new StringBuilder(256);
        if (!SetupDiGetINFClassW(infPath, out var classGuid, classBuffer, (uint)classBuffer.Capacity, out _))
        {
            error = $"读取驱动 INF 失败：{new Win32Exception(Marshal.GetLastWin32Error()).Message}";
            return false;
        }

        var deviceInfoSet = SetupDiCreateDeviceInfoList(ref classGuid, IntPtr.Zero);
        if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
        {
            error = $"创建设备信息集失败：{new Win32Exception(Marshal.GetLastWin32Error()).Message}";
            return false;
        }

        try
        {
            var data = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
            if (!SetupDiCreateDeviceInfoW(
                    deviceInfoSet,
                    "Virtual Display Driver",
                    ref classGuid,
                    null,
                    IntPtr.Zero,
                    DicdGenerateId,
                    ref data))
            {
                error = $"创建虚拟显示器设备失败：{new Win32Exception(Marshal.GetLastWin32Error()).Message}";
                return false;
            }

            var hardwareIdBytes = Encoding.Unicode.GetBytes(HardwareId + "\0");
            if (!SetupDiSetDeviceRegistryPropertyW(
                    deviceInfoSet,
                    ref data,
                    SpdrpHardwareId,
                    hardwareIdBytes,
                    (uint)hardwareIdBytes.Length))
            {
                error = $"写入硬件 ID 失败：{new Win32Exception(Marshal.GetLastWin32Error()).Message}";
                return false;
            }

            if (!SetupDiCallClassInstaller(DifRegisterDevice, deviceInfoSet, ref data))
            {
                error = $"注册虚拟显示器设备失败：{new Win32Exception(Marshal.GetLastWin32Error()).Message}";
                return false;
            }

            return true;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }
    }

    /// <summary>注册根设备后系统枚举可能滞后，安装失败时短暂重试。</summary>
    private static bool TryUpdateDriver(string infPath, out bool rebootRequired)
    {
        rebootRequired = false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (UpdateDriverForPlugAndPlayDevicesW(
                    IntPtr.Zero,
                    HardwareId,
                    infPath,
                    InstallFlagForce,
                    out rebootRequired))
            {
                return true;
            }

            Thread.Sleep(300);
        }

        return false;
    }

    /// <summary>重新启动设备让驱动重新读取 vdd_settings.xml。</summary>
    private static void RestartDevice()
    {
        var deviceInfoSet = IntPtr.Zero;
        var paramsBuffer = IntPtr.Zero;
        try
        {
            var classGuid = DisplayClassGuid;
            deviceInfoSet = SetupDiGetClassDevsW(ref classGuid, null, IntPtr.Zero, DigcfPresent);
            if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
            {
                return;
            }

            var buffer = new byte[2048];
            for (uint index = 0; ; index++)
            {
                var data = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(deviceInfoSet, index, ref data))
                {
                    break;
                }

                if (!SetupDiGetDeviceRegistryPropertyW(
                        deviceInfoSet,
                        ref data,
                        SpdrpHardwareId,
                        out _,
                        buffer,
                        (uint)buffer.Length,
                        out var requiredSize))
                {
                    continue;
                }

                var value = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(requiredSize, buffer.Length));
                if (!value.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                        .Any(id => string.Equals(id, HardwareId, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var propChange = new SpPropChangeParams
                {
                    ClassInstallHeader = new SpClassInstallHeader
                    {
                        cbSize = Marshal.SizeOf<SpClassInstallHeader>(),
                        InstallFunction = DifPropertyChange,
                    },
                    StateChange = DicsPropChange,
                    Scope = DicsFlagGlobal,
                    HwProfile = 0,
                };

                var size = Marshal.SizeOf<SpPropChangeParams>();
                paramsBuffer = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(propChange, paramsBuffer, false);
                if (SetupDiSetClassInstallParamsW(deviceInfoSet, ref data, paramsBuffer, (uint)size))
                {
                    SetupDiCallClassInstaller(DifPropertyChange, deviceInfoSet, ref data);
                }

                return;
            }
        }
        catch (Exception)
        {
            // 重启设备失败不影响安装结果，显示器会在下次启动时读取新配置。
        }
        finally
        {
            if (paramsBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(paramsBuffer);
            }

            if (deviceInfoSet != IntPtr.Zero && deviceInfoSet != new IntPtr(-1))
            {
                SetupDiDestroyDeviceInfoList(deviceInfoSet);
            }
        }
    }

    private static bool WaitForDisplay(TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (VirtualDisplayController.IsDisplayActive())
            {
                return true;
            }

            Thread.Sleep(300);
        }

        return VirtualDisplayController.IsDisplayActive();
    }

    private static byte[] ReadResource(string fileName) =>
        ReadResourceBytes(fileName);

    private static string ReadResourceText(string fileName) =>
        Encoding.UTF8.GetString(ReadResourceBytes(fileName));

    private static byte[] ReadResourceBytes(string fileName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(DriverFilesResourcePrefix + fileName)
                           ?? throw new InvalidOperationException($"内置驱动资源缺失：{fileName}");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private const uint DigcfPresent = 0x00000002;
    private const uint SpdrpHardwareId = 0x00000001;
    private const uint SpdrpDriver = 0x00000009;
    private const uint DicdGenerateId = 0x00000001;
    private const uint DifRegisterDevice = 0x00000019;
    private const uint DifRemove = 0x00000005;
    private const uint DifPropertyChange = 0x00000012;
    private const uint DicsPropChange = 0x00000002;
    private const uint DicsFlagGlobal = 0x00000001;
    private const uint InstallFlagForce = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpClassInstallHeader
    {
        public int cbSize;
        public uint InstallFunction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpPropChangeParams
    {
        public SpClassInstallHeader ClassInstallHeader;
        public uint StateChange;
        public uint Scope;
        public uint HwProfile;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetINFClassW(
        string infName,
        out Guid classGuid,
        StringBuilder className,
        uint classNameSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiCreateDeviceInfoW(
        IntPtr deviceInfoSet,
        string deviceName,
        ref Guid classGuid,
        string? deviceDescription,
        IntPtr hwndParent,
        uint creationFlags,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiSetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        uint property,
        byte[] propertyBuffer,
        uint propertyBufferSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[] propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(
        uint installFunction,
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiSetClassInstallParamsW(
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        IntPtr classInstallParams,
        uint classInstallParamsSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr deviceInfoSet,
        uint memberIndex,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevicesW(
        IntPtr hwndParent,
        string hardwareId,
        string fullInfPath,
        uint installFlags,
        [MarshalAs(UnmanagedType.Bool)] out bool rebootRequired);
}
