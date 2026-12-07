using System.Runtime.InteropServices;

namespace PcCompanion.Core.Mirror;

/// <summary>
/// 把平板的归一化触控坐标注入为 Windows 鼠标操作。
/// 依赖进程的 Per-Monitor V2 DPI 感知（见 Desktop 的 app.manifest），
/// 此时 DXGI 尺寸与 SetCursorPos 都使用物理像素，触控落点与镜像画面一一对应。
/// </summary>
public sealed class WindowsInputInjector
{
    private const uint InputMouse = 0;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventWheel = 0x0800;
    private const int WheelDelta = 120;

    private readonly int _left;
    private readonly int _top;
    private readonly int _width;
    private readonly int _height;
    private readonly object _gate = new();
    private bool _pressed;

    public WindowsInputInjector(int left, int top, int width, int height)
    {
        _left = left;
        _top = top;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
    }

    /// <summary>
    /// 兜底声明 Per-Monitor DPI 感知。应用清单已声明时该调用失败但无副作用。
    /// </summary>
    public static void EnsureDpiAwareness()
    {
        try
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
            SetProcessDpiAwarenessContext(new IntPtr(-4));
        }
        catch (Exception)
        {
            // 已设置过或系统不支持时保持现状。
        }
    }

    public void Apply(MirrorTouchEvent touch)
    {
        lock (_gate)
        {
            var x = _left + (int)Math.Round(touch.X * (_width - 1));
            var y = _top + (int)Math.Round(touch.Y * (_height - 1));
            SetCursorPos(x, y);

            if (touch.Pressed && !_pressed)
            {
                SendMouse(MouseEventLeftDown, 0);
                _pressed = true;
            }
            else if (!touch.Pressed && _pressed)
            {
                SendMouse(MouseEventLeftUp, 0);
                _pressed = false;
            }
        }
    }

    public void Scroll(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        lock (_gate)
        {
            SendMouse(MouseEventWheel, delta * WheelDelta);
        }
    }

    /// <summary>客户端断开时确保鼠标不会停留在按下状态。</summary>
    public void Release()
    {
        lock (_gate)
        {
            if (_pressed)
            {
                SendMouse(MouseEventLeftUp, 0);
                _pressed = false;
            }
        }
    }

    /// <summary>读取当前光标物理坐标，用于诊断触控映射精度。</summary>
    public static (int X, int Y)? GetCursorPosition()
    {
        return GetCursorPos(out var point) ? (point.X, point.Y) : null;
    }

    private static void SendMouse(uint flags, int data)
    {
        var input = new Input
        {
            Type = InputMouse,
            Mouse = new MouseInput
            {
                Flags = flags,
                MouseData = (uint)data,
            },
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<Input>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
