using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

using WinFormsScreen = System.Windows.Forms.Screen;
using DrawingRectangle = System.Drawing.Rectangle;
using WinFormsControl = System.Windows.Forms.Control;
using DrawingPoint = System.Drawing.Point;

namespace FuncOverlay.Core
{
    public sealed class MonitorDescriptor
    {
        public string Id { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public DrawingRectangle Bounds { get; set; }
        public bool IsPrimary { get; set; }
        public int Index { get; set; }

        public string DisplayLabel => IsPrimary
            ? $"{FriendlyName} ({Bounds.Width}×{Bounds.Height}) [Primary]"
            : $"{FriendlyName} ({Bounds.Width}×{Bounds.Height})";
    }

    public static class MonitorManager
    {
        private const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;
        private const int DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x00000001;
        private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_NOZORDER = 0x0004;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(
            uint flags,
            ref uint numPathArrayElements,
            [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
            ref uint numModeInfoArrayElements,
            [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
            IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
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

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_RATIONAL
        {
            public uint Numerator;
            public uint Denominator;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_SOURCE_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_TARGET_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint outputTechnology;
            public uint rotation;
            public uint scaling;
            public DISPLAYCONFIG_RATIONAL refreshRate;
            public uint scanLineOrdering;
            public bool targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_INFO
        {
            public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
            public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_MODE_INFO
        {
            public uint infoType;
            public uint id;
            public LUID adapterId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)]
            public byte[] data;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
        {
            public int type;
            public int size;
            public LUID adapterId;
            public uint id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            public uint flags;
            public uint outputTechnology;
            public ushort edidManufactureId;
            public ushort edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string monitorDevicePath;
        }

        public static List<MonitorDescriptor> GetConnectedMonitors()
        {
            var result = new List<MonitorDescriptor>();
            var displayConfigInfo = TryQueryDisplayConfigNames();

            WinFormsScreen[] screens = WinFormsScreen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                WinFormsScreen screen = screens[i];
                string devName = screen.DeviceName ?? $"\\\\.\\DISPLAY{i + 1}";
                string id = string.Empty;
                string friendly = string.Empty;

                if (displayConfigInfo.TryGetValue(devName, out var cfgInfo))
                {
                    if (!string.IsNullOrWhiteSpace(cfgInfo.MonitorDevicePath))
                    {
                        id = cfgInfo.MonitorDevicePath.Trim();
                    }
                    if (!string.IsNullOrWhiteSpace(cfgInfo.FriendlyName))
                    {
                        friendly = cfgInfo.FriendlyName.Trim();
                    }
                }

                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(friendly))
                {
                    var (edidId, edidString) = TryEnumDisplayMonitorInfo(devName);
                    if (string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(edidId))
                    {
                        id = edidId;
                    }
                    if (string.IsNullOrEmpty(friendly) && !string.IsNullOrEmpty(edidString) &&
                        !string.Equals(edidString, "Generic PnP Monitor", StringComparison.OrdinalIgnoreCase))
                    {
                        friendly = edidString;
                    }
                }

                if (string.IsNullOrEmpty(id))
                {
                    id = devName;
                }

                string shortDisplayNum = ExtractDisplayNumberLabel(devName, i + 1);
                string finalFriendly = string.IsNullOrEmpty(friendly)
                    ? shortDisplayNum
                    : $"{shortDisplayNum}: {friendly}";

                result.Add(new MonitorDescriptor
                {
                    Id = id,
                    DeviceName = devName,
                    FriendlyName = finalFriendly,
                    Bounds = screen.Bounds,
                    IsPrimary = screen.Primary,
                    Index = i
                });
            }

            // Guarantee uniqueness if duplicate hardware IDs occur on cloned paths
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mon in result)
            {
                if (!seenIds.Add(mon.Id))
                {
                    mon.Id = $"{mon.Id}|{mon.DeviceName}";
                    seenIds.Add(mon.Id);
                }
            }

            return result;
        }

        private static string ExtractDisplayNumberLabel(string devName, int fallbackIndex)
        {
            int idx = devName.IndexOf("DISPLAY", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string suffix = devName.Substring(idx + 7).Trim();
                if (int.TryParse(suffix, out int n))
                {
                    return $"Display {n}";
                }
            }
            return $"Display {fallbackIndex}";
        }

        private static (string MonitorId, string MonitorString) TryEnumDisplayMonitorInfo(string adapterDeviceName)
        {
            try
            {
                DISPLAY_DEVICE monitorDev = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (EnumDisplayDevices(adapterDeviceName, 0, ref monitorDev, EDD_GET_DEVICE_INTERFACE_NAME) &&
                    !string.IsNullOrWhiteSpace(monitorDev.DeviceID))
                {
                    return (monitorDev.DeviceID.Trim(), monitorDev.DeviceString?.Trim() ?? string.Empty);
                }

                monitorDev = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (EnumDisplayDevices(adapterDeviceName, 0, ref monitorDev, 0))
                {
                    return (monitorDev.DeviceID?.Trim() ?? string.Empty, monitorDev.DeviceString?.Trim() ?? string.Empty);
                }
            }
            catch { }
            return (string.Empty, string.Empty);
        }

        private static Dictionary<string, (string MonitorDevicePath, string FriendlyName)> TryQueryDisplayConfigNames()
        {
            var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                int err = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
                if (err != 0 || pathCount == 0) return map;

                var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
                err = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                if (err != 0) return map;

                for (int i = 0; i < pathCount; i++)
                {
                    var srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                    {
                        header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            type = 1, // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
                            size = Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                            adapterId = paths[i].sourceInfo.adapterId,
                            id = paths[i].sourceInfo.id
                        }
                    };
                    if (DisplayConfigGetDeviceInfo(ref srcName) != 0 || string.IsNullOrWhiteSpace(srcName.viewGdiDeviceName))
                    {
                        continue;
                    }

                    var targetName = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                    {
                        header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            type = 2, // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
                            size = Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                            adapterId = paths[i].targetInfo.adapterId,
                            id = paths[i].targetInfo.id
                        }
                    };
                    if (DisplayConfigGetDeviceInfo(ref targetName) == 0)
                    {
                        string gdi = srcName.viewGdiDeviceName.Trim();
                        if (!map.ContainsKey(gdi))
                        {
                            map[gdi] = (
                                targetName.monitorDevicePath?.Trim() ?? string.Empty,
                                targetName.monitorFriendlyDeviceName?.Trim() ?? string.Empty
                            );
                        }
                    }
                }
            }
            catch { }
            return map;
        }

        /// <summary>
        /// Synchronizes a saved priority-ordered monitor ID list with currently connected monitors.
        /// Disconnected monitors remain in their exact saved positions so unplugging and replugging restores priority automatically.
        /// Newly detected monitors are appended in Primary-first order.
        /// </summary>
        public static List<string> SyncOrder(
            IEnumerable<string>? savedOrder,
            IReadOnlyList<MonitorDescriptor> connected,
            Dictionary<string, string>? knownNames = null)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (knownNames != null)
            {
                foreach (var m in connected)
                {
                    knownNames[m.Id] = m.DisplayLabel;
                }
            }

            if (savedOrder != null)
            {
                foreach (string raw in savedOrder)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string id = raw.Trim();
                    if (seen.Add(id))
                    {
                        result.Add(id);
                    }
                }
            }

            foreach (var m in connected.OrderByDescending(x => x.IsPrimary).ThenBy(x => x.Bounds.Left).ThenBy(x => x.Bounds.Top))
            {
                if (seen.Add(m.Id))
                {
                    result.Add(m.Id);
                }
            }

            return result;
        }

        public static MonitorDescriptor? ResolveTargetMonitor(
            IReadOnlyList<string>? preferredOrder,
            IReadOnlyList<MonitorDescriptor> connected,
            IReadOnlyList<string>? fallbackOrder = null)
        {
            if (connected.Count == 0) return null;

            if (preferredOrder != null)
            {
                foreach (string id in preferredOrder)
                {
                    var match = connected.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
            }

            if (fallbackOrder != null)
            {
                foreach (string id in fallbackOrder)
                {
                    var match = connected.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
            }

            return connected.FirstOrDefault(m => m.IsPrimary) ?? connected[0];
        }

        public static MonitorDescriptor? GetMonitorAtCursor(IReadOnlyList<MonitorDescriptor> connected)
        {
            if (connected.Count == 0) return null;
            try
            {
                DrawingPoint cursor = WinFormsControl.MousePosition;
                WinFormsScreen scr = WinFormsScreen.FromPoint(cursor);
                var match = connected.FirstOrDefault(m =>
                    string.Equals(m.DeviceName, scr.DeviceName, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            catch { }

            return connected.FirstOrDefault(m => m.IsPrimary) ?? connected[0];
        }

        public static void PositionWindowToMonitor(Window window, MonitorDescriptor monitor, bool setTopmost = true)
        {
            try
            {
                if (window.WindowState != WindowState.Normal)
                {
                    window.WindowState = WindowState.Normal;
                }

                var helper = new WindowInteropHelper(window);
                IntPtr hwnd = helper.EnsureHandle();
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr insertAfter = setTopmost ? HWND_TOPMOST : IntPtr.Zero;
                    uint flags = SWP_NOACTIVATE | (setTopmost ? 0u : SWP_NOZORDER);
                    SetWindowPos(
                        hwnd,
                        insertAfter,
                        monitor.Bounds.X,
                        monitor.Bounds.Y,
                        monitor.Bounds.Width,
                        monitor.Bounds.Height,
                        flags);
                }
            }
            catch { }
        }
    }
}
