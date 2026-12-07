using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PcCompanion.Core.Agents;

/// <summary>
/// Enumerates visible top-level windows and resolves their owning process.
/// Only process names and window titles are read; screen content is never captured.
/// </summary>
public sealed class WindowsAgentWindowSource : IAgentWindowSource
{
    public IReadOnlyList<AgentWindowObservation> Observe()
    {
        var observations = new List<AgentWindowObservation>();
        var processNames = new Dictionary<int, string?>();

        NativeMethods.EnumWindows((handle, _) =>
        {
            try
            {
                if (!NativeMethods.IsWindowVisible(handle))
                {
                    return true;
                }

                var titleLength = NativeMethods.GetWindowTextLength(handle);
                if (titleLength <= 0)
                {
                    return true;
                }

                var title = new StringBuilder(titleLength + 1);
                if (NativeMethods.GetWindowText(handle, title, title.Capacity) <= 0)
                {
                    return true;
                }

                NativeMethods.GetWindowThreadProcessId(handle, out var processId);
                if (processId == 0)
                {
                    return true;
                }

                var key = (int)processId;
                if (!processNames.TryGetValue(key, out var processName))
                {
                    processName = ResolveProcessName(key);
                    processNames[key] = processName;
                }

                if (processName is not null)
                {
                    observations.Add(new AgentWindowObservation(
                        processName,
                        key,
                        handle.ToInt64(),
                        title.ToString()));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A window can disappear while it is being inspected; skip it.
            }

            return true;
        }, IntPtr.Zero);

        return observations;
    }

    private static string? ResolveProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static class NativeMethods
    {
        internal delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetWindowTextLength(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    }
}
