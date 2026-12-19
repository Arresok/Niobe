using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Niobe.Services
{
    public sealed record DisplayBrightnessItem(
        int Index,
        string Name,
        int Percent,
        bool IsSupported,
        bool IsPrimary);

    public sealed class DisplayBrightnessService
    {
        private const uint MONITORINFOF_PRIMARY = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        public Task<List<DisplayBrightnessItem>> GetMonitorsAsync()
        {
            return Task.Run(() =>
            {
                var result = new List<DisplayBrightnessItem>();
                int idx = 0;

                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT rc, IntPtr data) =>
                {
                    bool isPrimary = false;
                    try
                    {
                        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                        if (GetMonitorInfo(hMon, ref mi))
                        {
                            isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                        }
                    }
                    catch { }

                    if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) && count > 0)
                    {
                        var arr = new PHYSICAL_MONITOR[count];
                        if (GetPhysicalMonitorsFromHMONITOR(hMon, count, arr))
                        {
                            try
                            {
                                for (int i = 0; i < arr.Length; i++)
                                {
                                    int currentIdx = idx++;
                                    string desc = (arr[i].szPhysicalMonitorDescription ?? "").Trim();
                                    string label = string.IsNullOrEmpty(desc) || desc.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase)
                                        ? (isPrimary ? $"Монитор {currentIdx + 1} (Основной)" : $"Монитор {currentIdx + 1}")
                                        : $"Монитор {currentIdx + 1} · {desc}";

                                    if (GetMonitorBrightness(arr[i].hPhysicalMonitor, out uint minB, out uint curB, out uint maxB) && maxB > minB)
                                    {
                                        int pct = (int)Math.Clamp(Math.Round((curB - minB) * 100.0 / (maxB - minB)), 0, 100);
                                        result.Add(new DisplayBrightnessItem(currentIdx, label, pct, true, isPrimary));
                                    }
                                    else
                                    {
                                        result.Add(new DisplayBrightnessItem(currentIdx, label, 0, false, isPrimary));
                                    }
                                }
                            }
                            finally
                            {
                                DestroyPhysicalMonitors(count, arr);
                            }
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                return result;
            });
        }

        public Task<bool> SetBrightnessAsync(int monitorIndex, int percent)
        {
            percent = Math.Clamp(percent, 0, 100);
            return Task.Run(() =>
            {
                int idx = 0;
                bool success = false;

                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT rc, IntPtr data) =>
                {
                    if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) && count > 0)
                    {
                        var arr = new PHYSICAL_MONITOR[count];
                        if (GetPhysicalMonitorsFromHMONITOR(hMon, count, arr))
                        {
                            try
                            {
                                for (int i = 0; i < arr.Length; i++)
                                {
                                    int currentIdx = idx++;
                                    if (currentIdx == monitorIndex)
                                    {
                                        if (GetMonitorBrightness(arr[i].hPhysicalMonitor, out uint minB, out _, out uint maxB) && maxB > minB)
                                        {
                                            uint target = minB + (uint)Math.Round((maxB - minB) * (percent / 100.0));
                                            success = SetMonitorBrightness(arr[i].hPhysicalMonitor, target);
                                        }
                                        return false;
                                    }
                                }
                            }
                            finally
                            {
                                DestroyPhysicalMonitors(count, arr);
                            }
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                return success;
            });
        }
    }
}
