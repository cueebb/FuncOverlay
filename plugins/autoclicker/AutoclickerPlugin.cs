using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using FuncOverlay.Sdk;

namespace FuncOverlay.Plugins.Autoclicker
{
    public sealed class AutoclickerPlugin : FuncOverlayPluginBase
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;

        private const int VK_MBUTTON = 0x04;
        private const int VK_XBUTTON1 = 0x05;
        private const int VK_XBUTTON2 = 0x06;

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

        private const ulong AutoclickerExtraTag = 0x4155544FUL; // "AUTO"

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, [MarshalAs(UnmanagedType.LPArray), In] INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private IntPtr _keyboardHook;
        private IntPtr _mouseHook;
        private HookProc? _keyboardHookProc;
        private HookProc? _mouseHookProc;

        private Thread? _workerThread;
        private readonly ManualResetEventSlim _startSignal = new ManualResetEventSlim(false);
        private volatile bool _disposing;
        private volatile bool _isRunning;
        private volatile bool _isListeningActionKey;
        private volatile bool _isListeningHotkey;
        private bool _hotkeyPhysicallyDown;

        // Config state
        private int _cps = 20;
        private string _actionType = "mouse";   // "mouse" | "keyboard"
        private string _mouseButton = "left";   // "left" | "middle" | "right"
        private int _keyVk = 0x20;              // Space
        private string _keyName = "Space";
        private string _triggerMode = "toggle"; // "toggle" | "hold"
        private int _hotkeyVk = 0x75;           // F6
        private string _hotkeyName = "F6";
        private bool _hotkeyIsMouse;

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = null
        };

        public override void OnLoad(IOverlayContext context)
        {
            base.OnLoad(context);
            LoadSettingsFromMap(context.GetSettings());
            RenderUi();
            try
            {
                StartWorkerThread();
            }
            catch (Exception ex)
            {
                context.Log($"Autoclicker worker start failed: {ex.Message}");
            }
            try
            {
                EnsureHooksInstalled();
            }
            catch (Exception ex)
            {
                context.Log($"Autoclicker hook install failed: {ex.Message}");
            }
        }

        public override void OnRender()
        {
            RenderUi();
        }

        public override void OnHostEvent(PluginHostEvent evt)
        {
            switch ((evt.EventName ?? string.Empty).ToLowerInvariant())
            {
                case "overlay_opened":
                    _isListeningActionKey = false;
                    _isListeningHotkey = false;
                    RenderUi();
                    break;

                case "overlay_closed":
                    _isListeningActionKey = false;
                    _isListeningHotkey = false;
                    break;

                case "settings_updated":
                    if (evt.Settings != null)
                    {
                        LoadSettingsFromMap(evt.Settings);
                        RenderUi();
                    }
                    break;

                case "ui_action":
                    HandleUiAction(evt.ActionId ?? string.Empty, evt.Query, evt.Value);
                    break;

                case "plugin_unload":
                    Cleanup();
                    break;
            }
        }

        public override void OnUnload()
        {
            Cleanup();
            base.OnUnload();
        }

        private void Cleanup()
        {
            if (_disposing) return;
            _disposing = true;
            _isRunning = false;
            _isListeningActionKey = false;
            _isListeningHotkey = false;
            _startSignal.Set();

            RemoveHooks();

            try
            {
                if (_workerThread != null && _workerThread.IsAlive)
                {
                    _workerThread.Join(300);
                }
            }
            catch { }

            try { _startSignal.Dispose(); } catch { }
        }

        private void LoadSettingsFromMap(IReadOnlyDictionary<string, object?> settings)
        {
            _cps = Math.Clamp(ReadInt(settings, "cps", 20), 1, 100000);

            string act = ReadString(settings, "actionType", "mouse").Trim().ToLowerInvariant();
            _actionType = act == "keyboard" ? "keyboard" : "mouse";

            string mb = ReadString(settings, "mouseButton", "left").Trim().ToLowerInvariant();
            _mouseButton = mb is "middle" or "right" ? mb : "left";

            _keyVk = ReadInt(settings, "keyVk", 0x20);
            if (_keyVk <= 0) _keyVk = 0x20;
            _keyName = ReadString(settings, "keyName", FormatVkName(_keyVk, false));
            if (string.IsNullOrWhiteSpace(_keyName)) _keyName = FormatVkName(_keyVk, false);

            string trig = ReadString(settings, "triggerMode", "toggle").Trim().ToLowerInvariant();
            _triggerMode = trig == "hold" ? "hold" : "toggle";

            _hotkeyVk = ReadInt(settings, "hotkeyVk", 0x75);
            if (_hotkeyVk <= 0) _hotkeyVk = 0x75;
            _hotkeyIsMouse = ReadBool(settings, "hotkeyIsMouse", false);
            _hotkeyName = ReadString(settings, "hotkeyName", FormatVkName(_hotkeyVk, _hotkeyIsMouse));
            if (string.IsNullOrWhiteSpace(_hotkeyName)) _hotkeyName = FormatVkName(_hotkeyVk, _hotkeyIsMouse);
        }

        private void HandleUiAction(string actionId, string? query, double? value)
        {
            switch (actionId.Trim().ToLowerInvariant())
            {
                case "toggle_running":
                    _isListeningActionKey = false;
                    _isListeningHotkey = false;
                    SetRunning(!_isRunning);
                    break;

                case "cps_changed":
                    if (int.TryParse((query ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int liveCps) && liveCps > 0)
                    {
                        _cps = Math.Clamp(liveCps, 1, 100000);
                        Context?.UpdateSetting("cps", _cps);
                    }
                    break;

                case "cps_commit":
                    if (int.TryParse((query ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int commitCps))
                    {
                        _cps = Math.Clamp(commitCps, 1, 100000);
                    }
                    else
                    {
                        _cps = Math.Clamp(_cps, 1, 100000);
                    }
                    Context?.UpdateSetting("cps", _cps);
                    RenderUi();
                    break;

                case "set_action_type":
                    _isListeningActionKey = false;
                    _actionType = string.Equals(query, "keyboard", StringComparison.OrdinalIgnoreCase)
                        ? "keyboard"
                        : "mouse";
                    Context?.UpdateSetting("actionType", _actionType);
                    RenderUi();
                    break;

                case "set_mouse_button":
                    string btn = (query ?? "left").Trim().ToLowerInvariant();
                    _mouseButton = btn is "middle" or "right" ? btn : "left";
                    Context?.UpdateSetting("mouseButton", _mouseButton);
                    RenderUi();
                    break;

                case "choose_action_button":
                    _isListeningHotkey = false;
                    _isListeningActionKey = !_isListeningActionKey;
                    RenderUi();
                    break;

                case "action_key_captured":
                    if (value.HasValue && value.Value > 0)
                    {
                        ApplyCapturedActionKey((int)Math.Round(value.Value));
                    }
                    break;

                case "set_trigger_mode":
                    _triggerMode = string.Equals(query, "hold", StringComparison.OrdinalIgnoreCase)
                        ? "hold"
                        : "toggle";
                    if (_triggerMode == "hold" && _isRunning && !_hotkeyPhysicallyDown)
                    {
                        SetRunning(false);
                    }
                    Context?.UpdateSetting("triggerMode", _triggerMode);
                    RenderUi();
                    break;

                case "choose_hotkey":
                    _isListeningActionKey = false;
                    _isListeningHotkey = !_isListeningHotkey;
                    RenderUi();
                    break;

                case "hotkey_captured":
                    if (value.HasValue && value.Value > 0)
                    {
                        ApplyCapturedHotkey((int)Math.Round(value.Value), isMouse: false);
                    }
                    break;
            }
        }

        private void ApplyCapturedActionKey(int vk)
        {
            _isListeningActionKey = false;
            _keyVk = vk;
            _keyName = FormatVkName(vk, isMouse: false);
            Context?.UpdateSettings(new Dictionary<string, object?>
            {
                ["keyVk"] = _keyVk,
                ["keyName"] = _keyName
            });
            RenderUiOnDispatcher();
        }

        private void ApplyCapturedHotkey(int vk, bool isMouse)
        {
            _isListeningHotkey = false;
            _hotkeyPhysicallyDown = false;
            _hotkeyVk = vk;
            _hotkeyIsMouse = isMouse;
            _hotkeyName = FormatVkName(vk, isMouse);
            Context?.UpdateSettings(new Dictionary<string, object?>
            {
                ["hotkeyVk"] = _hotkeyVk,
                ["hotkeyName"] = _hotkeyName,
                ["hotkeyIsMouse"] = _hotkeyIsMouse
            });
            RenderUiOnDispatcher();
        }

        private void SetRunning(bool running)
        {
            _isRunning = running;
            if (running)
            {
                _startSignal.Set();
            }
            else
            {
                _startSignal.Reset();
            }
            RenderUiOnDispatcher();
        }

        private void EnsureHooksInstalled()
        {
            void Install()
            {
                if (_disposing) return;
                IntPtr hMod = GetModuleHandle(null);

                if (_keyboardHook == IntPtr.Zero)
                {
                    _keyboardHookProc = KeyboardHookCallback;
                    _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardHookProc, hMod, 0);
                    if (_keyboardHook == IntPtr.Zero)
                    {
                        Context?.Log($"Autoclicker keyboard hook unavailable (Win32={Marshal.GetLastWin32Error()}).");
                    }
                }

                if (_mouseHook == IntPtr.Zero)
                {
                    _mouseHookProc = MouseHookCallback;
                    _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, hMod, 0);
                    if (_mouseHook == IntPtr.Zero)
                    {
                        Context?.Log($"Autoclicker mouse hook unavailable (Win32={Marshal.GetLastWin32Error()}).");
                    }
                }
            }

            if (Context?.UiDispatcher != null && !Context.UiDispatcher.CheckAccess())
            {
                Context.UiDispatcher.Invoke(Install);
            }
            else
            {
                Install();
            }
        }

        private void RemoveHooks()
        {
            void Uninstall()
            {
                if (_keyboardHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_keyboardHook);
                    _keyboardHook = IntPtr.Zero;
                }
                if (_mouseHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_mouseHook);
                    _mouseHook = IntPtr.Zero;
                }
            }

            try
            {
                if (Context?.UiDispatcher != null && !Context.UiDispatcher.CheckAccess())
                {
                    Context.UiDispatcher.Invoke(Uninstall);
                }
                else
                {
                    Uninstall();
                }
            }
            catch { }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_disposing)
            {
                int msg = wParam.ToInt32();
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    KBDLLHOOKSTRUCT kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if (kb.dwExtraInfo.ToUInt64() != AutoclickerExtraTag)
                    {
                        int vk = (int)kb.vkCode;

                        if (_isListeningActionKey && isDown)
                        {
                            _isListeningActionKey = false;
                            _ = Context?.UiDispatcher.BeginInvoke(new Action(() => ApplyCapturedActionKey(vk)));
                            return new IntPtr(1);
                        }

                        if (_isListeningHotkey && isDown)
                        {
                            _isListeningHotkey = false;
                            _ = Context?.UiDispatcher.BeginInvoke(new Action(() => ApplyCapturedHotkey(vk, isMouse: false)));
                            return new IntPtr(1);
                        }

                        if (!_hotkeyIsMouse && vk == _hotkeyVk)
                        {
                            HandleTriggerKeyEdge(isDown, isUp);
                        }
                    }
                }
            }

            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_disposing)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP || msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP)
                {
                    MSLLHOOKSTRUCT ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (ms.dwExtraInfo.ToUInt64() != AutoclickerExtraTag)
                    {
                        int mouseVk = 0;
                        bool isDown = false;
                        bool isUp = false;

                        if (msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP)
                        {
                            mouseVk = VK_MBUTTON;
                            isDown = msg == WM_MBUTTONDOWN;
                            isUp = msg == WM_MBUTTONUP;
                        }
                        else
                        {
                            uint xButton = (ms.mouseData >> 16) & 0xFFFF;
                            mouseVk = xButton == 1 ? VK_XBUTTON1 : (xButton == 2 ? VK_XBUTTON2 : 0);
                            isDown = msg == WM_XBUTTONDOWN;
                            isUp = msg == WM_XBUTTONUP;
                        }

                        if (mouseVk != 0 && (isDown || isUp))
                        {
                            if (_isListeningHotkey && isDown)
                            {
                                _isListeningHotkey = false;
                                _ = Context?.UiDispatcher.BeginInvoke(new Action(() => ApplyCapturedHotkey(mouseVk, isMouse: true)));
                                return new IntPtr(1);
                            }

                            if (_hotkeyIsMouse && mouseVk == _hotkeyVk)
                            {
                                HandleTriggerKeyEdge(isDown, isUp);
                            }
                        }
                    }
                }
            }

            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void HandleTriggerKeyEdge(bool isDown, bool isUp)
        {
            if (isDown)
            {
                if (_hotkeyPhysicallyDown) return; // Ignore auto-repeat while held
                _hotkeyPhysicallyDown = true;

                bool nextRunning = _triggerMode == "hold" ? true : !_isRunning;
                _isRunning = nextRunning;
                if (nextRunning) _startSignal.Set();
                else _startSignal.Reset();
                RenderUiAsync();
            }
            else if (isUp)
            {
                _hotkeyPhysicallyDown = false;
                if (_triggerMode == "hold" && _isRunning)
                {
                    _isRunning = false;
                    _startSignal.Reset();
                    RenderUiAsync();
                }
            }
        }

        private void RenderUiAsync()
        {
            if (Context?.UiDispatcher != null)
            {
                _ = Context.UiDispatcher.BeginInvoke(new Action(RenderUi));
            }
        }

        private void StartWorkerThread()
        {
            if (_workerThread != null) return;
            _workerThread = new Thread(ClickLoop)
            {
                IsBackground = true,
                Name = "FuncOverlayAutoclickerWorker",
                Priority = ThreadPriority.Highest
            };
            _workerThread.Start();
        }

        private void ClickLoop()
        {
            uint periodResult = timeBeginPeriod(1);
            try
            {
                long freq = Stopwatch.Frequency;
                int inputStructSize = Marshal.SizeOf<INPUT>();

                while (!_disposing)
                {
                    _startSignal.Wait();
                    if (_disposing) break;

                    long nextTick = Stopwatch.GetTimestamp();

                    while (_isRunning && !_disposing)
                    {
                        int currentCps = Math.Clamp(_cps, 1, 100000);
                        SendConfiguredPulse(inputStructSize);

                        double intervalTicks = (double)freq / currentCps;
                        nextTick += Math.Max(1L, (long)Math.Round(intervalTicks));

                        long now = Stopwatch.GetTimestamp();
                        long remaining = nextTick - now;

                        // Prevent burst catch-up if system stalls
                        if (remaining < -freq / 10)
                        {
                            nextTick = now;
                            remaining = 0;
                        }

                        if (remaining > 0)
                        {
                            double remainingMs = (remaining * 1000.0) / freq;
                            if (remainingMs > 2.2)
                            {
                                Thread.Sleep((int)Math.Floor(remainingMs - 1.5));
                            }

                            var spinner = new SpinWait();
                            while (_isRunning && !_disposing && Stopwatch.GetTimestamp() < nextTick)
                            {
                                spinner.SpinOnce(-1);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Context?.Log($"Autoclicker worker error: {ex.Message}");
            }
            finally
            {
                if (periodResult == 0)
                {
                    timeEndPeriod(1);
                }
            }
        }

        private void SendConfiguredPulse(int inputStructSize)
        {
            if (_actionType == "keyboard")
            {
                ushort vk = (ushort)Math.Clamp(_keyVk, 1, 254);
                ushort scan = (ushort)MapVirtualKey(vk, 0);
                uint extFlag = IsExtendedVirtualKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0u;

                INPUT[] inputs = new INPUT[2];
                inputs[0] = new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = vk,
                            wScan = scan,
                            dwFlags = extFlag,
                            time = 0,
                            dwExtraInfo = new UIntPtr(AutoclickerExtraTag)
                        }
                    }
                };
                inputs[1] = new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = vk,
                            wScan = scan,
                            dwFlags = extFlag | KEYEVENTF_KEYUP,
                            time = 0,
                            dwExtraInfo = new UIntPtr(AutoclickerExtraTag)
                        }
                    }
                };

                SendInput(2, inputs, inputStructSize);
            }
            else
            {
                (uint downFlag, uint upFlag) = _mouseButton switch
                {
                    "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
                    "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
                    _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
                };

                INPUT[] inputs = new INPUT[2];
                inputs[0] = new INPUT
                {
                    type = INPUT_MOUSE,
                    u = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            dx = 0,
                            dy = 0,
                            mouseData = 0,
                            dwFlags = downFlag,
                            time = 0,
                            dwExtraInfo = new UIntPtr(AutoclickerExtraTag)
                        }
                    }
                };
                inputs[1] = new INPUT
                {
                    type = INPUT_MOUSE,
                    u = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            dx = 0,
                            dy = 0,
                            mouseData = 0,
                            dwFlags = upFlag,
                            time = 0,
                            dwExtraInfo = new UIntPtr(AutoclickerExtraTag)
                        }
                    }
                };

                SendInput(2, inputs, inputStructSize);
            }
        }

        private void RenderUiOnDispatcher()
        {
            if (Context?.UiDispatcher != null && !Context.UiDispatcher.CheckAccess())
            {
                _ = Context.UiDispatcher.BeginInvoke(new Action(RenderUi));
            }
            else
            {
                RenderUi();
            }
        }

        private void RenderUi()
        {
            if (Context == null) return;

            var actionLeftColumnChildren = new List<object>
            {
                new Dictionary<string, object?>
                {
                    ["type"] = "text",
                    ["text"] = "ACTION",
                    ["fontSize"] = 10,
                    ["fontFamily"] = "Consolas",
                    ["bold"] = true,
                    ["muted"] = true
                },
                new Dictionary<string, object?>
                {
                    ["type"] = "select",
                    ["id"] = "action_type",
                    ["height"] = 30,
                    ["value"] = _actionType,
                    ["changeAction"] = "set_action_type",
                    ["options"] = new object[]
                    {
                        new { value = "mouse", label = "Mouse button" },
                        new { value = "keyboard", label = "Keyboard button" }
                    }
                }
            };

            if (_actionType == "mouse")
            {
                actionLeftColumnChildren.Add(new Dictionary<string, object?>
                {
                    ["type"] = "select",
                    ["id"] = "mouse_button",
                    ["height"] = 30,
                    ["value"] = _mouseButton,
                    ["changeAction"] = "set_mouse_button",
                    ["options"] = new object[]
                    {
                        new { value = "left", label = "Left" },
                        new { value = "middle", label = "Middle" },
                        new { value = "right", label = "Right" }
                    }
                });
            }
            else
            {
                actionLeftColumnChildren.Add(new Dictionary<string, object?>
                {
                    ["type"] = "grid",
                    ["columns"] = new[] { "*", "6", "auto" },
                    ["children"] = new object[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["type"] = "input",
                            ["id"] = "picked_key_display",
                            ["col"] = 0,
                            ["height"] = 30,
                            ["readOnly"] = true,
                            ["value"] = _isListeningActionKey ? "Press key..." : _keyName,
                            ["borderColor"] = _isListeningActionKey ? "#F4F4F5" : "#3F3F46",
                            ["color"] = _isListeningActionKey ? "#FFFFFF" : "#E4E4E7",
                            ["align"] = "center",
                            ["tooltip"] = "Selected keyboard key"
                        },
                        new Dictionary<string, object?>
                        {
                            ["type"] = "button",
                            ["id"] = "choose_action_button",
                            ["col"] = 2,
                            ["height"] = 30,
                            ["padding"] = new double[] { 10, 0 },
                            ["variant"] = _isListeningActionKey ? "primary" : "secondary",
                            ["fontSize"] = 11.5,
                            ["text"] = _isListeningActionKey ? "Listening..." : "Choose Button",
                            ["clickAction"] = "choose_action_button",
                            ["tooltip"] = "Press any key (supports LShift, RShift, LAlt, RAlt, LCtrl, RCtrl, etc.)"
                        }
                    }
                });
            }

            string toggleLabel = (_isRunning ? "Stop " : "Start ") + _hotkeyName;

            var payload = new Dictionary<string, object?>
            {
                ["type"] = "render",
                ["style"] = "gray",
                ["layout"] = "ui",
                ["width"] = 416,
                ["ui"] = new Dictionary<string, object?>
                {
                    ["type"] = "vstack",
                    ["spacing"] = 10,
                    ["children"] = new object[]
                    {
                        // Top Row: Action Section (Left) + CPS Field (Right-Top Corner)
                        new Dictionary<string, object?>
                        {
                            ["type"] = "grid",
                            ["columns"] = new[] { "*", "12", "136" },
                            ["children"] = new object[]
                            {
                                new Dictionary<string, object?>
                                {
                                    ["type"] = "vstack",
                                    ["col"] = 0,
                                    ["spacing"] = 6,
                                    ["children"] = actionLeftColumnChildren
                                },
                                new Dictionary<string, object?>
                                {
                                    ["type"] = "vstack",
                                    ["col"] = 2,
                                    ["spacing"] = 6,
                                    ["children"] = new object[]
                                    {
                                        new Dictionary<string, object?>
                                        {
                                            ["type"] = "text",
                                            ["text"] = "CPS",
                                            ["fontSize"] = 10,
                                            ["fontFamily"] = "Consolas",
                                            ["bold"] = true,
                                            ["muted"] = true
                                        },
                                        new Dictionary<string, object?>
                                        {
                                            ["type"] = "input",
                                            ["id"] = "cps_input",
                                            ["height"] = 30,
                                            ["inputType"] = "int",
                                            ["value"] = _cps.ToString(CultureInfo.InvariantCulture),
                                            ["placeholder"] = "20",
                                            ["align"] = "right",
                                            ["changeAction"] = "cps_changed",
                                            ["submitAction"] = "cps_commit",
                                            ["tooltip"] = "Clicks per second (1 - 100000)"
                                        },
                                        new Dictionary<string, object?>
                                        {
                                            ["type"] = "badge",
                                            ["height"] = 30,
                                            ["dotColor"] = _isRunning ? "#22C55E" : "#71717A",
                                            ["text"] = _isRunning ? "Running" : "Idle",
                                            ["align"] = "stretch"
                                        }
                                    }
                                }
                            }
                        },
                        new Dictionary<string, object?>
                        {
                            ["type"] = "divider"
                        },
                        // Bottom Row: Hold/Toggle + Hotkey (Left-Bottom Corner) + Fixed-Size Start/Stop Button (Right-Bottom Corner)
                        new Dictionary<string, object?>
                        {
                            ["type"] = "grid",
                            ["columns"] = new[] { "*", "12", "136" },
                            ["children"] = new object[]
                            {
                                new Dictionary<string, object?>
                                {
                                    ["type"] = "grid",
                                    ["col"] = 0,
                                    ["valign"] = "bottom",
                                    ["columns"] = new[] { "88", "6", "*", "6", "auto" },
                                    ["children"] = new object[]
                                    {
                                        new Dictionary<string, object?>
                                        {
                                            ["type"] = "select",
                                            ["id"] = "trigger_mode",
                                            ["col"] = 0,
                                            ["height"] = 36,
                                            ["value"] = _triggerMode,
                                            ["changeAction"] = "set_trigger_mode",
                                            ["options"] = new object[]
                                            {
                                                new { value = "toggle", label = "Toggle" },
                                                new { value = "hold", label = "Hold" }
                                            },
                                            ["tooltip"] = "Hold: active while pressed | Toggle: press once to start/stop"
                                        },
                                        new Dictionary<string, object?>
                                        {
                                            ["type"] = "input",
                                            ["id"] = "hotkey_display",
                                            ["col"] = 2,
                                            ["height"] = 36,
                                            ["readOnly"] = true,
                                            ["value"] = _isListeningHotkey ? "Press..." : _hotkeyName,
                                            ["borderColor"] = _isListeningHotkey ? "#F4F4F5" : "#3F3F46",
                                            ["color"] = _isListeningHotkey ? "#FFFFFF" : "#E4E4E7",
                                            ["align"] = "center",
                                            ["tooltip"] = "Global hotkey to trigger autoclicker"
                                        },
                                        new Dictionary<string, object?>
                                        {
                                            ["type"] = "button",
                                            ["id"] = "choose_hotkey",
                                            ["col"] = 4,
                                            ["height"] = 36,
                                            ["padding"] = new double[] { 10, 0 },
                                            ["variant"] = _isListeningHotkey ? "primary" : "secondary",
                                            ["fontSize"] = 11.5,
                                            ["text"] = _isListeningHotkey ? "..." : "Hotkey",
                                            ["clickAction"] = "choose_hotkey",
                                            ["tooltip"] = "Change trigger hotkey (keyboard or Middle/Mouse4/Mouse5)"
                                        }
                                    }
                                },
                                new Dictionary<string, object?>
                                {
                                    ["type"] = "button",
                                    ["id"] = "toggle_running",
                                    ["col"] = 2,
                                    ["width"] = 136,
                                    ["height"] = 36,
                                    ["valign"] = "bottom",
                                    ["variant"] = _isRunning ? "danger" : "primary",
                                    ["bold"] = true,
                                    ["text"] = toggleLabel,
                                    ["clickAction"] = "toggle_running",
                                    ["tooltip"] = "Start or stop autoclicker"
                                }
                            }
                        }
                    }
                }
            };

            Context.SendRenderJson(JsonSerializer.Serialize(payload, JsonOpts));
        }

        private static bool IsExtendedVirtualKey(int vk)
        {
            return vk switch
            {
                0x03 => true, // VK_CANCEL
                0x21 or 0x22 or 0x23 or 0x24 => true, // PgUp, PgDn, End, Home
                0x25 or 0x26 or 0x27 or 0x28 => true, // Arrow keys
                0x2C => true, // PrintScreen
                0x2D or 0x2E => true, // Insert, Delete
                0x5B or 0x5C or 0x5D => true, // LWin, RWin, Apps
                0x6F => true, // Numpad Divide
                0x90 => true, // NumLock
                0xA3 or 0xA5 => true, // RCtrl, RAlt
                _ => false
            };
        }

        private static string FormatVkName(int vk, bool isMouse)
        {
            if (isMouse)
            {
                return vk switch
                {
                    VK_MBUTTON => "Mouse3",
                    VK_XBUTTON1 => "Mouse4",
                    VK_XBUTTON2 => "Mouse5",
                    _ => $"Mouse{vk}"
                };
            }

            return vk switch
            {
                0x08 => "Backspace",
                0x09 => "Tab",
                0x0D => "Enter",
                0x13 => "Pause",
                0x14 => "CapsLock",
                0x1B => "Esc",
                0x20 => "Space",
                0x21 => "PgUp",
                0x22 => "PgDn",
                0x23 => "End",
                0x24 => "Home",
                0x25 => "Left",
                0x26 => "Up",
                0x27 => "Right",
                0x28 => "Down",
                0x2C => "PrtSc",
                0x2D => "Insert",
                0x2E => "Delete",
                0x5B => "LWin",
                0x5C => "RWin",
                0x5D => "Menu",
                0x6A => "Num*",
                0x6B => "Num+",
                0x6D => "Num-",
                0x6E => "Num.",
                0x6F => "Num/",
                0x90 => "NumLock",
                0x91 => "ScrollLock",
                0xA0 => "LShift",
                0xA1 => "RShift",
                0xA2 => "LCtrl",
                0xA3 => "RCtrl",
                0xA4 => "LAlt",
                0xA5 => "RAlt",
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

        private static int ReadInt(IReadOnlyDictionary<string, object?> dict, string key, int fallback)
        {
            if (!dict.TryGetValue(key, out object? raw) || raw == null) return fallback;
            if (raw is int i) return i;
            if (raw is long l) return (int)l;
            if (raw is double d) return (int)Math.Round(d);
            if (raw is JsonElement el)
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int ei)) return ei;
                if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double ed)) return (int)Math.Round(ed);
                if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int esi)) return esi;
            }
            return int.TryParse(raw.ToString(), out int parsed) ? parsed : fallback;
        }

        private static bool ReadBool(IReadOnlyDictionary<string, object?> dict, string key, bool fallback)
        {
            if (!dict.TryGetValue(key, out object? raw) || raw == null) return fallback;
            if (raw is bool b) return b;
            if (raw is JsonElement el)
            {
                if (el.ValueKind == JsonValueKind.True) return true;
                if (el.ValueKind == JsonValueKind.False) return false;
                if (el.ValueKind == JsonValueKind.String && bool.TryParse(el.GetString(), out bool esb)) return esb;
            }
            return bool.TryParse(raw.ToString(), out bool parsed) ? parsed : fallback;
        }

        private static string ReadString(IReadOnlyDictionary<string, object?> dict, string key, string fallback)
        {
            if (!dict.TryGetValue(key, out object? raw) || raw == null) return fallback;
            if (raw is JsonElement el)
            {
                return el.ValueKind == JsonValueKind.String ? (el.GetString() ?? fallback) : el.ToString();
            }
            return raw.ToString() ?? fallback;
        }
    }
}
