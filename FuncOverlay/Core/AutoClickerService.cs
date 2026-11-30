using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace FuncOverlay.Core
{
    public enum AutoClickerCaptureTarget
    {
        None = 0,
        ActionKey = 1,
        Hotkey = 2
    }

    public sealed class AutoClickerStateSnapshot
    {
        public bool IsEnabled { get; set; } = true;
        public bool IsRunning { get; set; }
        public double TargetCps { get; set; } = 10.0;
        public string RawCpsText { get; set; } = "10";
        public double ActualCps { get; set; }
        public long ClickCount { get; set; }
        public string ActionType { get; set; } = "mouse"; // "mouse" | "keyboard"
        public string MouseButton { get; set; } = "left"; // "left" | "middle" | "right"
        public uint KeyboardVk { get; set; } = 32; // VK_SPACE
        public string KeyboardKeyName { get; set; } = "Space";
        public string TriggerMode { get; set; } = "toggle"; // "toggle" | "hold"
        public string HotkeyType { get; set; } = "keyboard"; // "keyboard" | "mouse" | "none"
        public uint HotkeyCode { get; set; } = 117; // VK_F6
        public string HotkeyName { get; set; } = "F6";
        public AutoClickerCaptureTarget CaptureTarget { get; set; } = AutoClickerCaptureTarget.None;
    }

    /// <summary>
    /// High-efficiency native C# auto clicker using Win32 SendInput + Stopwatch sub-millisecond pacing.
    /// Runs independently on a high-priority background thread and responds to Hold/Toggle hotkeys
    /// even while FuncOverlay is closed, provided the autoclicker plugin is installed and enabled.
    /// </summary>
    public sealed class AutoClickerService : IDisposable
    {
        public const string PluginId = "autoclicker";
        public static readonly UIntPtr InjectedExtraInfo = new UIntPtr(0x41434C4Bu); // "ACLK"

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;

        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;

        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint MAPVK_VK_TO_VSC = 0;

        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;

        public const uint MouseMiddleCode = 0x04;
        public const uint MouseXButton1Code = 0x05;
        public const uint MouseXButton2Code = 0x06;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        public static extern IntPtr GetMessageExtraInfo();

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        private readonly Dispatcher _dispatcher;
        private readonly PluginManager _pluginManager;
        private readonly object _syncLock = new object();

        private CancellationTokenSource? _workerCts;
        private Thread? _workerThread;

        private volatile bool _pluginEnabled;
        private volatile bool _isRunning;
        private double _targetCps = 10.0;
        private string _rawCpsText = "10";
        private double _actualCps;
        private long _clickCount;
        private int _configVersion;

        private string _actionType = "mouse";
        private string _mouseButton = "left";
        private uint _keyboardVk = 32;
        private string _keyboardKeyName = "Space";

        private string _triggerMode = "toggle";
        private string _hotkeyType = "keyboard";
        private uint _hotkeyCode = 117;
        private string _hotkeyName = "F6";

        private AutoClickerCaptureTarget _captureTarget = AutoClickerCaptureTarget.None;
        private uint _suppressKeyUpVk;
        private bool _hotkeyHeldDown;

        public event Action<AutoClickerStateSnapshot>? StateChanged;

        public bool IsPluginEnabled => _pluginEnabled;
        public bool IsRunning => _isRunning;
        public AutoClickerCaptureTarget CaptureTarget => _captureTarget;

        public AutoClickerService(Dispatcher dispatcher, PluginManager pluginManager)
        {
            _dispatcher = dispatcher;
            _pluginManager = pluginManager;
            ReloadConfigFromMetadata();
        }

        public static bool IsCurrentMessageInjected()
        {
            try
            {
                return (ulong)GetMessageExtraInfo().ToInt64() == InjectedExtraInfo.ToUInt64();
            }
            catch
            {
                return false;
            }
        }

        public AutoClickerStateSnapshot GetSnapshot()
        {
            lock (_syncLock)
            {
                return new AutoClickerStateSnapshot
                {
                    IsEnabled = _pluginEnabled,
                    IsRunning = _isRunning,
                    TargetCps = _targetCps,
                    RawCpsText = _rawCpsText,
                    ActualCps = _actualCps,
                    ClickCount = _clickCount,
                    ActionType = _actionType,
                    MouseButton = _mouseButton,
                    KeyboardVk = _keyboardVk,
                    KeyboardKeyName = _keyboardKeyName,
                    TriggerMode = _triggerMode,
                    HotkeyType = _hotkeyType,
                    HotkeyCode = _hotkeyCode,
                    HotkeyName = _hotkeyName,
                    CaptureTarget = _captureTarget
                };
            }
        }

        public void ReloadConfigFromMetadata()
        {
            var folder = _pluginManager.FindFolderByPluginId(PluginId);
            if (folder == null || !folder.Metadata.enabled)
            {
                lock (_syncLock)
                {
                    _pluginEnabled = false;
                    _captureTarget = AutoClickerCaptureTarget.None;
                    _hotkeyHeldDown = false;
                }
                StopClicking(raiseEvent: false);
                NotifyStateChanged();
                return;
            }

            var merged = PluginManager.GetMergedSettings(folder.Metadata);
            lock (_syncLock)
            {
                _pluginEnabled = true;

                string cpsStr = GetString(merged, "cps", "10");
                if (TryParseCps(cpsStr, out double parsedCps))
                {
                    _targetCps = parsedCps;
                    _rawCpsText = cpsStr.Trim();
                }

                string act = GetString(merged, "action_type", "mouse").Trim().ToLowerInvariant();
                _actionType = act == "keyboard" ? "keyboard" : "mouse";

                string mb = GetString(merged, "mouse_button", "left").Trim().ToLowerInvariant();
                _mouseButton = (mb == "right" || mb == "middle") ? mb : "left";

                int kbVk = GetInt(merged, "keyboard_key_vk", 32);
                _keyboardVk = kbVk > 0 ? (uint)kbVk : 32u;
                string kbName = GetString(merged, "keyboard_key_name", string.Empty);
                _keyboardKeyName = string.IsNullOrWhiteSpace(kbName)
                    ? FormatVirtualKeyName(_keyboardVk)
                    : kbName.Trim();

                string trig = GetString(merged, "trigger_mode", "toggle").Trim().ToLowerInvariant();
                _triggerMode = trig == "hold" ? "hold" : "toggle";

                string hkType = GetString(merged, "hotkey_type", "keyboard").Trim().ToLowerInvariant();
                if (hkType != "keyboard" && hkType != "mouse" && hkType != "none") hkType = "keyboard";
                _hotkeyType = hkType;

                int hkCode = GetInt(merged, "hotkey_code", 117);
                _hotkeyCode = hkCode >= 0 ? (uint)hkCode : 0u;

                string hkName = GetString(merged, "hotkey_name", string.Empty);
                if (_hotkeyType == "none" || _hotkeyCode == 0)
                {
                    _hotkeyType = "none";
                    _hotkeyCode = 0;
                    _hotkeyName = "None";
                }
                else
                {
                    _hotkeyName = string.IsNullOrWhiteSpace(hkName)
                        ? (_hotkeyType == "mouse" ? FormatMouseCodeName(_hotkeyCode) : FormatVirtualKeyName(_hotkeyCode))
                        : hkName.Trim();
                }

                _configVersion++;
            }

            NotifyStateChanged();
        }

        public bool SetCpsFromInput(string rawText)
        {
            if (!TryParseCps(rawText, out double cps))
            {
                return false;
            }

            string cleanText = rawText.Trim();
            lock (_syncLock)
            {
                _targetCps = cps;
                _rawCpsText = cleanText;
                _configVersion++;
            }

            _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
            {
                ["cps"] = cleanText
            });
            NotifyStateChanged();
            return true;
        }

        public void SetActionType(string actionType)
        {
            string normalized = string.Equals(actionType, "keyboard", StringComparison.OrdinalIgnoreCase)
                ? "keyboard"
                : "mouse";

            lock (_syncLock)
            {
                _actionType = normalized;
                _configVersion++;
            }

            _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
            {
                ["action_type"] = normalized
            });
            NotifyStateChanged();
        }

        public void SetMouseButton(string button)
        {
            string normalized = (button ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "right" => "right",
                "middle" => "middle",
                _ => "left"
            };

            lock (_syncLock)
            {
                _mouseButton = normalized;
                _configVersion++;
            }

            _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
            {
                ["mouse_button"] = normalized
            });
            NotifyStateChanged();
        }

        public void SetTriggerMode(string mode)
        {
            string normalized = string.Equals(mode, "hold", StringComparison.OrdinalIgnoreCase)
                ? "hold"
                : "toggle";

            bool shouldStop = false;
            lock (_syncLock)
            {
                _triggerMode = normalized;
                if (normalized == "hold" && _isRunning && !_hotkeyHeldDown)
                {
                    shouldStop = true;
                }
            }

            _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
            {
                ["trigger_mode"] = normalized
            });

            if (shouldStop)
            {
                StopClicking(raiseEvent: false);
            }
            NotifyStateChanged();
        }

        public void ClearHotkey()
        {
            lock (_syncLock)
            {
                _hotkeyType = "none";
                _hotkeyCode = 0;
                _hotkeyName = "None";
                _hotkeyHeldDown = false;
                if (_captureTarget == AutoClickerCaptureTarget.Hotkey)
                {
                    _captureTarget = AutoClickerCaptureTarget.None;
                }
            }

            _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
            {
                ["hotkey_type"] = "none",
                ["hotkey_code"] = 0,
                ["hotkey_name"] = "None"
            });
            NotifyStateChanged();
        }

        public void StartCapture(AutoClickerCaptureTarget target)
        {
            lock (_syncLock)
            {
                _captureTarget = (_captureTarget == target) ? AutoClickerCaptureTarget.None : target;
            }
            NotifyStateChanged();
        }

        public void CancelCapture()
        {
            bool changed = false;
            lock (_syncLock)
            {
                if (_captureTarget != AutoClickerCaptureTarget.None)
                {
                    _captureTarget = AutoClickerCaptureTarget.None;
                    changed = true;
                }
            }
            if (changed)
            {
                NotifyStateChanged();
            }
        }

        public void ToggleClicking(int startDelayMs = 0)
        {
            if (!_pluginEnabled) return;
            if (_isRunning)
            {
                StopClicking();
            }
            else
            {
                StartClicking(startDelayMs);
            }
        }

        public void StartClicking(int startDelayMs = 0)
        {
            if (!_pluginEnabled) return;

            CancellationTokenSource cts;
            lock (_syncLock)
            {
                if (_isRunning) return;
                _isRunning = true;
                _actualCps = 0;
                _clickCount = 0;
                _workerCts?.Cancel();
                _workerCts?.Dispose();
                cts = new CancellationTokenSource();
                _workerCts = cts;
            }

            _workerThread = new Thread(() => ClickWorkerLoop(cts.Token, startDelayMs))
            {
                IsBackground = true,
                Priority = ThreadPriority.Highest,
                Name = "FuncOverlayAutoClickerWorker"
            };
            _workerThread.Start();
            NotifyStateChanged();
        }

        public void StopClicking(bool raiseEvent = true)
        {
            CancellationTokenSource? ctsToCancel;
            lock (_syncLock)
            {
                if (!_isRunning && _workerCts == null) return;
                _isRunning = false;
                _actualCps = 0;
                ctsToCancel = _workerCts;
                _workerCts = null;
            }

            if (ctsToCancel != null)
            {
                try { ctsToCancel.Cancel(); } catch { }
            }

            if (raiseEvent)
            {
                NotifyStateChanged();
            }
        }

        /// <summary>
        /// Processes low-level keyboard hook messages. Returns true if the message should be swallowed.
        /// Accepts LShift, RShift, LAlt, RAlt, LCtrl, RCtrl, and any standard key.
        /// </summary>
        public bool ProcessKeyboardHook(int wParam, uint vkCode, uint scanCode, uint flags, UIntPtr extraInfo)
        {
            if (!_pluginEnabled) return false;
            if (extraInfo == InjectedExtraInfo) return false;

            bool isKeyDown = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
            bool isKeyUp = wParam == WM_KEYUP || wParam == WM_SYSKEYUP;
            if (!isKeyDown && !isKeyUp) return false;

            // On international Windows layouts (AltGr), pressing RAlt emits a fake LCtrl before RMENU
            if (vkCode == 0xA2 && scanCode == 0x21D)
            {
                return _captureTarget != AutoClickerCaptureTarget.None;
            }

            AutoClickerCaptureTarget currentCapture = _captureTarget;
            if (currentCapture != AutoClickerCaptureTarget.None)
            {
                if (isKeyDown)
                {
                    if (_suppressKeyUpVk == vkCode)
                    {
                        return true;
                    }

                    _suppressKeyUpVk = vkCode;
                    string keyName = FormatVirtualKeyName(vkCode, scanCode, flags);

                    if (currentCapture == AutoClickerCaptureTarget.ActionKey)
                    {
                        lock (_syncLock)
                        {
                            _keyboardVk = vkCode;
                            _keyboardKeyName = keyName;
                            _actionType = "keyboard";
                            _captureTarget = AutoClickerCaptureTarget.None;
                            _configVersion++;
                        }

                        _dispatcher.BeginInvoke(new Action(() =>
                        {
                            _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
                            {
                                ["action_type"] = "keyboard",
                                ["keyboard_key_vk"] = (int)vkCode,
                                ["keyboard_key_name"] = keyName
                            });
                            NotifyStateChanged();
                        }));
                    }
                    else if (currentCapture == AutoClickerCaptureTarget.Hotkey)
                    {
                        lock (_syncLock)
                        {
                            _hotkeyType = "keyboard";
                            _hotkeyCode = vkCode;
                            _hotkeyName = keyName;
                            _hotkeyHeldDown = false;
                            _captureTarget = AutoClickerCaptureTarget.None;
                        }

                        _dispatcher.BeginInvoke(new Action(() =>
                        {
                            _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
                            {
                                ["hotkey_type"] = "keyboard",
                                ["hotkey_code"] = (int)vkCode,
                                ["hotkey_name"] = keyName
                            });
                            NotifyStateChanged();
                        }));
                    }
                    return true;
                }

                if (isKeyUp && _suppressKeyUpVk == vkCode)
                {
                    _suppressKeyUpVk = 0;
                    return true;
                }

                return false;
            }

            if (isKeyUp && _suppressKeyUpVk == vkCode)
            {
                _suppressKeyUpVk = 0;
                return true;
            }

            if (string.Equals(_hotkeyType, "keyboard", StringComparison.OrdinalIgnoreCase) &&
                _hotkeyCode != 0 &&
                VirtualKeysMatch(_hotkeyCode, vkCode))
            {
                HandleHotkeyEdge(isKeyDown);
            }

            return false;
        }

        /// <summary>
        /// Processes low-level mouse hook messages for hotkey binding/activation (Middle, XButton1, XButton2).
        /// </summary>
        public bool ProcessMouseHook(int wParam, uint mouseData, UIntPtr extraInfo)
        {
            if (!_pluginEnabled) return false;
            if (extraInfo == InjectedExtraInfo) return false;

            uint mouseCode = 0;
            bool isDown = false;
            bool isUp = false;

            if (wParam == WM_MBUTTONDOWN)
            {
                mouseCode = MouseMiddleCode;
                isDown = true;
            }
            else if (wParam == WM_MBUTTONUP)
            {
                mouseCode = MouseMiddleCode;
                isUp = true;
            }
            else if (wParam == WM_XBUTTONDOWN)
            {
                ushort xbtn = (ushort)((mouseData >> 16) & 0xFFFF);
                mouseCode = xbtn == 1 ? MouseXButton1Code : (xbtn == 2 ? MouseXButton2Code : 0u);
                isDown = mouseCode != 0;
            }
            else if (wParam == WM_XBUTTONUP)
            {
                ushort xbtn = (ushort)((mouseData >> 16) & 0xFFFF);
                mouseCode = xbtn == 1 ? MouseXButton1Code : (xbtn == 2 ? MouseXButton2Code : 0u);
                isUp = mouseCode != 0;
            }

            if (mouseCode == 0) return false;

            if (_captureTarget == AutoClickerCaptureTarget.Hotkey)
            {
                if (isDown)
                {
                    string btnName = FormatMouseCodeName(mouseCode);
                    lock (_syncLock)
                    {
                        _hotkeyType = "mouse";
                        _hotkeyCode = mouseCode;
                        _hotkeyName = btnName;
                        _hotkeyHeldDown = false;
                        _captureTarget = AutoClickerCaptureTarget.None;
                    }

                    _dispatcher.BeginInvoke(new Action(() =>
                    {
                        _pluginManager.UpdatePluginSettings(PluginId, new Dictionary<string, object?>
                        {
                            ["hotkey_type"] = "mouse",
                            ["hotkey_code"] = (int)mouseCode,
                            ["hotkey_name"] = btnName
                        });
                        NotifyStateChanged();
                    }));
                    return true;
                }
                return isUp;
            }

            if (string.Equals(_hotkeyType, "mouse", StringComparison.OrdinalIgnoreCase) &&
                _hotkeyCode == mouseCode)
            {
                HandleHotkeyEdge(isDown);
            }

            return false;
        }

        private void HandleHotkeyEdge(bool isDown)
        {
            string mode;
            bool wasHeld;
            lock (_syncLock)
            {
                mode = _triggerMode;
                wasHeld = _hotkeyHeldDown;
                if (isDown && wasHeld)
                {
                    return; // Ignore keyboard auto-repeat
                }
                _hotkeyHeldDown = isDown;
            }

            if (mode == "hold")
            {
                if (isDown)
                {
                    StartClicking(startDelayMs: 0);
                }
                else
                {
                    StopClicking();
                }
            }
            else
            {
                if (isDown)
                {
                    ToggleClicking(startDelayMs: 0);
                }
            }
        }

        private void ClickWorkerLoop(CancellationToken ct, int startDelayMs)
        {
            bool timerActive = false;
            try
            {
                try
                {
                    timerActive = timeBeginPeriod(1) == 0;
                }
                catch { }

                if (startDelayMs > 0)
                {
                    long delayEnd = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * (startDelayMs / 1000.0));
                    while (!ct.IsCancellationRequested && Stopwatch.GetTimestamp() < delayEnd)
                    {
                        Thread.Sleep(1);
                    }
                }

                int lastConfigVer = -1;
                double localCps = 10.0;
                INPUT[] singleClickInputs = Array.Empty<INPUT>();
                int inputStructSize = Marshal.SizeOf<INPUT>();

                double ticksPerClick = Stopwatch.Frequency / localCps;
                long nextClickTick = Stopwatch.GetTimestamp();

                long metricWindowStart = Stopwatch.GetTimestamp();
                long metricWindowClicks = 0;
                long totalClicks = 0;

                while (!ct.IsCancellationRequested)
                {
                    int currentVer = Volatile.Read(ref _configVersion);
                    if (currentVer != lastConfigVer)
                    {
                        string actType;
                        string mouseBtn;
                        uint kbVk;
                        lock (_syncLock)
                        {
                            localCps = _targetCps;
                            actType = _actionType;
                            mouseBtn = _mouseButton;
                            kbVk = _keyboardVk;
                            lastConfigVer = _configVersion;
                        }

                        singleClickInputs = BuildClickInputPair(actType, mouseBtn, kbVk);
                        ticksPerClick = Stopwatch.Frequency / Math.Clamp(localCps, 0.1, 20000.0);
                        nextClickTick = Stopwatch.GetTimestamp();
                    }

                    long now = Stopwatch.GetTimestamp();
                    if (now < nextClickTick)
                    {
                        double remainingMs = ((nextClickTick - now) * 1000.0) / Stopwatch.Frequency;
                        if (remainingMs > 2.5)
                        {
                            Thread.Sleep(1);
                        }
                        else if (remainingMs > 0.15)
                        {
                            Thread.SpinWait(64);
                        }
                        else
                        {
                            Thread.SpinWait(8);
                        }
                        continue;
                    }

                    // Compute catch-up batch up to 8 clicks at extreme high CPS (>1500) so Windows stays responsive
                    long behindTicks = now - nextClickTick;
                    int clicksDue = 1;
                    if (localCps > 800.0 && behindTicks > ticksPerClick)
                    {
                        clicksDue = Math.Min(8, 1 + (int)(behindTicks / ticksPerClick));
                    }

                    if (clicksDue == 1)
                    {
                        SendInput(2u, singleClickInputs, inputStructSize);
                        totalClicks++;
                        metricWindowClicks++;
                        nextClickTick += (long)Math.Max(1.0, ticksPerClick);
                    }
                    else
                    {
                        INPUT[] batch = new INPUT[clicksDue * 2];
                        for (int i = 0; i < clicksDue; i++)
                        {
                            batch[i * 2] = singleClickInputs[0];
                            batch[i * 2 + 1] = singleClickInputs[1];
                        }
                        SendInput((uint)batch.Length, batch, inputStructSize);
                        totalClicks += clicksDue;
                        metricWindowClicks += clicksDue;
                        nextClickTick += (long)Math.Max(1.0, ticksPerClick * clicksDue);
                    }

                    // Keep schedule bounded if stalled
                    if (now - nextClickTick > Stopwatch.Frequency / 4)
                    {
                        nextClickTick = now;
                    }

                    long elapsedMetricTicks = now - metricWindowStart;
                    if (elapsedMetricTicks >= Stopwatch.Frequency / 4) // Update stats every ~250ms
                    {
                        double windowSec = (double)elapsedMetricTicks / Stopwatch.Frequency;
                        double measured = windowSec > 0 ? metricWindowClicks / windowSec : 0.0;
                        lock (_syncLock)
                        {
                            _actualCps = measured;
                            _clickCount = totalClicks;
                        }
                        metricWindowStart = now;
                        metricWindowClicks = 0;
                        NotifyStateChanged();
                    }
                }
            }
            catch { }
            finally
            {
                if (timerActive)
                {
                    try { timeEndPeriod(1); } catch { }
                }

                lock (_syncLock)
                {
                    _isRunning = false;
                    _actualCps = 0;
                }
                NotifyStateChanged();
            }
        }

        private static INPUT[] BuildClickInputPair(string actionType, string mouseButton, uint keyboardVk)
        {
            if (string.Equals(actionType, "keyboard", StringComparison.OrdinalIgnoreCase))
            {
                ushort vk = (ushort)Math.Clamp(keyboardVk, 1u, 254u);
                ushort scan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC);
                uint extFlag = IsExtendedVirtualKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0u;

                return new[]
                {
                    new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        U = new INPUTUNION
                        {
                            ki = new KEYBDINPUT
                            {
                                wVk = vk,
                                wScan = scan,
                                dwFlags = extFlag,
                                dwExtraInfo = InjectedExtraInfo
                            }
                        }
                    },
                    new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        U = new INPUTUNION
                        {
                            ki = new KEYBDINPUT
                            {
                                wVk = vk,
                                wScan = scan,
                                dwFlags = extFlag | KEYEVENTF_KEYUP,
                                dwExtraInfo = InjectedExtraInfo
                            }
                        }
                    }
                };
            }

            (uint downFlag, uint upFlag) = mouseButton switch
            {
                "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
                "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
                _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
            };

            return new[]
            {
                new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new INPUTUNION
                    {
                        mi = new MOUSEINPUT { dwFlags = downFlag, dwExtraInfo = InjectedExtraInfo }
                    }
                },
                new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new INPUTUNION
                    {
                        mi = new MOUSEINPUT { dwFlags = upFlag, dwExtraInfo = InjectedExtraInfo }
                    }
                }
            };
        }

        private static bool IsExtendedVirtualKey(uint vk)
        {
            return vk == 0xA5 || // VK_RMENU (RAlt)
                   vk == 0xA3 || // VK_RCONTROL
                   vk == 0x5C || // VK_RWIN
                   vk == 0x5D || // VK_APPS
                   vk == 0x2D || // VK_INSERT
                   vk == 0x2E || // VK_DELETE
                   vk == 0x24 || // VK_HOME
                   vk == 0x23 || // VK_END
                   vk == 0x21 || // VK_PRIOR (PageUp)
                   vk == 0x22 || // VK_NEXT (PageDown)
                   vk == 0x25 || // VK_LEFT
                   vk == 0x26 || // VK_UP
                   vk == 0x27 || // VK_RIGHT
                   vk == 0x28 || // VK_DOWN
                   vk == 0x6F || // VK_DIVIDE
                   vk == 0x90 || // VK_NUMLOCK
                   vk == 0x2C;   // VK_SNAPSHOT
        }

        private static bool VirtualKeysMatch(uint boundVk, uint hookVk)
        {
            if (boundVk == hookVk) return true;
            if (boundVk == 0x10 && (hookVk == 0xA0 || hookVk == 0xA1)) return true;
            if (boundVk == 0x11 && (hookVk == 0xA2 || hookVk == 0xA3)) return true;
            if (boundVk == 0x12 && (hookVk == 0xA4 || hookVk == 0xA5)) return true;
            return false;
        }

        public static string FormatMouseCodeName(uint mouseCode)
        {
            return mouseCode switch
            {
                MouseMiddleCode => "Mouse3",
                MouseXButton1Code => "Mouse4",
                MouseXButton2Code => "Mouse5",
                _ => "None"
            };
        }

        public static string FormatVirtualKeyName(uint vk, uint scanCode = 0, uint flags = 0)
        {
            bool isExtended = (flags & 0x01) != 0;
            return vk switch
            {
                0xA0 => "LShift",
                0xA1 => "RShift",
                0x10 => "Shift",
                0xA2 => "LCtrl",
                0xA3 => "RCtrl",
                0x11 => "Ctrl",
                0xA4 => "LAlt",
                0xA5 => "RAlt",
                0x12 => "Alt",
                0x5B => "LWin",
                0x5C => "RWin",
                0x5D => "Apps",
                0x08 => "Backspace",
                0x09 => "Tab",
                0x0D => isExtended ? "NumEnter" : "Enter",
                0x13 => "Pause",
                0x14 => "CapsLock",
                0x1B => "Esc",
                0x20 => "Space",
                0x21 => "PageUp",
                0x22 => "PageDown",
                0x23 => "End",
                0x24 => "Home",
                0x25 => "Left",
                0x26 => "Up",
                0x27 => "Right",
                0x28 => "Down",
                0x2C => "PrintScreen",
                0x2D => "Insert",
                0x2E => "Delete",
                0x90 => "NumLock",
                0x91 => "ScrollLock",
                0x6A => "Num*",
                0x6B => "Num+",
                0x6D => "Num-",
                0x6E => "Num.",
                0x6F => "Num/",
                0xBA => ";",
                0xBB => "=",
                0xBC => ",",
                0xBD => "-",
                0xBE => ".",
                0xBF => "/",
                0xC0 => "`",
                0xDB => "[",
                0xDC => "\\",
                0xDD => "]",
                0xDE => "'",
                >= 0x30 and <= 0x39 => ((char)vk).ToString(),
                >= 0x41 and <= 0x5A => ((char)vk).ToString(),
                >= 0x60 and <= 0x69 => $"Num{vk - 0x60}",
                >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
                _ => $"VK_{vk:X2}"
            };
        }

        private static bool TryParseCps(string? raw, out double cps)
        {
            cps = 10.0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string cleaned = raw.Trim().Replace(',', '.');
            if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                return false;
            }
            if (double.IsNaN(val) || double.IsInfinity(val) || val <= 0)
            {
                return false;
            }
            cps = Math.Clamp(val, 0.1, 20000.0);
            return true;
        }

        private void NotifyStateChanged()
        {
            AutoClickerStateSnapshot snap = GetSnapshot();
            _dispatcher.BeginInvoke(new Action(() => StateChanged?.Invoke(snap)));
        }

        private static string GetString(Dictionary<string, object?> dict, string key, string fallback)
        {
            if (dict.TryGetValue(key, out object? raw) && raw != null)
            {
                if (raw is System.Text.Json.JsonElement el)
                {
                    if (el.ValueKind == System.Text.Json.JsonValueKind.String) return el.GetString() ?? fallback;
                    return el.ToString();
                }
                return Convert.ToString(raw, CultureInfo.InvariantCulture) ?? fallback;
            }
            return fallback;
        }

        private static int GetInt(Dictionary<string, object?> dict, string key, int fallback)
        {
            if (dict.TryGetValue(key, out object? raw) && raw != null)
            {
                if (raw is int i) return i;
                if (raw is long l) return (int)l;
                if (raw is System.Text.Json.JsonElement el && el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetInt32(out int parsed))
                {
                    return parsed;
                }
                if (int.TryParse(raw.ToString(), out int strParsed)) return strParsed;
            }
            return fallback;
        }

        public void Dispose()
        {
            StopClicking(raiseEvent: false);
        }
    }
}
