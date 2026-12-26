using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FuncOverlay.Sdk;
using WpfBorder = System.Windows.Controls.Border;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfPoint = System.Windows.Point;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;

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

        private const uint LLKHF_INJECTED = 0x00000010;
        private const uint LLKHF_LOWER_IL_INJECTED = 0x00000002;
        private const uint LLMHF_INJECTED = 0x00000001;
        private const uint LLMHF_LOWER_IL_INJECTED = 0x00000002;

        private const int VK_MBUTTON = 0x04;
        private const int VK_XBUTTON1 = 0x05;
        private const int VK_XBUTTON2 = 0x06;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_ESCAPE = 0x1B;
        private const int VK_T = 0x54;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;
        private const int VK_PACKET = 0xE7;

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
        private const long ListenArmDelayMs = 65;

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

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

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
        private readonly object _listenLock = new object();
        private readonly HashSet<int> _preHeldVks = new HashSet<int>();
        private long _listenArmedAtTickMs;

        private volatile bool _disposing;
        private volatile bool _masterEnabled = true;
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

        // Native WPF View references (kept persistent so UI never rebuilds mid-click)
        private StackPanel? _rootView;
        private WpfBorder? _actionTypeTrigger;
        private TextBlock? _actionTypeText;
        private Popup? _actionTypePopup;
        private StackPanel? _actionTypeMenu;

        private WpfBorder? _mouseButtonTrigger;
        private TextBlock? _mouseButtonText;
        private Popup? _mouseButtonPopup;
        private StackPanel? _mouseButtonMenu;

        private Grid? _keyboardActionRow;
        private WpfBorder? _pickedKeyBox;
        private TextBlock? _pickedKeyText;
        private Popup? _pickedKeyPopup;
        private StackPanel? _pickedKeyMenu;
        private WpfBorder? _chooseActionButton;
        private TextBlock? _chooseActionButtonText;

        private WpfTextBox? _cpsInput;
        private bool _updatingCpsText;
        private TextBlock? _cpsHintText;
        private Ellipse? _statusDot;
        private TextBlock? _statusText;

        private WpfBorder? _masterSwitchTrack;
        private WpfBorder? _masterSwitchKnob;
        private TextBlock? _masterSwitchLabel;

        private WpfBorder? _triggerModeTrigger;
        private TextBlock? _triggerModeText;
        private Popup? _triggerModePopup;
        private StackPanel? _triggerModeMenu;

        private WpfBorder? _hotkeyDisplayBox;
        private TextBlock? _hotkeyDisplayText;
        private Popup? _hotkeyPopup;
        private StackPanel? _hotkeyMenu;
        private WpfBorder? _chooseHotkeyButton;
        private TextBlock? _chooseHotkeyButtonText;

        private WpfBorder? _toggleRunButton;
        private TextBlock? _toggleRunButtonText;
        private TextBlock? _footerRightHint;

        private Window? _attachedHostWindow;
        private readonly List<(WpfBorder Trigger, Popup Popup)> _allPopups = new List<(WpfBorder, Popup)>();

        private sealed record QuickKeyItem(int Vk, bool IsMouse, string Label, string Group);

        private static readonly QuickKeyItem[] QuickActionKeys =
        {
            new QuickKeyItem(0x20, false, "Space", "Common"),
            new QuickKeyItem(0x0D, false, "Enter", "Common"),
            new QuickKeyItem(0x09, false, "Tab", "Common"),
            new QuickKeyItem(0x08, false, "Backspace", "Common"),
            new QuickKeyItem(0x1B, false, "Esc", "Common"),
            new QuickKeyItem(0x14, false, "CapsLock", "Common"),
            new QuickKeyItem(0xA0, false, "LShift", "Modifiers"),
            new QuickKeyItem(0xA1, false, "RShift", "Modifiers"),
            new QuickKeyItem(0xA2, false, "LCtrl", "Modifiers"),
            new QuickKeyItem(0xA3, false, "RCtrl", "Modifiers"),
            new QuickKeyItem(0xA4, false, "LAlt", "Modifiers"),
            new QuickKeyItem(0xA5, false, "RAlt", "Modifiers"),
            new QuickKeyItem(0x5B, false, "LWin", "Modifiers"),
            new QuickKeyItem(0x5C, false, "RWin", "Modifiers"),
            new QuickKeyItem(0x2D, false, "Insert", "Nav"),
            new QuickKeyItem(0x2E, false, "Delete", "Nav"),
            new QuickKeyItem(0x24, false, "Home", "Nav"),
            new QuickKeyItem(0x23, false, "End", "Nav"),
            new QuickKeyItem(0x21, false, "PgUp", "Nav"),
            new QuickKeyItem(0x22, false, "PgDn", "Nav"),
            new QuickKeyItem(0x26, false, "Up", "Nav"),
            new QuickKeyItem(0x28, false, "Down", "Nav"),
            new QuickKeyItem(0x25, false, "Left", "Nav"),
            new QuickKeyItem(0x27, false, "Right", "Nav"),
            new QuickKeyItem(0x70, false, "F1", "Function"),
            new QuickKeyItem(0x71, false, "F2", "Function"),
            new QuickKeyItem(0x72, false, "F3", "Function"),
            new QuickKeyItem(0x73, false, "F4", "Function"),
            new QuickKeyItem(0x74, false, "F5", "Function"),
            new QuickKeyItem(0x75, false, "F6", "Function"),
            new QuickKeyItem(0x76, false, "F7", "Function"),
            new QuickKeyItem(0x77, false, "F8", "Function"),
            new QuickKeyItem(0x78, false, "F9", "Function"),
            new QuickKeyItem(0x79, false, "F10", "Function"),
            new QuickKeyItem(0x7A, false, "F11", "Function"),
            new QuickKeyItem(0x7B, false, "F12", "Function"),
            new QuickKeyItem(0x41, false, "A", "Letters"),
            new QuickKeyItem(0x42, false, "B", "Letters"),
            new QuickKeyItem(0x43, false, "C", "Letters"),
            new QuickKeyItem(0x44, false, "D", "Letters"),
            new QuickKeyItem(0x45, false, "E", "Letters"),
            new QuickKeyItem(0x46, false, "F", "Letters"),
            new QuickKeyItem(0x47, false, "G", "Letters"),
            new QuickKeyItem(0x48, false, "H", "Letters"),
            new QuickKeyItem(0x49, false, "I", "Letters"),
            new QuickKeyItem(0x4A, false, "J", "Letters"),
            new QuickKeyItem(0x4B, false, "K", "Letters"),
            new QuickKeyItem(0x4C, false, "L", "Letters"),
            new QuickKeyItem(0x4D, false, "M", "Letters"),
            new QuickKeyItem(0x4E, false, "N", "Letters"),
            new QuickKeyItem(0x4F, false, "O", "Letters"),
            new QuickKeyItem(0x50, false, "P", "Letters"),
            new QuickKeyItem(0x51, false, "Q", "Letters"),
            new QuickKeyItem(0x52, false, "R", "Letters"),
            new QuickKeyItem(0x53, false, "S", "Letters"),
            new QuickKeyItem(0x54, false, "T", "Letters"),
            new QuickKeyItem(0x55, false, "U", "Letters"),
            new QuickKeyItem(0x56, false, "V", "Letters"),
            new QuickKeyItem(0x57, false, "W", "Letters"),
            new QuickKeyItem(0x58, false, "X", "Letters"),
            new QuickKeyItem(0x59, false, "Y", "Letters"),
            new QuickKeyItem(0x5A, false, "Z", "Letters"),
            new QuickKeyItem(0x30, false, "0", "Numbers"),
            new QuickKeyItem(0x31, false, "1", "Numbers"),
            new QuickKeyItem(0x32, false, "2", "Numbers"),
            new QuickKeyItem(0x33, false, "3", "Numbers"),
            new QuickKeyItem(0x34, false, "4", "Numbers"),
            new QuickKeyItem(0x35, false, "5", "Numbers"),
            new QuickKeyItem(0x36, false, "6", "Numbers"),
            new QuickKeyItem(0x37, false, "7", "Numbers"),
            new QuickKeyItem(0x38, false, "8", "Numbers"),
            new QuickKeyItem(0x39, false, "9", "Numbers")
        };

        private static readonly QuickKeyItem[] QuickHotkeyItems =
        {
            new QuickKeyItem(0x70, false, "F1", "Function"),
            new QuickKeyItem(0x71, false, "F2", "Function"),
            new QuickKeyItem(0x72, false, "F3", "Function"),
            new QuickKeyItem(0x73, false, "F4", "Function"),
            new QuickKeyItem(0x74, false, "F5", "Function"),
            new QuickKeyItem(0x75, false, "F6", "Function"),
            new QuickKeyItem(0x76, false, "F7", "Function"),
            new QuickKeyItem(0x77, false, "F8", "Function"),
            new QuickKeyItem(0x78, false, "F9", "Function"),
            new QuickKeyItem(0x79, false, "F10", "Function"),
            new QuickKeyItem(0x7A, false, "F11", "Function"),
            new QuickKeyItem(0x7B, false, "F12", "Function"),
            new QuickKeyItem(VK_MBUTTON, true, "Mouse3", "Mouse"),
            new QuickKeyItem(VK_XBUTTON1, true, "Mouse4", "Mouse"),
            new QuickKeyItem(VK_XBUTTON2, true, "Mouse5", "Mouse"),
            new QuickKeyItem(0x14, false, "CapsLock", "Keys"),
            new QuickKeyItem(0x2D, false, "Insert", "Keys"),
            new QuickKeyItem(0x2E, false, "Delete", "Keys"),
            new QuickKeyItem(0x24, false, "Home", "Keys"),
            new QuickKeyItem(0x23, false, "End", "Keys"),
            new QuickKeyItem(0xA1, false, "RShift", "Modifiers"),
            new QuickKeyItem(0xA3, false, "RCtrl", "Modifiers"),
            new QuickKeyItem(0xA5, false, "RAlt", "Modifiers"),
            new QuickKeyItem(0x20, false, "Space", "Keys")
        };

        public override void OnLoad(IOverlayContext context)
        {
            base.OnLoad(context);
            LoadSettingsFromMap(context.GetSettings());
            SendHostCardMetadata();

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
                SyncHooksState();
            }
            catch (Exception ex)
            {
                context.Log($"Autoclicker hook install failed: {ex.Message}");
            }
        }

        public override void OnRender()
        {
            SendHostCardMetadata();
            RefreshUiOnDispatcher();
        }

        public override object? CreateWidgetView(IOverlayContext context)
        {
            if (_rootView == null)
            {
                BuildNativeWidgetView();
            }
            else if (_rootView.Parent is WpfBorder oldBorder && !ReferenceEquals(oldBorder.Child, null))
            {
                oldBorder.Child = null;
            }

            RefreshViewControls();
            return _rootView;
        }

        public override void OnHostEvent(PluginHostEvent evt)
        {
            switch ((evt.EventName ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "overlay_opened":
                    CancelListeningInternal(refreshUi: true);
                    break;

                case "overlay_closed":
                    CancelListeningInternal(refreshUi: false);
                    CloseAllPopupsOnDispatcher();
                    break;

                case "settings_updated":
                    if (evt.Settings != null)
                    {
                        LoadSettingsFromMap(evt.Settings);
                        SyncHooksState();
                        RefreshUiOnDispatcher();
                    }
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

        private void SendHostCardMetadata()
        {
            Context?.SendRenderJson("{\"type\":\"render\",\"style\":\"gray\",\"layout\":\"ui\",\"width\":416}");
        }

        private void Cleanup()
        {
            if (_disposing) return;
            _disposing = true;
            _isRunning = false;
            _isListeningActionKey = false;
            _isListeningHotkey = false;
            _startSignal.Set();

            CloseAllPopupsOnDispatcher();
            DetachHostWindowHandlers();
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
            _masterEnabled = ReadBool(settings, "armed", true);
            if (!_masterEnabled && _isRunning)
            {
                _isRunning = false;
                _hotkeyPhysicallyDown = false;
                _startSignal.Reset();
            }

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

        private void BuildNativeWidgetView()
        {
            _allPopups.Clear();

            var root = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Focusable = true
            };
            root.Loaded += OnRootLoaded;
            root.Unloaded += OnRootUnloaded;
            root.PreviewKeyDown += OnViewPreviewKeyDown;

            // Master On/Off Switch Header Row
            var masterBar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            masterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            masterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var masterTitle = new TextBlock
            {
                Text = "AUTOCLICKER",
                FontFamily = new WpfFontFamily("Consolas"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromRgb(161, 161, 170),
                VerticalAlignment = WpfVerticalAlignment.Center
            };
            Grid.SetColumn(masterTitle, 0);
            masterBar.Children.Add(masterTitle);

            var switchContainer = CreateMasterSwitchControl(out _masterSwitchTrack, out _masterSwitchKnob, out _masterSwitchLabel);
            Grid.SetColumn(switchContainer, 1);
            masterBar.Children.Add(switchContainer);
            root.Children.Add(masterBar);

            // Top Row: ACTION section (Left) + CPS & Status section (Right)
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });

            var actionCol = new StackPanel { Orientation = Orientation.Vertical };
            actionCol.Children.Add(MakeSectionLabel("ACTION", new Thickness(0, 0, 0, 6)));

            // Action type dropdown
            (_actionTypeTrigger, _actionTypeText, _actionTypePopup, _actionTypeMenu) = CreateSelectControl(
                height: 30,
                tooltip: "Choose whether autoclicker clicks mouse or presses a keyboard key");
            _actionTypeTrigger.Margin = new Thickness(0, 0, 0, 6);
            actionCol.Children.Add(_actionTypeTrigger);

            // Mouse button dropdown (visible when actionType == "mouse")
            (_mouseButtonTrigger, _mouseButtonText, _mouseButtonPopup, _mouseButtonMenu) = CreateSelectControl(
                height: 30,
                tooltip: "Choose mouse button to click");
            actionCol.Children.Add(_mouseButtonTrigger);

            // Keyboard key display (click to pick from list) + Choose Button (click to press any key)
            _keyboardActionRow = new Grid();
            _keyboardActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _keyboardActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            _keyboardActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            (_pickedKeyBox, _pickedKeyText, _pickedKeyPopup, _pickedKeyMenu) = CreateKeyPickerBox(
                height: 30,
                tooltip: "Click to pick a key from list (or use Choose Button to press any key)");
            Grid.SetColumn(_pickedKeyBox, 0);
            _keyboardActionRow.Children.Add(_pickedKeyBox);

            (_chooseActionButton, _chooseActionButtonText) = CreateActionButton(
                height: 30,
                padding: new Thickness(10, 0, 10, 0),
                fontSize: 11.5,
                bold: false,
                useMouseUp: true,
                tooltip: "Click and press any key (LShift, RShift, LAlt, RAlt, LCtrl, RCtrl, etc.). Press Esc to cancel.",
                onClick: ToggleActionKeyListening);
            Grid.SetColumn(_chooseActionButton, 2);
            _keyboardActionRow.Children.Add(_chooseActionButton);

            actionCol.Children.Add(_keyboardActionRow);
            Grid.SetColumn(actionCol, 0);
            topGrid.Children.Add(actionCol);

            // Right-Top CPS & Status column
            var cpsCol = new StackPanel { Orientation = Orientation.Vertical };
            cpsCol.Children.Add(MakeSectionLabel("CPS", new Thickness(0, 0, 0, 6)));

            _cpsInput = CreateCpsInputBox();
            // Wrap textbox inside styled Border
            var cpsBoxBorder = WrapCpsInputBorder(_cpsInput);
            cpsBoxBorder.Margin = new Thickness(0, 0, 0, 6);
            cpsCol.Children.Add(cpsBoxBorder);

            var statusBadge = CreateStatusBadge(out _statusDot, out _statusText);
            cpsCol.Children.Add(statusBadge);

            Grid.SetColumn(cpsCol, 2);
            topGrid.Children.Add(cpsCol);

            root.Children.Add(topGrid);

            _cpsHintText = new TextBlock
            {
                Text = "Note: 200+ CPS can make PC lag and work poorly",
                FontFamily = new WpfFontFamily("Segoe UI"),
                FontSize = 10,
                Foreground = BrushFromRgb(113, 113, 122),
                HorizontalAlignment = WpfHorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0)
            };
            root.Children.Add(_cpsHintText);

            // Divider
            root.Children.Add(new WpfBorder
            {
                Height = 1,
                Background = BrushFromRgb(45, 45, 50),
                Margin = new Thickness(0, 8, 0, 10),
                SnapsToDevicePixels = true
            });

            // Bottom Row: Trigger Mode + Hotkey (Left) + Fixed-size Start/Stop Button (Right)
            var bottomGrid = new Grid();
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });

            var leftBottomGrid = new Grid { VerticalAlignment = WpfVerticalAlignment.Bottom };
            leftBottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            leftBottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            leftBottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            leftBottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            leftBottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            (_triggerModeTrigger, _triggerModeText, _triggerModePopup, _triggerModeMenu) = CreateSelectControl(
                height: 36,
                tooltip: "Hold: active while pressed | Toggle: press once to start/stop");
            Grid.SetColumn(_triggerModeTrigger, 0);
            leftBottomGrid.Children.Add(_triggerModeTrigger);

            (_hotkeyDisplayBox, _hotkeyDisplayText, _hotkeyPopup, _hotkeyMenu) = CreateKeyPickerBox(
                height: 36,
                tooltip: "Trigger hotkey (click to pick from list, or press Hotkey button)");
            Grid.SetColumn(_hotkeyDisplayBox, 2);
            leftBottomGrid.Children.Add(_hotkeyDisplayBox);

            (_chooseHotkeyButton, _chooseHotkeyButtonText) = CreateActionButton(
                height: 36,
                padding: new Thickness(10, 0, 10, 0),
                fontSize: 11.5,
                bold: false,
                useMouseUp: true,
                tooltip: "Click and press any key or Middle / Mouse4 / Mouse5. Press Esc to cancel.",
                onClick: ToggleHotkeyListening);
            Grid.SetColumn(_chooseHotkeyButton, 4);
            leftBottomGrid.Children.Add(_chooseHotkeyButton);

            Grid.SetColumn(leftBottomGrid, 0);
            bottomGrid.Children.Add(leftBottomGrid);

            (_toggleRunButton, _toggleRunButtonText) = CreateActionButton(
                height: 36,
                padding: new Thickness(10, 0, 10, 0),
                fontSize: 12,
                bold: true,
                useMouseUp: false,
                tooltip: "Start or stop autoclicker",
                onClick: () =>
                {
                    if (!_masterEnabled) return;
                    CancelListeningInternal(refreshUi: false);
                    SetRunning(!_isRunning);
                });
            _toggleRunButton.Width = 136;
            _toggleRunButton.HorizontalAlignment = WpfHorizontalAlignment.Stretch;
            _toggleRunButton.VerticalAlignment = WpfVerticalAlignment.Bottom;
            Grid.SetColumn(_toggleRunButton, 2);
            bottomGrid.Children.Add(_toggleRunButton);

            root.Children.Add(bottomGrid);

            // Compact footer showing global emergency stop shortcut
            var footerGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var emergencyHint = new TextBlock
            {
                Text = "Emergency stop: Alt+Ctrl+Shift+T",
                FontFamily = new WpfFontFamily("Consolas"),
                FontSize = 10,
                Foreground = BrushFromRgb(113, 113, 122),
                VerticalAlignment = WpfVerticalAlignment.Center
            };
            Grid.SetColumn(emergencyHint, 0);
            footerGrid.Children.Add(emergencyHint);

            _footerRightHint = new TextBlock
            {
                Text = "",
                FontFamily = new WpfFontFamily("Consolas"),
                FontSize = 10,
                Foreground = BrushFromRgb(161, 161, 170),
                VerticalAlignment = WpfVerticalAlignment.Center
            };
            Grid.SetColumn(_footerRightHint, 1);
            footerGrid.Children.Add(_footerRightHint);

            root.Children.Add(footerGrid);

            _rootView = root;
        }

        private void OnRootLoaded(object sender, RoutedEventArgs e)
        {
            AttachHostWindowHandlers();
            RefreshViewControls();
        }

        private void OnRootUnloaded(object sender, RoutedEventArgs e)
        {
            CloseAllPopups();
            DetachHostWindowHandlers();
        }

        private void AttachHostWindowHandlers()
        {
            if (_rootView == null) return;
            Window? win = Window.GetWindow(_rootView);
            if (win == null || ReferenceEquals(win, _attachedHostWindow)) return;

            DetachHostWindowHandlers();
            _attachedHostWindow = win;
            _attachedHostWindow.PreviewMouseDown += OnHostWindowPreviewMouseDown;
            _attachedHostWindow.Deactivated += OnHostWindowDeactivated;
        }

        private void DetachHostWindowHandlers()
        {
            if (_attachedHostWindow != null)
            {
                try
                {
                    _attachedHostWindow.PreviewMouseDown -= OnHostWindowPreviewMouseDown;
                    _attachedHostWindow.Deactivated -= OnHostWindowDeactivated;
                }
                catch { }
                _attachedHostWindow = null;
            }
        }

        private void OnHostWindowDeactivated(object? sender, EventArgs e)
        {
            CloseAllPopups();
        }

        private void OnHostWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            var orig = e.OriginalSource as DependencyObject;
            foreach (var (trigger, popup) in _allPopups)
            {
                if (!popup.IsOpen) continue;
                if (IsDescendantOf(orig, trigger)) return;
                if (popup.Child != null && IsDescendantOf(orig, popup.Child)) return;
            }
            CloseAllPopups();
        }

        private static bool IsDescendantOf(DependencyObject? dep, DependencyObject ancestor)
        {
            while (dep != null)
            {
                if (ReferenceEquals(dep, ancestor)) return true;
                dep = dep is Visual || dep is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(dep)
                    : LogicalTreeHelper.GetParent(dep);
            }
            return false;
        }

        private void CloseAllPopups(Popup? except = null)
        {
            foreach (var (_, popup) in _allPopups)
            {
                if (!ReferenceEquals(popup, except) && popup.IsOpen)
                {
                    popup.IsOpen = false;
                }
            }
        }

        private void CloseAllPopupsOnDispatcher()
        {
            if (Context?.UiDispatcher != null)
            {
                if (Context.UiDispatcher.CheckAccess()) CloseAllPopups();
                else _ = Context.UiDispatcher.BeginInvoke(new Action(() => CloseAllPopups()));
            }
        }

        private void OnViewPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Fallback capture only if global WH_KEYBOARD_LL is unavailable
            if (_keyboardHook != IntPtr.Zero) return;
            if (!_isListeningActionKey && !_isListeningHotkey) return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk <= 0 || vk > 254) return;

            if (vk == VK_ESCAPE)
            {
                CancelListeningInternal(refreshUi: true);
                e.Handled = true;
                return;
            }

            if (_isListeningActionKey)
            {
                ApplyCapturedActionKey(vk);
                e.Handled = true;
            }
            else if (_isListeningHotkey)
            {
                ApplyCapturedHotkey(vk, isMouse: false);
                e.Handled = true;
            }
        }

        private void ToggleActionKeyListening()
        {
            CloseAllPopups();
            if (_isListeningActionKey)
            {
                CancelListeningInternal(refreshUi: true);
                return;
            }

            // Pause autoclicker if active while binding keys
            if (_isRunning)
            {
                _isRunning = false;
                _startSignal.Reset();
            }

            _isListeningHotkey = false;
            ArmListeningState();
            _isListeningActionKey = true;
            SyncHooksState();
            RefreshViewControls();
            _rootView?.Focus();
        }

        private void ToggleHotkeyListening()
        {
            CloseAllPopups();
            if (_isListeningHotkey)
            {
                CancelListeningInternal(refreshUi: true);
                return;
            }

            if (_isRunning)
            {
                _isRunning = false;
                _startSignal.Reset();
            }

            _isListeningActionKey = false;
            ArmListeningState();
            _isListeningHotkey = true;
            SyncHooksState();
            RefreshViewControls();
            _rootView?.Focus();
        }

        private void ArmListeningState()
        {
            lock (_listenLock)
            {
                _preHeldVks.Clear();
                for (int vk = 1; vk <= 254; vk++)
                {
                    if ((GetAsyncKeyState(vk) & 0x8000) != 0)
                    {
                        _preHeldVks.Add(vk);
                    }
                }
                _listenArmedAtTickMs = Environment.TickCount64 + ListenArmDelayMs;
            }
        }

        private void CancelListeningInternal(bool refreshUi)
        {
            _isListeningActionKey = false;
            _isListeningHotkey = false;
            lock (_listenLock)
            {
                _preHeldVks.Clear();
            }
            SyncHooksStateOnDispatcher();
            if (refreshUi)
            {
                RefreshUiOnDispatcher();
            }
        }

        private void ApplyCapturedActionKey(int vk)
        {
            _isListeningActionKey = false;
            lock (_listenLock)
            {
                _preHeldVks.Clear();
            }
            _keyVk = vk;
            _keyName = FormatVkName(vk, isMouse: false);
            Context?.UpdateSettings(new Dictionary<string, object?>
            {
                ["keyVk"] = _keyVk,
                ["keyName"] = _keyName
            });
            SyncHooksStateOnDispatcher();
            RefreshUiOnDispatcher();
        }

        private void ApplyCapturedHotkey(int vk, bool isMouse)
        {
            _isListeningHotkey = false;
            _hotkeyPhysicallyDown = false;
            lock (_listenLock)
            {
                _preHeldVks.Clear();
            }
            _hotkeyVk = vk;
            _hotkeyIsMouse = isMouse;
            _hotkeyName = FormatVkName(vk, isMouse);
            Context?.UpdateSettings(new Dictionary<string, object?>
            {
                ["hotkeyVk"] = _hotkeyVk,
                ["hotkeyName"] = _hotkeyName,
                ["hotkeyIsMouse"] = _hotkeyIsMouse
            });
            SyncHooksStateOnDispatcher();
            RefreshUiOnDispatcher();
        }

        private void SetRunning(bool running)
        {
            _isRunning = running;
            if (running) _startSignal.Set();
            else _startSignal.Reset();
            SyncHooksStateOnDispatcher();
            RefreshUiOnDispatcher();
        }

        private void RefreshUiOnDispatcher()
        {
            if (Context?.UiDispatcher != null && !Context.UiDispatcher.CheckAccess())
            {
                _ = Context.UiDispatcher.BeginInvoke(new Action(RefreshViewControls));
            }
            else
            {
                RefreshViewControls();
            }
        }

        private void RefreshViewControls()
        {
            if (_rootView == null) return;

            // 1. Action Type
            if (_actionTypeText != null)
            {
                _actionTypeText.Text = _actionType == "keyboard" ? "Keyboard button" : "Mouse button";
            }
            if (_actionTypeMenu != null)
            {
                PopulateMenuOptions(_actionTypeMenu, new (string Value, string Label)[]
                {
                    ("mouse", "Mouse button"),
                    ("keyboard", "Keyboard button")
                }, _actionType, selected =>
                {
                    CancelListeningInternal(refreshUi: false);
                    _actionType = selected == "keyboard" ? "keyboard" : "mouse";
                    Context?.UpdateSetting("actionType", _actionType);
                    RefreshViewControls();
                });
            }

            // 2. Mouse Button vs Keyboard Row
            if (_mouseButtonTrigger != null && _keyboardActionRow != null)
            {
                bool isKeyboard = _actionType == "keyboard";
                _mouseButtonTrigger.Visibility = isKeyboard ? Visibility.Collapsed : Visibility.Visible;
                _keyboardActionRow.Visibility = isKeyboard ? Visibility.Visible : Visibility.Collapsed;
            }

            if (_mouseButtonText != null)
            {
                _mouseButtonText.Text = _mouseButton switch
                {
                    "middle" => "Middle",
                    "right" => "Right",
                    _ => "Left"
                };
            }
            if (_mouseButtonMenu != null)
            {
                PopulateMenuOptions(_mouseButtonMenu, new (string Value, string Label)[]
                {
                    ("left", "Left"),
                    ("middle", "Middle"),
                    ("right", "Right")
                }, _mouseButton, selected =>
                {
                    _mouseButton = selected is "middle" or "right" ? selected : "left";
                    Context?.UpdateSetting("mouseButton", _mouseButton);
                    RefreshViewControls();
                });
            }

            // 3. Picked Key Field + Choose Button
            if (_pickedKeyBox != null && _pickedKeyText != null)
            {
                _pickedKeyText.Text = _isListeningActionKey ? "Press key..." : _keyName;
                _pickedKeyText.Foreground = _isListeningActionKey
                    ? BrushFromRgb(255, 255, 255)
                    : BrushFromRgb(228, 228, 231);
                _pickedKeyBox.BorderBrush = _isListeningActionKey
                    ? BrushFromRgb(244, 244, 245)
                    : BrushFromRgb(63, 63, 70);
                _pickedKeyBox.Background = _isListeningActionKey
                    ? BrushFromRgb(42, 42, 50)
                    : BrushFromRgb(27, 27, 32);
            }
            if (_pickedKeyMenu != null)
            {
                PopulateQuickKeyMenu(_pickedKeyMenu, QuickActionKeys, _keyVk, isMouse: false, item =>
                {
                    ApplyCapturedActionKey(item.Vk);
                });
            }
            if (_chooseActionButton != null && _chooseActionButtonText != null)
            {
                ApplyButtonStyle(_chooseActionButton, _chooseActionButtonText,
                    text: _isListeningActionKey ? "Cancel" : "Choose Button",
                    variant: _isListeningActionKey ? "primary" : "secondary");
            }

            // 4. CPS & Running Badge
            if (_cpsInput != null && !_cpsInput.IsKeyboardFocused)
            {
                string cpsStr = _cps.ToString(CultureInfo.InvariantCulture);
                if (!string.Equals(_cpsInput.Text, cpsStr, StringComparison.Ordinal))
                {
                    _updatingCpsText = true;
                    _cpsInput.Text = cpsStr;
                    _updatingCpsText = false;
                }
            }
            if (_masterSwitchTrack != null && _masterSwitchKnob != null && _masterSwitchLabel != null)
            {
                _masterSwitchTrack.Background = _masterEnabled ? BrushFromRgb(244, 244, 245) : BrushFromRgb(32, 32, 38);
                _masterSwitchTrack.BorderBrush = _masterEnabled ? BrushFromRgb(244, 244, 245) : BrushFromRgb(63, 63, 70);
                _masterSwitchKnob.Background = _masterEnabled ? BrushFromRgb(24, 24, 27) : BrushFromRgb(161, 161, 170);
                _masterSwitchKnob.HorizontalAlignment = _masterEnabled ? WpfHorizontalAlignment.Right : WpfHorizontalAlignment.Left;
                _masterSwitchLabel.Text = _masterEnabled ? "On" : "Off";
                _masterSwitchLabel.Foreground = _masterEnabled ? BrushFromRgb(244, 244, 245) : BrushFromRgb(113, 113, 122);
            }

            if (_statusDot != null && _statusText != null)
            {
                if (!_masterEnabled)
                {
                    _statusDot.Fill = BrushFromRgb(82, 82, 91);
                    _statusText.Text = "Off";
                }
                else
                {
                    _statusDot.Fill = _isRunning ? BrushFromRgb(34, 197, 94) : BrushFromRgb(113, 113, 122);
                    _statusText.Text = _isRunning ? "Running" : "Idle";
                }
            }
            RefreshCpsHint();

            // 5. Trigger Mode + Hotkey
            if (_triggerModeText != null)
            {
                _triggerModeText.Text = _triggerMode == "hold" ? "Hold" : "Toggle";
            }
            if (_triggerModeMenu != null)
            {
                PopulateMenuOptions(_triggerModeMenu, new (string Value, string Label)[]
                {
                    ("toggle", "Toggle"),
                    ("hold", "Hold")
                }, _triggerMode, selected =>
                {
                    _triggerMode = selected == "hold" ? "hold" : "toggle";
                    if (_triggerMode == "hold" && _isRunning && !_hotkeyPhysicallyDown)
                    {
                        _isRunning = false;
                        _startSignal.Reset();
                    }
                    Context?.UpdateSetting("triggerMode", _triggerMode);
                    RefreshViewControls();
                });
            }

            if (_hotkeyDisplayBox != null && _hotkeyDisplayText != null)
            {
                _hotkeyDisplayText.Text = _isListeningHotkey ? "Press..." : _hotkeyName;
                _hotkeyDisplayText.Foreground = _isListeningHotkey
                    ? BrushFromRgb(255, 255, 255)
                    : BrushFromRgb(228, 228, 231);
                _hotkeyDisplayBox.BorderBrush = _isListeningHotkey
                    ? BrushFromRgb(244, 244, 245)
                    : BrushFromRgb(63, 63, 70);
                _hotkeyDisplayBox.Background = _isListeningHotkey
                    ? BrushFromRgb(42, 42, 50)
                    : BrushFromRgb(27, 27, 32);
            }
            if (_hotkeyMenu != null)
            {
                PopulateQuickKeyMenu(_hotkeyMenu, QuickHotkeyItems, _hotkeyVk, _hotkeyIsMouse, item =>
                {
                    ApplyCapturedHotkey(item.Vk, item.IsMouse);
                });
            }
            if (_chooseHotkeyButton != null && _chooseHotkeyButtonText != null)
            {
                ApplyButtonStyle(_chooseHotkeyButton, _chooseHotkeyButtonText,
                    text: _isListeningHotkey ? "..." : "Hotkey",
                    variant: _isListeningHotkey ? "primary" : "secondary");
            }

            // 6. Start / Stop Button (fixed width 136px)
            if (_toggleRunButton != null && _toggleRunButtonText != null)
            {
                string toggleLabel = (_isRunning ? "Stop " : "Start ") + _hotkeyName;
                ApplyButtonStyle(_toggleRunButton, _toggleRunButtonText,
                    text: toggleLabel,
                    variant: !_masterEnabled ? "disabled" : (_isRunning ? "danger" : "primary"));
                _toggleRunButton.Opacity = _masterEnabled ? 1.0 : 0.45;
                _toggleRunButton.Cursor = _masterEnabled ? WpfCursors.Hand : WpfCursors.Arrow;
            }

            if (_footerRightHint != null)
            {
                _footerRightHint.Text = _isListeningActionKey || _isListeningHotkey
                    ? "Press key or Esc"
                    : string.Empty;
            }
        }

        private void PopulateMenuOptions(
            StackPanel menuPanel,
            IEnumerable<(string Value, string Label)> options,
            string currentValue,
            Action<string> onSelect)
        {
            menuPanel.Children.Clear();
            Popup? ownerPopup = FindPopupForMenu(menuPanel);

            foreach (var opt in options)
            {
                bool isSel = string.Equals(opt.Value, currentValue, StringComparison.OrdinalIgnoreCase);
                var row = new WpfBorder
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 1, 0, 1),
                    Background = isSel ? BrushFromRgb(42, 42, 50) : Brushes.Transparent,
                    Cursor = WpfCursors.Hand
                };

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var optText = new TextBlock
                {
                    Text = opt.Label,
                    FontFamily = new WpfFontFamily("Segoe UI"),
                    FontSize = 12,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = Brushes.White,
                    VerticalAlignment = WpfVerticalAlignment.Center
                };
                var check = new TextBlock
                {
                    Text = isSel ? "✓" : string.Empty,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = BrushFromRgb(228, 228, 231),
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = WpfVerticalAlignment.Center
                };

                Grid.SetColumn(optText, 0);
                Grid.SetColumn(check, 1);
                rowGrid.Children.Add(optText);
                rowGrid.Children.Add(check);
                row.Child = rowGrid;

                row.MouseEnter += (s, e) => row.Background = BrushFromRgb(52, 52, 60);
                row.MouseLeave += (s, e) => row.Background = isSel ? BrushFromRgb(42, 42, 50) : Brushes.Transparent;
                string capturedVal = opt.Value;
                row.MouseLeftButtonDown += (s, e) =>
                {
                    if (ownerPopup != null) ownerPopup.IsOpen = false;
                    onSelect(capturedVal);
                    e.Handled = true;
                };

                menuPanel.Children.Add(row);
            }
        }

        private void PopulateQuickKeyMenu(
            StackPanel menuPanel,
            QuickKeyItem[] items,
            int currentVk,
            bool isMouse,
            Action<QuickKeyItem> onSelect)
        {
            menuPanel.Children.Clear();
            Popup? ownerPopup = FindPopupForMenu(menuPanel);
            string? lastGroup = null;

            foreach (var item in items)
            {
                if (!string.Equals(item.Group, lastGroup, StringComparison.Ordinal))
                {
                    lastGroup = item.Group;
                    menuPanel.Children.Add(new TextBlock
                    {
                        Text = item.Group.ToUpperInvariant(),
                        FontFamily = new WpfFontFamily("Consolas"),
                        FontSize = 9.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = BrushFromRgb(113, 113, 122),
                        Margin = new Thickness(6, menuPanel.Children.Count == 0 ? 2 : 6, 6, 2)
                    });
                }

                bool isSel = item.IsMouse == isMouse && item.Vk == currentVk;
                var row = new WpfBorder
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 1, 0, 1),
                    Background = isSel ? BrushFromRgb(42, 42, 50) : Brushes.Transparent,
                    Cursor = WpfCursors.Hand
                };

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var optText = new TextBlock
                {
                    Text = item.Label,
                    FontFamily = new WpfFontFamily("Consolas, Segoe UI"),
                    FontSize = 11.5,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = Brushes.White,
                    VerticalAlignment = WpfVerticalAlignment.Center
                };
                var check = new TextBlock
                {
                    Text = isSel ? "✓" : string.Empty,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = BrushFromRgb(228, 228, 231),
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = WpfVerticalAlignment.Center
                };

                Grid.SetColumn(optText, 0);
                Grid.SetColumn(check, 1);
                rowGrid.Children.Add(optText);
                rowGrid.Children.Add(check);
                row.Child = rowGrid;

                row.MouseEnter += (s, e) => row.Background = BrushFromRgb(52, 52, 60);
                row.MouseLeave += (s, e) => row.Background = isSel ? BrushFromRgb(42, 42, 50) : Brushes.Transparent;
                QuickKeyItem capturedItem = item;
                row.MouseLeftButtonDown += (s, e) =>
                {
                    if (ownerPopup != null) ownerPopup.IsOpen = false;
                    onSelect(capturedItem);
                    e.Handled = true;
                };

                menuPanel.Children.Add(row);
            }
        }

        private Popup? FindPopupForMenu(StackPanel menuPanel)
        {
            if (ReferenceEquals(menuPanel, _actionTypeMenu)) return _actionTypePopup;
            if (ReferenceEquals(menuPanel, _mouseButtonMenu)) return _mouseButtonPopup;
            if (ReferenceEquals(menuPanel, _pickedKeyMenu)) return _pickedKeyPopup;
            if (ReferenceEquals(menuPanel, _triggerModeMenu)) return _triggerModePopup;
            if (ReferenceEquals(menuPanel, _hotkeyMenu)) return _hotkeyPopup;
            return null;
        }

        private (WpfBorder Trigger, TextBlock Text, Popup Popup, StackPanel Menu) CreateSelectControl(double height, string tooltip)
        {
            var idleBorder = BrushFromRgb(63, 63, 70);
            var hoverBorder = BrushFromRgb(102, 102, 114);

            var trigger = new WpfBorder
            {
                Height = height,
                Background = BrushFromRgb(34, 34, 40),
                BorderBrush = idleBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 0, 8, 0),
                Cursor = WpfCursors.Hand,
                ToolTip = CreateTooltip(tooltip)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tb = new TextBlock
            {
                FontFamily = new WpfFontFamily("Segoe UI"),
                FontSize = 12,
                Foreground = BrushFromRgb(244, 244, 245),
                VerticalAlignment = WpfVerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 6, 0)
            };

            var chevron = CreateChevronDown(BrushFromRgb(161, 161, 170));
            Grid.SetColumn(tb, 0);
            Grid.SetColumn(chevron, 1);
            grid.Children.Add(tb);
            grid.Children.Add(chevron);
            trigger.Child = grid;

            var (popup, menu, popupCard) = CreatePopupShell(trigger, maxHeight: 190);
            _allPopups.Add((trigger, popup));

            trigger.MouseEnter += (s, e) => trigger.BorderBrush = hoverBorder;
            trigger.MouseLeave += (s, e) => trigger.BorderBrush = idleBorder;
            trigger.MouseLeftButtonDown += (s, e) =>
            {
                if (popup.IsOpen)
                {
                    popup.IsOpen = false;
                }
                else
                {
                    CloseAllPopups(except: popup);
                    popupCard.MinWidth = Math.Max(trigger.ActualWidth, 120);
                    popup.IsOpen = true;
                }
                e.Handled = true;
            };

            return (trigger, tb, popup, menu);
        }

        private (WpfBorder Box, TextBlock Text, Popup Popup, StackPanel Menu) CreateKeyPickerBox(double height, string tooltip)
        {
            var box = new WpfBorder
            {
                Height = height,
                Background = BrushFromRgb(27, 27, 32),
                BorderBrush = BrushFromRgb(63, 63, 70),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 0, 7, 0),
                Cursor = WpfCursors.Hand,
                ToolTip = CreateTooltip(tooltip)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tb = new TextBlock
            {
                FontFamily = new WpfFontFamily("Consolas, Segoe UI"),
                FontSize = 11.5,
                Foreground = BrushFromRgb(228, 228, 231),
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = WpfVerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var chevron = CreateChevronDown(BrushFromRgb(113, 113, 122));
            chevron.Margin = new Thickness(4, 0, 0, 0);

            Grid.SetColumn(tb, 0);
            Grid.SetColumn(chevron, 1);
            grid.Children.Add(tb);
            grid.Children.Add(chevron);
            box.Child = grid;

            var (popup, menu, popupCard) = CreatePopupShell(box, maxHeight: 220);
            _allPopups.Add((box, popup));

            box.MouseLeftButtonDown += (s, e) =>
            {
                // If user is clicking the quick-pick box, cancel active keyboard listening first
                if (_isListeningActionKey || _isListeningHotkey)
                {
                    CancelListeningInternal(refreshUi: true);
                }

                if (popup.IsOpen)
                {
                    popup.IsOpen = false;
                }
                else
                {
                    CloseAllPopups(except: popup);
                    popupCard.MinWidth = Math.Max(box.ActualWidth, 148);
                    popup.IsOpen = true;
                }
                e.Handled = true;
            };

            return (box, tb, popup, menu);
        }

        private (Popup Popup, StackPanel Menu, WpfBorder Card) CreatePopupShell(UIElement target, double maxHeight)
        {
            var menu = new StackPanel { Orientation = Orientation.Vertical };
            var scroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = maxHeight,
                Content = menu
            };
            var popupCard = new WpfBorder
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(250, 24, 24, 29)),
                BorderBrush = BrushFromRgb(63, 63, 72),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(4),
                Child = scroller
            };
            popupCard.MouseLeftButtonDown += (s, e) => e.Handled = true;

            var popup = new Popup
            {
                Child = popupCard,
                PlacementTarget = target,
                Placement = PlacementMode.Bottom,
                VerticalOffset = 4,
                AllowsTransparency = true,
                StaysOpen = true
            };
            return (popup, menu, popupCard);
        }

        private (WpfBorder Button, TextBlock Label) CreateActionButton(
            double height,
            Thickness padding,
            double fontSize,
            bool bold,
            bool useMouseUp,
            string tooltip,
            Action onClick)
        {
            var btn = new WpfBorder
            {
                Height = height,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Padding = padding,
                Cursor = WpfCursors.Hand,
                SnapsToDevicePixels = true,
                ToolTip = CreateTooltip(tooltip)
            };

            var tb = new TextBlock
            {
                FontFamily = new WpfFontFamily("Segoe UI"),
                FontSize = fontSize,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Medium,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = WpfVerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            btn.Child = tb;

            btn.Tag = "secondary";
            bool pressedInside = false;

            btn.MouseEnter += (s, e) => btn.Background = GetButtonBrush(btn.Tag as string, "hover");
            btn.MouseLeave += (s, e) =>
            {
                if (!pressedInside)
                {
                    btn.Background = GetButtonBrush(btn.Tag as string, "idle");
                }
            };
            btn.MouseLeftButtonDown += (s, e) =>
            {
                btn.Background = GetButtonBrush(btn.Tag as string, "press");
                if (useMouseUp)
                {
                    pressedInside = true;
                    btn.CaptureMouse();
                }
                else
                {
                    onClick();
                }
                e.Handled = true;
            };
            btn.MouseLeftButtonUp += (s, e) =>
            {
                bool shouldFire = useMouseUp && pressedInside;
                pressedInside = false;
                if (btn.IsMouseCaptured) btn.ReleaseMouseCapture();
                btn.Background = btn.IsMouseOver
                    ? GetButtonBrush(btn.Tag as string, "hover")
                    : GetButtonBrush(btn.Tag as string, "idle");
                e.Handled = true;

                if (shouldFire)
                {
                    WpfPoint pos = e.GetPosition(btn);
                    if (pos.X >= 0 && pos.Y >= 0 && pos.X <= btn.ActualWidth && pos.Y <= btn.ActualHeight)
                    {
                        onClick();
                    }
                }
            };
            btn.LostMouseCapture += (s, e) =>
            {
                pressedInside = false;
                btn.Background = btn.IsMouseOver
                    ? GetButtonBrush(btn.Tag as string, "hover")
                    : GetButtonBrush(btn.Tag as string, "idle");
            };

            return (btn, tb);
        }

        private static void ApplyButtonStyle(WpfBorder btn, TextBlock tb, string text, string variant)
        {
            btn.Tag = variant;
            tb.Text = text;

            if (variant == "primary")
            {
                btn.Background = btn.IsMouseOver ? BrushFromRgb(255, 255, 255) : BrushFromRgb(244, 244, 245);
                btn.BorderBrush = BrushFromRgb(244, 244, 245);
                tb.Foreground = BrushFromRgb(24, 24, 27);
                tb.FontWeight = FontWeights.SemiBold;
            }
            else if (variant == "danger")
            {
                btn.Background = btn.IsMouseOver ? BrushFromRgb(82, 35, 42) : BrushFromRgb(63, 29, 34);
                btn.BorderBrush = BrushFromRgb(127, 29, 29);
                tb.Foreground = BrushFromRgb(254, 202, 202);
                tb.FontWeight = FontWeights.SemiBold;
            }
            else if (variant == "disabled")
            {
                btn.Background = BrushFromRgb(32, 32, 36);
                btn.BorderBrush = BrushFromRgb(52, 52, 58);
                tb.Foreground = BrushFromRgb(113, 113, 122);
                tb.FontWeight = FontWeights.Medium;
            }
            else
            {
                btn.Background = btn.IsMouseOver ? BrushFromRgb(58, 58, 66) : BrushFromRgb(42, 42, 46);
                btn.BorderBrush = BrushFromRgb(63, 63, 70);
                tb.Foreground = BrushFromRgb(244, 244, 245);
                tb.FontWeight = FontWeights.Medium;
            }
        }

        private static SolidColorBrush GetButtonBrush(string? variant, string state)
        {
            return (variant, state) switch
            {
                ("primary", "hover") => BrushFromRgb(255, 255, 255),
                ("primary", "press") => BrushFromRgb(212, 212, 216),
                ("primary", _) => BrushFromRgb(244, 244, 245),
                ("danger", "hover") => BrushFromRgb(82, 35, 42),
                ("danger", "press") => BrushFromRgb(102, 41, 50),
                ("danger", _) => BrushFromRgb(63, 29, 34),
                ("disabled", _) => BrushFromRgb(32, 32, 36),
                (_, "hover") => BrushFromRgb(58, 58, 66),
                (_, "press") => BrushFromRgb(74, 74, 84),
                _ => BrushFromRgb(42, 42, 46)
            };
        }

        private WpfTextBox CreateCpsInputBox()
        {
            var tb = new WpfTextBox
            {
                Text = _cps.ToString(CultureInfo.InvariantCulture),
                FontFamily = new WpfFontFamily("Consolas, Segoe UI"),
                FontSize = 12,
                Foreground = BrushFromRgb(244, 244, 245),
                CaretBrush = BrushFromRgb(244, 244, 245),
                SelectionBrush = BrushFromRgb(82, 82, 91),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                TextAlignment = TextAlignment.Right,
                VerticalContentAlignment = WpfVerticalAlignment.Center,
                AcceptsReturn = false,
                ToolTip = CreateTooltip("Clicks per second (1 - 100000). Note: 200+ CPS can make PC lag and work poorly.")
            };

            tb.PreviewTextInput += (s, e) =>
            {
                foreach (char ch in e.Text)
                {
                    if (!char.IsDigit(ch))
                    {
                        e.Handled = true;
                        return;
                    }
                }
            };

            DataObject.AddPastingHandler(tb, (s, e) =>
            {
                if (e.DataObject.GetDataPresent(typeof(string)))
                {
                    string pasted = (string)e.DataObject.GetData(typeof(string));
                    foreach (char ch in pasted)
                    {
                        if (!char.IsDigit(ch))
                        {
                            e.CancelCommand();
                            return;
                        }
                    }
                }
                else
                {
                    e.CancelCommand();
                }
            });

            tb.TextChanged += (s, e) =>
            {
                if (_updatingCpsText) return;
                if (int.TryParse(tb.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
                {
                    _cps = Math.Clamp(parsed, 1, 100000);
                    Context?.UpdateSetting("cps", _cps);
                    RefreshCpsHint();
                }
            };

            tb.LostKeyboardFocus += (s, e) => CommitCpsFromTextBox(tb);
            tb.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    CommitCpsFromTextBox(tb);
                    _rootView?.Focus();
                    e.Handled = true;
                }
            };

            return tb;
        }

        private void CommitCpsFromTextBox(WpfTextBox tb)
        {
            if (int.TryParse(tb.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                _cps = Math.Clamp(parsed, 1, 100000);
            }
            else
            {
                _cps = Math.Clamp(_cps, 1, 100000);
            }
            Context?.UpdateSetting("cps", _cps);

            _updatingCpsText = true;
            tb.Text = _cps.ToString(CultureInfo.InvariantCulture);
            _updatingCpsText = false;
            RefreshCpsHint();
        }

        private static WpfBorder WrapCpsInputBorder(WpfTextBox tb)
        {
            var idleBorder = BrushFromRgb(63, 63, 70);
            var focusBorder = BrushFromRgb(120, 120, 134);
            var frame = new WpfBorder
            {
                Height = 30,
                Background = BrushFromRgb(34, 34, 40),
                BorderBrush = idleBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 0, 9, 0),
                Cursor = WpfCursors.IBeam,
                Child = tb
            };

            tb.GotKeyboardFocus += (s, e) => frame.BorderBrush = focusBorder;
            tb.LostKeyboardFocus += (s, e) => frame.BorderBrush = idleBorder;
            frame.MouseLeftButtonDown += (s, e) =>
            {
                tb.Focus();
                Keyboard.Focus(tb);
                e.Handled = true;
            };
            return frame;
        }

        private static WpfBorder CreateStatusBadge(out Ellipse dot, out TextBlock text)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = WpfVerticalAlignment.Center
            };

            dot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = BrushFromRgb(113, 113, 122),
                VerticalAlignment = WpfVerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };

            text = new TextBlock
            {
                Text = "Idle",
                FontFamily = new WpfFontFamily("Consolas"),
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Foreground = BrushFromRgb(228, 228, 231),
                VerticalAlignment = WpfVerticalAlignment.Center
            };

            row.Children.Add(dot);
            row.Children.Add(text);

            return new WpfBorder
            {
                Height = 30,
                Background = BrushFromRgb(38, 38, 44),
                BorderBrush = BrushFromRgb(58, 58, 66),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Child = row
            };
        }

        private void RefreshCpsHint()
        {
            if (_cpsHintText == null) return;
            bool high = _cps >= 200;
            _cpsHintText.Text = high
                ? "Warning: 200+ CPS can make PC lag and work poorly"
                : "Note: 200+ CPS can make PC lag and work poorly";
            _cpsHintText.Foreground = high
                ? BrushFromRgb(251, 191, 36)
                : BrushFromRgb(113, 113, 122);
        }

        private StackPanel CreateMasterSwitchControl(out WpfBorder track, out WpfBorder knob, out TextBlock label)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = WpfVerticalAlignment.Center,
                Cursor = WpfCursors.Hand,
                ToolTip = CreateTooltip("Enable or disable autoclicker hotkey activation")
            };

            label = new TextBlock
            {
                Text = _masterEnabled ? "On" : "Off",
                FontFamily = new WpfFontFamily("Consolas"),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _masterEnabled ? BrushFromRgb(244, 244, 245) : BrushFromRgb(113, 113, 122),
                VerticalAlignment = WpfVerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };

            track = new WpfBorder
            {
                Width = 34,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = _masterEnabled ? BrushFromRgb(244, 244, 245) : BrushFromRgb(32, 32, 38),
                BorderBrush = _masterEnabled ? BrushFromRgb(244, 244, 245) : BrushFromRgb(63, 63, 70),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(2),
                VerticalAlignment = WpfVerticalAlignment.Center
            };

            knob = new WpfBorder
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = _masterEnabled ? BrushFromRgb(24, 24, 27) : BrushFromRgb(161, 161, 170),
                HorizontalAlignment = _masterEnabled ? WpfHorizontalAlignment.Right : WpfHorizontalAlignment.Left,
                VerticalAlignment = WpfVerticalAlignment.Center
            };
            track.Child = knob;

            row.Children.Add(label);
            row.Children.Add(track);

            row.MouseLeftButtonDown += (s, e) =>
            {
                _masterEnabled = !_masterEnabled;
                if (!_masterEnabled)
                {
                    _isRunning = false;
                    _hotkeyPhysicallyDown = false;
                    _startSignal.Reset();
                }
                Context?.UpdateSetting("armed", _masterEnabled);
                SyncHooksState();
                RefreshViewControls();
                e.Handled = true;
            };

            return row;
        }

        private static TextBlock MakeSectionLabel(string text, Thickness margin)
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = new WpfFontFamily("Consolas"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromRgb(161, 161, 170),
                Margin = margin
            };
        }

        private static FrameworkElement CreateChevronDown(Brush stroke)
        {
            var vb = new Viewbox
            {
                Width = 12,
                Height = 12,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = WpfVerticalAlignment.Center
            };
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Stroke = stroke,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Data = Geometry.Parse("M6,9 L12,15 L18,9")
            });
            vb.Child = canvas;
            return vb;
        }

        private static ToolTip CreateTooltip(string text)
        {
            return new ToolTip
            {
                Content = text,
                Background = BrushFromRgb(24, 24, 27),
                Foreground = Brushes.White,
                BorderBrush = BrushFromRgb(63, 63, 70)
            };
        }

        private static SolidColorBrush BrushFromRgb(byte r, byte g, byte b)
        {
            return new SolidColorBrush(WpfColor.FromRgb(r, g, b));
        }

        private void SyncHooksStateOnDispatcher()
        {
            if (Context?.UiDispatcher != null && !Context.UiDispatcher.CheckAccess())
            {
                _ = Context.UiDispatcher.BeginInvoke(new Action(SyncHooksState));
            }
            else
            {
                SyncHooksState();
            }
        }

        private void SyncHooksState()
        {
            void Apply()
            {
                bool needKeyboard = !_disposing && (
                    _isListeningActionKey ||
                    _isListeningHotkey ||
                    _isRunning ||
                    (_masterEnabled && !_hotkeyIsMouse));

                bool needMouse = !_disposing && (
                    _isListeningHotkey ||
                    (_masterEnabled && _hotkeyIsMouse));

                if (needKeyboard || needMouse)
                {
                    IntPtr hMod = GetModuleHandle(null);
                    if (needKeyboard && _keyboardHook == IntPtr.Zero)
                    {
                        _keyboardHookProc = KeyboardHookCallback;
                        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardHookProc, hMod, 0);
                        if (_keyboardHook == IntPtr.Zero)
                        {
                            Context?.Log($"Autoclicker keyboard hook unavailable (Win32={Marshal.GetLastWin32Error()}).");
                        }
                    }
                    if (needMouse && _mouseHook == IntPtr.Zero)
                    {
                        _mouseHookProc = MouseHookCallback;
                        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, hMod, 0);
                        if (_mouseHook == IntPtr.Zero)
                        {
                            Context?.Log($"Autoclicker mouse hook unavailable (Win32={Marshal.GetLastWin32Error()}).");
                        }
                    }
                }

                if (!needKeyboard && _keyboardHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_keyboardHook);
                    _keyboardHook = IntPtr.Zero;
                }
                if (!needMouse && _mouseHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_mouseHook);
                    _mouseHook = IntPtr.Zero;
                }
            }

            try
            {
                if (Context?.UiDispatcher != null && !Context.UiDispatcher.CheckAccess())
                {
                    _ = Context.UiDispatcher.BeginInvoke(new Action(Apply));
                }
                else
                {
                    Apply();
                }
            }
            catch { }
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

        private static bool IsKeyDownAsync(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        private static bool IsEmergencyStopCombo(int vk)
        {
            if (vk != VK_T) return false;
            bool altDown = IsKeyDownAsync(VK_MENU) || IsKeyDownAsync(VK_LMENU) || IsKeyDownAsync(VK_RMENU);
            bool ctrlDown = IsKeyDownAsync(VK_CONTROL) || IsKeyDownAsync(VK_LCONTROL) || IsKeyDownAsync(VK_RCONTROL);
            bool shiftDown = IsKeyDownAsync(VK_SHIFT) || IsKeyDownAsync(VK_LSHIFT) || IsKeyDownAsync(VK_RSHIFT);
            return altDown && ctrlDown && shiftDown;
        }

        private static bool IsValidBindableVirtualKey(int vk, uint flags)
        {
            if ((flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0) return false;
            if (vk <= 0 || vk > 254) return false;
            if (vk == VK_PACKET || vk == 0xFC || vk == 0xFF) return false;
            return true;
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

                        // Global Emergency Stop: Alt+Ctrl+Shift+T (highest priority)
                        if (isDown && IsEmergencyStopCombo(vk))
                        {
                            bool wasRunning = _isRunning;
                            _isRunning = false;
                            _hotkeyPhysicallyDown = false;
                            _isListeningActionKey = false;
                            _isListeningHotkey = false;
                            _startSignal.Reset();
                            lock (_listenLock)
                            {
                                _preHeldVks.Clear();
                            }

                            _ = Context?.UiDispatcher.BeginInvoke(new Action(() =>
                            {
                                SyncHooksState();
                                RefreshViewControls();
                                if (wasRunning)
                                {
                                    Context?.ShowToast("Autoclicker emergency stopped (Alt+Ctrl+Shift+T)", 2500);
                                }
                                else if (Context?.IsOverlayVisible == true)
                                {
                                    Context?.ShowToast("Emergency stop: Autoclicker is idle", 1600);
                                }
                            }));

                            if (wasRunning || Context?.IsOverlayVisible == true)
                            {
                                return new IntPtr(1);
                            }
                        }

                        if (_isListeningActionKey || _isListeningHotkey)
                        {
                            if (isUp)
                            {
                                lock (_listenLock)
                                {
                                    _preHeldVks.Remove(vk);
                                }
                            }
                            else if (isDown && IsValidBindableVirtualKey(vk, kb.flags))
                            {
                                bool shouldIgnore = false;
                                lock (_listenLock)
                                {
                                    if (Environment.TickCount64 < _listenArmedAtTickMs || _preHeldVks.Contains(vk))
                                    {
                                        shouldIgnore = true;
                                    }
                                }

                                if (!shouldIgnore)
                                {
                                    if (vk == VK_ESCAPE)
                                    {
                                        _isListeningActionKey = false;
                                        _isListeningHotkey = false;
                                        lock (_listenLock)
                                        {
                                            _preHeldVks.Clear();
                                        }
                                        SyncHooksStateOnDispatcher();
                                        RefreshUiOnDispatcher();
                                        return new IntPtr(1);
                                    }

                                    if (_isListeningActionKey)
                                    {
                                        _isListeningActionKey = false;
                                        _ = Context?.UiDispatcher.BeginInvoke(new Action(() => ApplyCapturedActionKey(vk)));
                                        return new IntPtr(1);
                                    }

                                    if (_isListeningHotkey)
                                    {
                                        _isListeningHotkey = false;
                                        _ = Context?.UiDispatcher.BeginInvoke(new Action(() => ApplyCapturedHotkey(vk, isMouse: false)));
                                        return new IntPtr(1);
                                    }
                                }
                            }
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
                            if (_isListeningHotkey && isDown && (ms.flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) == 0)
                            {
                                bool armed;
                                lock (_listenLock)
                                {
                                    armed = Environment.TickCount64 >= _listenArmedAtTickMs;
                                }
                                if (armed)
                                {
                                    _isListeningHotkey = false;
                                    _ = Context?.UiDispatcher.BeginInvoke(new Action(() => ApplyCapturedHotkey(mouseVk, isMouse: true)));
                                    return new IntPtr(1);
                                }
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
            if (!_masterEnabled)
            {
                _hotkeyPhysicallyDown = isDown;
                if (_isRunning)
                {
                    _isRunning = false;
                    _startSignal.Reset();
                    SyncHooksStateOnDispatcher();
                    RefreshUiOnDispatcher();
                }
                return;
            }

            if (isDown)
            {
                if (_hotkeyPhysicallyDown) return; // Ignore auto-repeat while held
                _hotkeyPhysicallyDown = true;

                bool nextRunning = _triggerMode == "hold" ? true : !_isRunning;
                _isRunning = nextRunning;
                if (nextRunning) _startSignal.Set();
                else _startSignal.Reset();
                SyncHooksStateOnDispatcher();
                RefreshUiOnDispatcher();
            }
            else if (isUp)
            {
                _hotkeyPhysicallyDown = false;
                if (_triggerMode == "hold" && _isRunning)
                {
                    _isRunning = false;
                    _startSignal.Reset();
                    SyncHooksStateOnDispatcher();
                    RefreshUiOnDispatcher();
                }
            }
        }

        private void StartWorkerThread()
        {
            if (_workerThread != null) return;
            _workerThread = new Thread(ClickLoop)
            {
                IsBackground = true,
                Name = "FuncOverlayAutoclickerWorker",
                Priority = ThreadPriority.AboveNormal
            };
            _workerThread.Start();
        }

        private void ClickLoop()
        {
            try
            {
                long freq = Stopwatch.Frequency;
                int inputStructSize = Marshal.SizeOf<INPUT>();

                while (!_disposing)
                {
                    _startSignal.Wait();
                    if (_disposing || !_isRunning) continue;

                    uint periodResult = timeBeginPeriod(1);
                    try
                    {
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
                    finally
                    {
                        if (periodResult == 0)
                        {
                            timeEndPeriod(1);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Context?.Log($"Autoclicker worker error: {ex.Message}");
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
