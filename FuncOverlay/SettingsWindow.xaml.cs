using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FuncOverlay.Core;
using FuncOverlay.Dialogs;

using MediaColor = System.Windows.Media.Color;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace FuncOverlay
{
    public partial class SettingsWindow : Window
    {
        private readonly PluginManager _pluginManager;
        private readonly MainWindow _mainWindow;
        private readonly DispatcherTimer _toastTimer;
        private bool _isRecordingKeybind = false;
        private bool _isInitializing = true;
        private string? _pendingDeleteFolder;

        public SettingsWindow(PluginManager pluginManager, MainWindow mainWindow)
        {
            _pluginManager = pluginManager;
            _mainWindow = mainWindow;
            InitializeComponent();

            _toastTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3)
            };
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer.Stop();
                StatusToastBorder.Visibility = Visibility.Collapsed;
            };

            // Load current General settings
            RunOnStartupCheckBox.IsChecked = AppSettingsManager.GetRunOnStartup();

            TransitionSlider.Value = _mainWindow.FadeDurationMs;
            TransitionValueText.Text = $"{_mainWindow.FadeDurationMs} ms";

            AlphaSlider.Value = Math.Round(_mainWindow.OverlayOpacity * 100);
            AlphaValueText.Text = $"{Math.Round(_mainWindow.OverlayOpacity * 100)}%";

            HotkeyTextBox.Text = _mainWindow.HotkeyDisplayString;

            SyncMonitorSettingsUI();

            _isInitializing = false;

            // Load and display installed plugins
            RefreshInstalledPluginsList();

            // Key listener for keybind recording
            this.PreviewKeyDown += SettingsWindow_PreviewKeyDown;
            this.Closing += SettingsWindow_Closing;
        }

        private void SettingsContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
            {
                SettingsContentGrid.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 15, 15);
            }
        }

        private void SettingsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            // Commit any active input focus and persist latest settings cleanly
            Keyboard.ClearFocus();
            _mainWindow?.SaveSettings();
        }

        public void RefreshFromMainWindow()
        {
            _isInitializing = true;
            RunOnStartupCheckBox.IsChecked = AppSettingsManager.GetRunOnStartup();
            TransitionSlider.Value = _mainWindow.FadeDurationMs;
            TransitionValueText.Text = $"{_mainWindow.FadeDurationMs} ms";
            AlphaSlider.Value = Math.Round(_mainWindow.OverlayOpacity * 100);
            AlphaValueText.Text = $"{Math.Round(_mainWindow.OverlayOpacity * 100)}%";
            HotkeyTextBox.Text = _mainWindow.HotkeyDisplayString;
            SyncMonitorSettingsUI();
            _isInitializing = false;

            RefreshInstalledPluginsList();
        }

        private void SyncMonitorSettingsUI()
        {
            string mode = AppSettingsManager.NormalizeMonitorMode(_mainWindow.MonitorMode);
            foreach (object? item in MonitorModeComboBox.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), mode, StringComparison.OrdinalIgnoreCase))
                {
                    MonitorModeComboBox.SelectedItem = cbi;
                    break;
                }
            }

            UpdateMonitorGroupsVisibility(mode);
            RefreshMonitorPriorityLists();
        }

        private void UpdateMonitorGroupsVisibility(string mode)
        {
            MultiMonitorGroupPanel.Visibility = mode == "multiple" ? Visibility.Visible : Visibility.Collapsed;
            SingleMonitorGroupPanel.Visibility = mode == "single" ? Visibility.Visible : Visibility.Collapsed;
            MouseMonitorHintPanel.Visibility = mode == "mouse" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshMonitorPriorityLists()
        {
            var connected = _mainWindow.SyncMonitorListsWithSystem(saveIfChanged: false);

            PopulateReorderableMonitorList(
                DefaultMonitorListPanel,
                _mainWindow.DefaultMonitorOrder,
                connected,
                newOrder =>
                {
                    _mainWindow.DefaultMonitorOrder = newOrder;
                    _mainWindow.SaveSettings();
                    _mainWindow.ReloadOverlayContent();
                    RefreshMonitorPriorityLists();
                    RefreshInstalledPluginsList();
                });

            PopulateReorderableMonitorList(
                SingleMonitorListPanel,
                _mainWindow.SingleMonitorOrder,
                connected,
                newOrder =>
                {
                    _mainWindow.SingleMonitorOrder = newOrder;
                    _mainWindow.SaveSettings();
                    _mainWindow.ReloadOverlayContent();
                    RefreshMonitorPriorityLists();
                });
        }

        private void MonitorModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _mainWindow == null) return;
            if (MonitorModeComboBox.SelectedItem is ComboBoxItem sel && sel.Tag is string modeTag)
            {
                string mode = AppSettingsManager.NormalizeMonitorMode(modeTag);
                _mainWindow.MonitorMode = mode;
                UpdateMonitorGroupsVisibility(mode);
                _mainWindow.SaveSettings();
                _mainWindow.ReloadOverlayContent();
                RefreshMonitorPriorityLists();
                RefreshInstalledPluginsList();
            }
        }

        private void PopulateReorderableMonitorList(
            StackPanel container,
            IEnumerable<string>? savedOrder,
            IReadOnlyList<MonitorDescriptor> connected,
            Action<List<string>> onOrderChanged)
        {
            container.Children.Clear();

            List<string> synced = MonitorManager.SyncOrder(savedOrder, connected, _mainWindow.MonitorFriendlyNames);
            if (synced.Count == 0)
            {
                container.Children.Add(new TextBlock
                {
                    Text = "No active monitors detected.",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(MediaColor.FromRgb(161, 161, 170)),
                    Margin = new Thickness(0, 2, 0, 2)
                });
                return;
            }

            var connectedMap = connected.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

            for (int idx = 0; idx < synced.Count; idx++)
            {
                int currentIndex = idx;
                string monitorId = synced[idx];
                bool isConnected = connectedMap.TryGetValue(monitorId, out MonitorDescriptor? desc);

                string label = isConnected && desc != null
                    ? desc.DisplayLabel
                    : (_mainWindow.MonitorFriendlyNames.TryGetValue(monitorId, out string? cachedLabel) && !string.IsNullOrWhiteSpace(cachedLabel)
                        ? cachedLabel
                        : monitorId);

                Border rowBorder = new Border
                {
                    Background = new SolidColorBrush(MediaColor.FromRgb(9, 9, 11)),
                    BorderBrush = new SolidColorBrush(MediaColor.FromRgb(39, 39, 42)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, idx == synced.Count - 1 ? 0 : 6)
                };

                Grid rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock rankText = new TextBlock
                {
                    Text = $"{idx + 1}.",
                    FontFamily = new MediaFontFamily("Consolas"),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(MediaColor.FromRgb(161, 161, 170)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };

                Ellipse statusDot = new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Fill = isConnected
                        ? MediaBrushes.White
                        : new SolidColorBrush(MediaColor.FromRgb(82, 82, 91)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };

                StackPanel labelCol = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                labelCol.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    FontWeight = isConnected ? FontWeights.Medium : FontWeights.Normal,
                    Foreground = isConnected
                        ? MediaBrushes.White
                        : new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (!isConnected)
                {
                    labelCol.Children.Add(new TextBlock
                    {
                        Text = "Disconnected (position saved for auto-restore)",
                        FontSize = 9.5,
                        Foreground = new SolidColorBrush(MediaColor.FromRgb(82, 82, 91)),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }

                StackPanel actionsPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };

                Button upBtn = CreateMiniReorderButton("M3,9 L7,5 L11,9", "Move up (higher priority)", currentIndex > 0);
                upBtn.Margin = new Thickness(0, 0, 4, 0);
                upBtn.Click += (s, e) =>
                {
                    if (currentIndex <= 0) return;
                    var reordered = new List<string>(synced);
                    (reordered[currentIndex - 1], reordered[currentIndex]) = (reordered[currentIndex], reordered[currentIndex - 1]);
                    onOrderChanged(reordered);
                };

                Button downBtn = CreateMiniReorderButton("M3,5 L7,9 L11,5", "Move down (lower priority)", currentIndex < synced.Count - 1);
                downBtn.Click += (s, e) =>
                {
                    if (currentIndex >= synced.Count - 1) return;
                    var reordered = new List<string>(synced);
                    (reordered[currentIndex + 1], reordered[currentIndex]) = (reordered[currentIndex], reordered[currentIndex + 1]);
                    onOrderChanged(reordered);
                };

                actionsPanel.Children.Add(upBtn);
                actionsPanel.Children.Add(downBtn);

                if (!isConnected)
                {
                    Button removeBtn = CreateMiniReorderButton("M4,4 L10,10 M10,4 L4,10", "Remove disconnected monitor from list", true);
                    removeBtn.Margin = new Thickness(4, 0, 0, 0);
                    removeBtn.Click += (s, e) =>
                    {
                        var reordered = new List<string>(synced);
                        reordered.RemoveAt(currentIndex);
                        onOrderChanged(reordered);
                    };
                    actionsPanel.Children.Add(removeBtn);
                }

                Grid.SetColumn(rankText, 0);
                Grid.SetColumn(statusDot, 1);
                Grid.SetColumn(labelCol, 2);
                Grid.SetColumn(actionsPanel, 3);

                rowGrid.Children.Add(rankText);
                rowGrid.Children.Add(statusDot);
                rowGrid.Children.Add(labelCol);
                rowGrid.Children.Add(actionsPanel);

                rowBorder.Child = rowGrid;
                container.Children.Add(rowBorder);
            }
        }

        private Button CreateMiniReorderButton(string pathData, string tooltip, bool isEnabled)
        {
            Button btn = new Button
            {
                Width = 24,
                Height = 24,
                IsEnabled = isEnabled,
                Style = (Style)FindResource("WindowControlButtonStyle"),
                Background = new SolidColorBrush(MediaColor.FromRgb(24, 24, 27)),
                Opacity = isEnabled ? 1.0 : 0.35,
                ToolTip = tooltip,
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(pathData),
                    Stroke = isEnabled
                        ? MediaBrushes.White
                        : new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                    StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = 14,
                    Height = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            return btn;
        }

        private static UIElement CreateCollapseArrowGlyph(bool isMinimized)
        {
            // ">" when minimized, "^" when maximized
            string pathData = isMinimized ? "M4,2 L8,6 L4,10" : "M2,8 L6,4 L10,8";
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = new SolidColorBrush(MediaColor.FromRgb(212, 212, 216)),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 12,
                Height = 12,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private void ShowToast(string message)
        {
            StatusToastText.Text = message;
            StatusToastBorder.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && !IsInsideButton(e.OriginalSource as DependencyObject))
            {
                this.DragMove();
            }
        }

        private static bool IsInsideButton(DependencyObject? dep)
        {
            while (dep != null)
            {
                if (dep is System.Windows.Controls.Button) return true;
                dep = VisualTreeHelper.GetParent(dep);
            }
            return false;
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void ResizeLeft_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (this.WindowState != WindowState.Normal) return;
            double curW = double.IsNaN(this.Width) ? this.ActualWidth : this.Width;
            double newWidth = Math.Max(this.MinWidth, curW - e.HorizontalChange);
            double delta = curW - newWidth;
            this.Left += delta;
            this.Width = newWidth;
        }

        private void ResizeRight_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (this.WindowState != WindowState.Normal) return;
            double curW = double.IsNaN(this.Width) ? this.ActualWidth : this.Width;
            this.Width = Math.Max(this.MinWidth, curW + e.HorizontalChange);
        }

        private void ResizeTop_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (this.WindowState != WindowState.Normal) return;
            double curH = double.IsNaN(this.Height) ? this.ActualHeight : this.Height;
            double newHeight = Math.Max(this.MinHeight, curH - e.VerticalChange);
            double delta = curH - newHeight;
            this.Top += delta;
            this.Height = newHeight;
        }

        private void ResizeBottom_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (this.WindowState != WindowState.Normal) return;
            double curH = double.IsNaN(this.Height) ? this.ActualHeight : this.Height;
            this.Height = Math.Max(this.MinHeight, curH + e.VerticalChange);
        }

        private void ResizeTopLeft_DragDelta(object sender, DragDeltaEventArgs e)
        {
            ResizeTop_DragDelta(sender, e);
            ResizeLeft_DragDelta(sender, e);
        }

        private void ResizeTopRight_DragDelta(object sender, DragDeltaEventArgs e)
        {
            ResizeTop_DragDelta(sender, e);
            ResizeRight_DragDelta(sender, e);
        }

        private void ResizeBottomLeft_DragDelta(object sender, DragDeltaEventArgs e)
        {
            ResizeBottom_DragDelta(sender, e);
            ResizeLeft_DragDelta(sender, e);
        }

        private void ResizeBottomRight_DragDelta(object sender, DragDeltaEventArgs e)
        {
            ResizeBottom_DragDelta(sender, e);
            ResizeRight_DragDelta(sender, e);
        }

        private void RunOnStartupCheckBox_Click(object sender, RoutedEventArgs e)
        {
            bool enable = RunOnStartupCheckBox.IsChecked == true;
            bool ok = AppSettingsManager.SetRunOnStartup(enable);
            if (!ok)
            {
                RunOnStartupCheckBox.IsChecked = !enable;
                ShowToast("Failed to update Windows startup setting.");
            }
            else
            {
                ShowToast(enable ? "Run on startup enabled." : "Run on startup disabled.");
            }
        }

        private void TransitionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TransitionValueText == null) return;
            int ms = (int)Math.Round(e.NewValue);
            TransitionValueText.Text = $"{ms} ms";
            if (_mainWindow != null && !_isInitializing)
            {
                _mainWindow.FadeDurationMs = ms;
                _mainWindow.SaveSettings();
            }
        }

        private void AlphaSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (AlphaValueText == null) return;
            int pct = (int)Math.Round(e.NewValue);
            AlphaValueText.Text = $"{pct}%";
            if (_mainWindow != null && !_isInitializing)
            {
                _mainWindow.OverlayOpacity = pct / 100.0;
                _mainWindow.RefreshBackdropTint();
                _mainWindow.SaveSettings();
            }
        }

        private void Slider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_mainWindow != null && !_isInitializing)
            {
                _mainWindow.SaveSettings();
            }
        }

        private void ChangeKeybindButton_Click(object sender, RoutedEventArgs e)
        {
            _isRecordingKeybind = true;
            KeybindRecordingHint.Visibility = Visibility.Visible;
            ChangeKeybindButton.Content = "Listening...";
            HotkeyTextBox.Focus();
        }

        private void ResetKeybindButton_Click(object sender, RoutedEventArgs e)
        {
            _isRecordingKeybind = false;
            KeybindRecordingHint.Visibility = Visibility.Collapsed;
            ChangeKeybindButton.Content = "Change Keybind";
            HotkeyTextBox.Text = "Alt + Space";
            _mainWindow.UpdateHotkey("Alt + Space", ModifierKeys.Alt, Key.Space);
            ShowToast("Hotkey reset to Alt + Space.");
        }

        private void SettingsWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_isRecordingKeybind) return;

            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                _isRecordingKeybind = false;
                KeybindRecordingHint.Visibility = Visibility.Collapsed;
                ChangeKeybindButton.Content = "Change Keybind";
                return;
            }

            ModifierKeys modifiers = Keyboard.Modifiers;
            Key key = (e.Key == Key.System ? e.SystemKey : e.Key);

            // Skip bare modifier key presses
            if (key == Key.LeftCtrl || key == Key.RightCtrl ||
                key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift ||
                key == Key.LWin || key == Key.RWin)
            {
                return;
            }

            string modStr = "";
            if (modifiers.HasFlag(ModifierKeys.Control)) modStr += "Ctrl + ";
            if (modifiers.HasFlag(ModifierKeys.Alt)) modStr += "Alt + ";
            if (modifiers.HasFlag(ModifierKeys.Shift)) modStr += "Shift + ";

            string keyName = key.ToString();
            if (key == Key.Space) keyName = "Space";
            if (key == Key.Return) keyName = "Enter";

            string finalCombo = modStr + keyName;
            HotkeyTextBox.Text = finalCombo;

            _isRecordingKeybind = false;
            KeybindRecordingHint.Visibility = Visibility.Collapsed;
            ChangeKeybindButton.Content = "Change Keybind";

            _mainWindow.UpdateHotkey(finalCombo, modifiers, key);
            ShowToast($"Hotkey set to {finalCombo}.");
        }

        private void OpenPluginsFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!Directory.Exists(_pluginManager.PluginsDirectory))
            {
                Directory.CreateDirectory(_pluginManager.PluginsDirectory);
            }
            Process.Start("explorer.exe", _pluginManager.PluginsDirectory);
        }

        private void RestartFuncOverlay_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.ReloadOverlayContent(fullPluginRestart: true);
            RefreshInstalledPluginsList();
            ShowToast("FuncOverlay plugins reloaded successfully.");
        }

        private void InstallPlugin_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Plugin (.zip or metadata.json)",
                Filter = "Plugin Packages (*.zip;metadata.json)|*.zip;metadata.json|ZIP Archives (*.zip)|*.zip|Plugin Metadata (metadata.json)|metadata.json|All Files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog(this) == true && !string.IsNullOrEmpty(dialog.FileName))
            {
                bool success = _pluginManager.InstallFromPath(dialog.FileName);
                if (success)
                {
                    _mainWindow.ReloadOverlayContent();
                    RefreshInstalledPluginsList();
                    ShowToast("Plugin installed into plugins directory.");
                }
                else
                {
                    ShowToast("Failed to install selected plugin.");
                }
            }
        }

        private void ConfirmCancel_Click(object sender, RoutedEventArgs e)
        {
            _pendingDeleteFolder = null;
            ConfirmDialogOverlay.Visibility = Visibility.Collapsed;
        }

        private void ConfirmAccept_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_pendingDeleteFolder))
            {
                _pluginManager.DeletePlugin(_pendingDeleteFolder);
                _mainWindow.ReloadOverlayContent();
                RefreshInstalledPluginsList();
                ShowToast("Plugin deleted.");
            }
            _pendingDeleteFolder = null;
            ConfirmDialogOverlay.Visibility = Visibility.Collapsed;
        }

        private void RefreshInstalledPluginsList()
        {
            InstalledPluginsPanel.Children.Clear();

            if (_pluginManager.LoadedPluginFolders.Count == 0)
            {
                NoPluginsText.Visibility = Visibility.Visible;
                InstalledPluginsPanel.Children.Add(NoPluginsText);
                return;
            }

            NoPluginsText.Visibility = Visibility.Collapsed;

            foreach (var plugin in _pluginManager.LoadedPluginFolders)
            {
                Border card = CreatePluginCard(plugin);
                InstalledPluginsPanel.Children.Add(card);
            }
        }

        private Border CreatePluginCard(PluginFolderItem plugin)
        {
            Border border = new Border
            {
                Background = new SolidColorBrush(MediaColor.FromRgb(15, 15, 18)),
                BorderBrush = new SolidColorBrush(MediaColor.FromRgb(39, 39, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = plugin.Metadata.minimized ? new Thickness(14, 10, 14, 10) : new Thickness(16),
                Margin = new Thickness(0, 0, 0, 12)
            };

            border.Child = BuildPluginCardContent(plugin, border);
            return border;
        }

        private UIElement BuildPluginCardContent(PluginFolderItem plugin, Border cardBorder)
        {
            bool isMinimized = plugin.Metadata.minimized;
            cardBorder.Padding = isMinimized ? new Thickness(14, 10, 14, 10) : new Thickness(16);

            Button minimizeBtn = new Button
            {
                Width = 24,
                Height = 24,
                Style = (Style)FindResource("WindowControlButtonStyle"),
                Background = new SolidColorBrush(MediaColor.FromRgb(24, 24, 27)),
                ToolTip = isMinimized ? "Expand plugin details" : "Minimize plugin details",
                Content = CreateCollapseArrowGlyph(isMinimized),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = isMinimized ? VerticalAlignment.Center : VerticalAlignment.Top
            };
            minimizeBtn.Click += (s, e) =>
            {
                bool nextMinimized = !plugin.Metadata.minimized;
                plugin.Metadata.minimized = nextMinimized;
                _pluginManager.SetPluginMinimized(plugin.FolderName, nextMinimized);
                cardBorder.Child = BuildPluginCardContent(plugin, cardBorder);
            };

            if (isMinimized)
            {
                // Minimized Single-Row Layout: [>] [Name] [Trimmed Description] [Enabled Switch]
                Grid minRow = new Grid();
                minRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // > arrow
                minRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Name
                minRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Description (trimmed to fit row)
                minRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Switch

                Grid.SetColumn(minimizeBtn, 0);
                minRow.Children.Add(minimizeBtn);

                TextBlock minName = new TextBlock
                {
                    Text = plugin.Metadata.name,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13,
                    Foreground = MediaBrushes.White,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 175
                };
                Grid.SetColumn(minName, 1);
                minRow.Children.Add(minName);

                TextBlock minDesc = new TextBlock
                {
                    Text = plugin.Metadata.description,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(MediaColor.FromRgb(161, 161, 170)),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(12, 0, 12, 0)
                };
                Grid.SetColumn(minDesc, 2);
                minRow.Children.Add(minDesc);

                StackPanel minToggleRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                TextBlock minStateText = new TextBlock
                {
                    Text = plugin.Metadata.enabled ? "Enabled" : "Disabled",
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = plugin.Metadata.enabled
                        ? MediaBrushes.White
                        : new SolidColorBrush(MediaColor.FromRgb(161, 161, 170)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                CheckBox minToggle = new CheckBox
                {
                    Style = (Style)FindResource("ToggleSwitchStyle"),
                    IsChecked = plugin.Metadata.enabled,
                    VerticalAlignment = VerticalAlignment.Center
                };
                minToggle.Click += (s, e) =>
                {
                    bool isNowEnabled = minToggle.IsChecked == true;
                    plugin.Metadata.enabled = isNowEnabled;
                    minStateText.Text = isNowEnabled ? "Enabled" : "Disabled";
                    minStateText.Foreground = isNowEnabled
                        ? MediaBrushes.White
                        : new SolidColorBrush(MediaColor.FromRgb(161, 161, 170));
                    _pluginManager.SetPluginEnabled(plugin.FolderName, isNowEnabled);
                    _mainWindow.ReloadOverlayContent();
                };
                minToggleRow.Children.Add(minStateText);
                minToggleRow.Children.Add(minToggle);
                Grid.SetColumn(minToggleRow, 3);
                minRow.Children.Add(minToggleRow);

                return minRow;
            }

            StackPanel container = new StackPanel();

            // Top Row: [Arrow ^] + Name & Description on left, Enabled/Disabled slider + Buttons stacked vertically on right
            Grid topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(minimizeBtn, 0);
            topRow.Children.Add(minimizeBtn);

            // Middle: Name & Description
            StackPanel infoPanel = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            WrapPanel nameRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            TextBlock nameText = new TextBlock
            {
                Text = plugin.Metadata.name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = MediaBrushes.White,
                TextWrapping = TextWrapping.Wrap
            };
            Border langBadge = new Border
            {
                Background = new SolidColorBrush(MediaColor.FromRgb(24, 24, 27)),
                BorderBrush = new SolidColorBrush(MediaColor.FromRgb(39, 39, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock langText = new TextBlock
            {
                Text = plugin.Metadata.entryPoint,
                FontFamily = new MediaFontFamily("Consolas"),
                FontSize = 9,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(161, 161, 170))
            };
            langBadge.Child = langText;
            nameRow.Children.Add(nameText);
            nameRow.Children.Add(langBadge);

            TextBlock descText = new TextBlock
            {
                Text = plugin.Metadata.description,
                FontSize = 11,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(161, 161, 170)),
                TextWrapping = TextWrapping.Wrap
            };
            infoPanel.Children.Add(nameRow);
            infoPanel.Children.Add(descText);
            Grid.SetColumn(infoPanel, 1);
            topRow.Children.Add(infoPanel);

            // Right: Enabled / Disabled on/off slider ABOVE Open Folder & Delete Plugin buttons
            StackPanel rightControls = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            };

            // Enabled / Disabled Row (above Delete Plugin & Open Folder)
            StackPanel toggleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 8)
            };

            TextBlock stateText = new TextBlock
            {
                Text = plugin.Metadata.enabled ? "Enabled" : "Disabled",
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = plugin.Metadata.enabled
                    ? MediaBrushes.White
                    : new SolidColorBrush(MediaColor.FromRgb(161, 161, 170)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };

            CheckBox enabledToggle = new CheckBox
            {
                Style = (Style)FindResource("ToggleSwitchStyle"),
                IsChecked = plugin.Metadata.enabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            enabledToggle.Click += (s, e) =>
            {
                bool isNowEnabled = enabledToggle.IsChecked == true;
                plugin.Metadata.enabled = isNowEnabled;
                stateText.Text = isNowEnabled ? "Enabled" : "Disabled";
                stateText.Foreground = isNowEnabled
                    ? MediaBrushes.White
                    : new SolidColorBrush(MediaColor.FromRgb(161, 161, 170));
                _pluginManager.SetPluginEnabled(plugin.FolderName, isNowEnabled);
                _mainWindow.ReloadOverlayContent();
            };

            toggleRow.Children.Add(stateText);
            toggleRow.Children.Add(enabledToggle);
            rightControls.Children.Add(toggleRow);

            // Secondary Buttons Row (Black with white outline)
            StackPanel buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            Button openFolderBtn = new Button
            {
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Content = "Open Folder",
                Margin = new Thickness(0, 0, 6, 0)
            };
            openFolderBtn.Click += (s, e) =>
            {
                if (Directory.Exists(plugin.FolderPath)) Process.Start("explorer.exe", plugin.FolderPath);
            };

            Button deleteBtn = new Button
            {
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Content = "Delete Plugin"
            };
            deleteBtn.Click += (s, e) =>
            {
                _pendingDeleteFolder = plugin.FolderName;
                ConfirmDialogTitle.Text = "Delete Plugin";
                ConfirmDialogMessage.Text = $"Are you sure you want to remove '{plugin.Metadata.name}' from the plugins directory?";
                ConfirmDialogOverlay.Visibility = Visibility.Visible;
            };

            buttonPanel.Children.Add(openFolderBtn);
            buttonPanel.Children.Add(deleteBtn);
            rightControls.Children.Add(buttonPanel);

            Grid.SetColumn(rightControls, 2);
            topRow.Children.Add(rightControls);

            container.Children.Add(topRow);

            // Position, 9-Point Anchor (Screen or Other Plugin), Monitor Order & Lock Position
            container.Children.Add(CreatePositionAndAnchorBox(plugin));

            // Bottom: Plugin Settings (Defined by metadata.json: string, int, bool, select)
            if (plugin.Metadata.settingsSchema != null && plugin.Metadata.settingsSchema.Count > 0)
            {
                Border settingsBox = new Border
                {
                    Background = new SolidColorBrush(MediaColor.FromRgb(0, 0, 0)),
                    BorderBrush = new SolidColorBrush(MediaColor.FromRgb(39, 39, 42)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12),
                    Margin = new Thickness(0, 12, 0, 0)
                };

                StackPanel settingsPanel = new StackPanel();
                TextBlock settingsHeader = new TextBlock
                {
                    Text = "PLUGIN SETTINGS (metadata.json)",
                    FontSize = 10,
                    FontFamily = new MediaFontFamily("Consolas"),
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                settingsPanel.Children.Add(settingsHeader);

                foreach (var def in plugin.Metadata.settingsSchema)
                {
                    Grid settingRow = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                    settingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    settingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    StackPanel labelPanel = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
                    labelPanel.Children.Add(new TextBlock
                    {
                        Text = def.label,
                        FontSize = 12,
                        Foreground = new SolidColorBrush(MediaColor.FromRgb(228, 228, 231)),
                        TextWrapping = TextWrapping.Wrap
                    });
                    if (!string.IsNullOrEmpty(def.description))
                    {
                        labelPanel.Children.Add(new TextBlock
                        {
                            Text = def.description,
                            FontSize = 10,
                            Foreground = new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 2, 0, 0)
                        });
                    }
                    Grid.SetColumn(labelPanel, 0);
                    settingRow.Children.Add(labelPanel);

                    // Dynamic control based on def.type (bool, int, string, select)
                    if (def.type == "bool")
                    {
                        CheckBox chk = new CheckBox
                        {
                            Style = (Style)FindResource("ToggleSwitchStyle"),
                            IsChecked = ParseBoolSetting(def.value ?? def.defaultValue),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        chk.Click += (s, e) =>
                        {
                            _pluginManager.UpdatePluginSetting(plugin.FolderName, def.key, chk.IsChecked == true);
                            _mainWindow.NotifyPluginSettingsUpdated(plugin.FolderName);
                        };
                        Grid.SetColumn(chk, 1);
                        settingRow.Children.Add(chk);
                    }
                    else if (def.type == "int")
                    {
                        TextBox txt = new TextBox
                        {
                            Style = (Style)FindResource("MonochromeTextBoxStyle"),
                            Text = Convert.ToString(def.value ?? def.defaultValue ?? 0),
                            Width = 80,
                            TextAlignment = TextAlignment.Right
                        };
                        txt.TextChanged += (s, e) =>
                        {
                            if (int.TryParse(txt.Text, out int parsed))
                            {
                                _pluginManager.UpdatePluginSetting(plugin.FolderName, def.key, parsed);
                                _mainWindow.NotifyPluginSettingsUpdated(plugin.FolderName);
                            }
                        };
                        Grid.SetColumn(txt, 1);
                        settingRow.Children.Add(txt);
                    }
                    else if (def.type == "select" && def.options != null)
                    {
                        ComboBox cb = new ComboBox
                        {
                            Style = (Style)FindResource("MonochromeComboBoxStyle"),
                            ItemsSource = def.options,
                            SelectedItem = Convert.ToString(def.value ?? def.defaultValue),
                            Width = 136
                        };
                        cb.SelectionChanged += (s, e) =>
                        {
                            if (cb.SelectedItem != null)
                            {
                                _pluginManager.UpdatePluginSetting(plugin.FolderName, def.key, cb.SelectedItem.ToString()!);
                                _mainWindow.NotifyPluginSettingsUpdated(plugin.FolderName);
                            }
                        };
                        Grid.SetColumn(cb, 1);
                        settingRow.Children.Add(cb);
                    }
                    else // string default
                    {
                        TextBox txt = new TextBox
                        {
                            Style = (Style)FindResource("MonochromeTextBoxStyle"),
                            Text = Convert.ToString(def.value ?? def.defaultValue ?? ""),
                            Width = 170,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        txt.TextChanged += (s, e) =>
                        {
                            _pluginManager.UpdatePluginSetting(plugin.FolderName, def.key, txt.Text ?? "");
                            _mainWindow.NotifyPluginSettingsUpdated(plugin.FolderName);
                        };
                        Grid.SetColumn(txt, 1);
                        settingRow.Children.Add(txt);
                    }

                    settingsPanel.Children.Add(settingRow);
                }

                settingsBox.Child = settingsPanel;
                container.Children.Add(settingsBox);
            }

            return container;
        }

        private Border CreatePositionAndAnchorBox(PluginFolderItem plugin)
        {
            PluginPosition pos = plugin.Metadata.position ?? new PluginPosition();
            string currentAnchor = PluginManager.NormalizeAnchor(pos.anchor);
            string currentTarget = string.IsNullOrWhiteSpace(pos.anchorTarget) ? "screen" : pos.anchorTarget.Trim();
            string currentTargetAnchor = PluginManager.NormalizeAnchor(
                string.IsNullOrWhiteSpace(pos.targetAnchor) ? currentAnchor : pos.targetAnchor);
            int currentX = pos.x;
            int currentY = pos.y;

            Border posBox = new Border
            {
                Background = new SolidColorBrush(MediaColor.FromRgb(0, 0, 0)),
                BorderBrush = new SolidColorBrush(MediaColor.FromRgb(39, 39, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 12, 0, 0)
            };

            StackPanel posPanel = new StackPanel();
            posPanel.Children.Add(new TextBlock
            {
                Text = "POSITION & ANCHOR",
                FontSize = 10,
                FontFamily = new MediaFontFamily("Consolas"),
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            // 1. Lock Position toggle row
            Grid lockRow = new Grid { Margin = new Thickness(0, 2, 0, 10) };
            lockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel lockLabelPanel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            lockLabelPanel.Children.Add(new TextBlock
            {
                Text = "Lock Position",
                FontSize = 12,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(228, 228, 231))
            });
            lockLabelPanel.Children.Add(new TextBlock
            {
                Text = "Prevent dragging on the overlay; metadata.json, Settings, and intents still apply.",
                FontSize = 10,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(lockLabelPanel, 0);
            lockRow.Children.Add(lockLabelPanel);

            CheckBox lockToggle = new CheckBox
            {
                Style = (Style)FindResource("ToggleSwitchStyle"),
                IsChecked = plugin.Metadata.locked,
                VerticalAlignment = VerticalAlignment.Center
            };
            lockToggle.Click += (s, e) =>
            {
                bool isLocked = lockToggle.IsChecked == true;
                plugin.Metadata.locked = isLocked;
                _pluginManager.SetPluginLocked(plugin.FolderName, isLocked);
                _mainWindow.UpdatePluginLockState(plugin.Metadata.id, isLocked);
            };
            Grid.SetColumn(lockToggle, 1);
            lockRow.Children.Add(lockToggle);
            posPanel.Children.Add(lockRow);

            posPanel.Children.Add(new Border
            {
                Height = 1,
                Background = new SolidColorBrush(MediaColor.FromRgb(24, 24, 27)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            // 2. Anchor Target (Screen vs Another Plugin) & Target Corner
            Grid targetRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel targetCol = new StackPanel();
            targetCol.Children.Add(new TextBlock
            {
                Text = "Anchor To",
                FontSize = 11,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(212, 212, 216)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            ComboBox targetCombo = new ComboBox
            {
                Style = (Style)FindResource("MonochromeComboBoxStyle")
            };

            ComboBoxItem screenItem = new ComboBoxItem
            {
                Content = "Screen (Display)",
                Tag = "screen"
            };
            targetCombo.Items.Add(screenItem);
            ComboBoxItem selectedTargetItem = screenItem;

            foreach (var other in _pluginManager.LoadedPluginFolders)
            {
                if (string.Equals(other.Metadata.id, plugin.Metadata.id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var item = new ComboBoxItem
                {
                    Content = $"{other.Metadata.name} ({other.Metadata.id})",
                    Tag = other.Metadata.id
                };
                targetCombo.Items.Add(item);
                if (string.Equals(currentTarget, other.Metadata.id, StringComparison.OrdinalIgnoreCase))
                {
                    selectedTargetItem = item;
                }
            }

            if (!string.Equals(currentTarget, "screen", StringComparison.OrdinalIgnoreCase) && selectedTargetItem == screenItem)
            {
                var customItem = new ComboBoxItem
                {
                    Content = currentTarget,
                    Tag = currentTarget
                };
                targetCombo.Items.Add(customItem);
                selectedTargetItem = customItem;
            }

            targetCombo.SelectedItem = selectedTargetItem;
            targetCol.Children.Add(targetCombo);
            Grid.SetColumn(targetCol, 0);
            targetRow.Children.Add(targetCol);

            StackPanel targetCornerCol = new StackPanel
            {
                Visibility = string.Equals(currentTarget, "screen", StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Collapsed
                    : Visibility.Visible
            };
            targetCornerCol.Children.Add(new TextBlock
            {
                Text = "Target Plugin Corner",
                FontSize = 11,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(212, 212, 216)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            ComboBox targetAnchorCombo = new ComboBox
            {
                Style = (Style)FindResource("MonochromeComboBoxStyle")
            };
            ComboBoxItem? selectedCornerItem = null;
            foreach (string key in PluginManager.AnchorOptions)
            {
                var cornerItem = new ComboBoxItem
                {
                    Content = FormatAnchorLabel(key),
                    Tag = key
                };
                targetAnchorCombo.Items.Add(cornerItem);
                if (string.Equals(key, currentTargetAnchor, StringComparison.OrdinalIgnoreCase))
                {
                    selectedCornerItem = cornerItem;
                }
            }
            if (selectedCornerItem != null)
            {
                targetAnchorCombo.SelectedItem = selectedCornerItem;
            }
            targetCornerCol.Children.Add(targetAnchorCombo);
            Grid.SetColumn(targetCornerCol, 2);
            targetRow.Children.Add(targetCornerCol);
            posPanel.Children.Add(targetRow);

            // 3. 9-Point Widget Anchor Matrix + Signed X/Y Offsets
            Grid matrixAndOffsetGrid = new Grid();
            matrixAndOffsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            matrixAndOffsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            matrixAndOffsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel anchorMatrixCol = new StackPanel();
            anchorMatrixCol.Children.Add(new TextBlock
            {
                Text = "Widget Anchor (9-Point)",
                FontSize = 11,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(212, 212, 216)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            Border matrixFrame = new Border
            {
                Background = new SolidColorBrush(MediaColor.FromRgb(9, 9, 11)),
                BorderBrush = new SolidColorBrush(MediaColor.FromRgb(39, 39, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left
            };

            Grid matrixGrid = new Grid { Width = 72, Height = 72 };
            for (int i = 0; i < 3; i++)
            {
                matrixGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                matrixGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            TextBlock activeAnchorText = new TextBlock
            {
                Text = FormatAnchorLabel(currentAnchor),
                FontSize = 10,
                FontFamily = new MediaFontFamily("Consolas"),
                Foreground = new SolidColorBrush(MediaColor.FromRgb(161, 161, 170)),
                Margin = new Thickness(0, 4, 0, 0)
            };

            var anchorButtons = new System.Collections.Generic.Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);

            void RefreshAnchorMatrixVisuals()
            {
                activeAnchorText.Text = FormatAnchorLabel(currentAnchor);
                foreach (var kv in anchorButtons)
                {
                    bool isSel = string.Equals(kv.Key, currentAnchor, StringComparison.OrdinalIgnoreCase);
                    kv.Value.Background = isSel
                        ? new SolidColorBrush(MediaColor.FromRgb(255, 255, 255))
                        : new SolidColorBrush(MediaColor.FromRgb(24, 24, 27));
                    kv.Value.BorderBrush = isSel
                        ? new SolidColorBrush(MediaColor.FromRgb(255, 255, 255))
                        : new SolidColorBrush(MediaColor.FromRgb(63, 63, 70));
                }
            }

            void CommitPositionAndAnchor()
            {
                _pluginManager.UpdatePluginPosition(
                    plugin.Metadata.id,
                    currentX,
                    currentY,
                    currentAnchor,
                    currentTarget,
                    currentTargetAnchor);
                _mainWindow.RepositionAllWidgets();
            }

            for (int idx = 0; idx < PluginManager.AnchorOptions.Length; idx++)
            {
                string anchorKey = PluginManager.AnchorOptions[idx];
                int row = idx / 3;
                int col = idx % 3;

                Border pointBtn = new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = new ToolTip
                    {
                        Content = FormatAnchorLabel(anchorKey),
                        Background = new SolidColorBrush(MediaColor.FromRgb(24, 24, 27)),
                        Foreground = MediaBrushes.White,
                        BorderBrush = new SolidColorBrush(MediaColor.FromRgb(63, 63, 70))
                    }
                };
                pointBtn.MouseLeftButtonDown += (s, e) =>
                {
                    currentAnchor = anchorKey;
                    RefreshAnchorMatrixVisuals();
                    CommitPositionAndAnchor();
                    e.Handled = true;
                };
                Grid.SetRow(pointBtn, row);
                Grid.SetColumn(pointBtn, col);
                matrixGrid.Children.Add(pointBtn);
                anchorButtons[anchorKey] = pointBtn;
            }

            RefreshAnchorMatrixVisuals();
            matrixFrame.Child = matrixGrid;
            anchorMatrixCol.Children.Add(matrixFrame);
            anchorMatrixCol.Children.Add(activeAnchorText);
            Grid.SetColumn(anchorMatrixCol, 0);
            matrixAndOffsetGrid.Children.Add(anchorMatrixCol);

            // Right: Signed X / Y inputs
            StackPanel offsetsCol = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            Grid xyGrid = new Grid();
            xyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            xyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            xyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel xCol = new StackPanel();
            xCol.Children.Add(new TextBlock
            {
                Text = "Offset X (px)",
                FontSize = 11,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(212, 212, 216)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            TextBox xBox = new TextBox
            {
                Style = (Style)FindResource("MonochromeTextBoxStyle"),
                Text = currentX.ToString(),
                TextAlignment = TextAlignment.Right
            };
            xBox.TextChanged += (s, e) =>
            {
                if (int.TryParse(xBox.Text, out int parsedX))
                {
                    currentX = parsedX;
                    CommitPositionAndAnchor();
                }
            };
            xCol.Children.Add(xBox);
            Grid.SetColumn(xCol, 0);
            xyGrid.Children.Add(xCol);

            StackPanel yCol = new StackPanel();
            yCol.Children.Add(new TextBlock
            {
                Text = "Offset Y (px)",
                FontSize = 11,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(212, 212, 216)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            TextBox yBox = new TextBox
            {
                Style = (Style)FindResource("MonochromeTextBoxStyle"),
                Text = currentY.ToString(),
                TextAlignment = TextAlignment.Right
            };
            yBox.TextChanged += (s, e) =>
            {
                if (int.TryParse(yBox.Text, out int parsedY))
                {
                    currentY = parsedY;
                    CommitPositionAndAnchor();
                }
            };
            yCol.Children.Add(yBox);
            Grid.SetColumn(yCol, 2);
            xyGrid.Children.Add(yCol);

            offsetsCol.Children.Add(xyGrid);
            offsetsCol.Children.Add(new TextBlock
            {
                Text = "Moves the widget's selected anchor point from the anchor target (negative values supported).",
                FontSize = 10,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });

            Grid.SetColumn(offsetsCol, 2);
            matrixAndOffsetGrid.Children.Add(offsetsCol);
            posPanel.Children.Add(matrixAndOffsetGrid);

            targetCombo.SelectionChanged += (s, e) =>
            {
                if (targetCombo.SelectedItem is ComboBoxItem sel && sel.Tag is string tagVal)
                {
                    currentTarget = tagVal;
                    targetCornerCol.Visibility = string.Equals(currentTarget, "screen", StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                    CommitPositionAndAnchor();
                }
            };

            targetAnchorCombo.SelectionChanged += (s, e) =>
            {
                if (targetAnchorCombo.SelectedItem is ComboBoxItem sel && sel.Tag is string tagVal)
                {
                    currentTargetAnchor = tagVal;
                    CommitPositionAndAnchor();
                }
            };

            // 4. Per-plugin Monitor priority list (only visible when Multiple monitors mode is selected)
            if (string.Equals(AppSettingsManager.NormalizeMonitorMode(_mainWindow.MonitorMode), "multiple", StringComparison.OrdinalIgnoreCase))
            {
                posPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = new SolidColorBrush(MediaColor.FromRgb(24, 24, 27)),
                    Margin = new Thickness(0, 12, 0, 10)
                });

                posPanel.Children.Add(new TextBlock
                {
                    Text = "Monitor",
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(MediaColor.FromRgb(228, 228, 231)),
                    Margin = new Thickness(0, 0, 0, 2)
                });
                posPanel.Children.Add(new TextBlock
                {
                    Text = "Priority order of displays for this plugin (saved in metadata.json).",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(MediaColor.FromRgb(113, 113, 122)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8)
                });

                StackPanel pluginMonitorsList = new StackPanel();
                void RebuildPluginMonitorsList()
                {
                    var connectedNow = _mainWindow.SyncMonitorListsWithSystem(saveIfChanged: false);
                    List<string> seedOrder = (plugin.Metadata.position?.monitors != null && plugin.Metadata.position.monitors.Count > 0)
                        ? plugin.Metadata.position.monitors
                        : _mainWindow.DefaultMonitorOrder;

                    PopulateReorderableMonitorList(
                        pluginMonitorsList,
                        seedOrder,
                        connectedNow,
                        newOrder =>
                        {
                            plugin.Metadata.position ??= new PluginPosition();
                            plugin.Metadata.position.monitors = new List<string>(newOrder);
                            _pluginManager.UpdatePluginMonitors(plugin.Metadata.id, newOrder);
                            _mainWindow.ReloadOverlayContent();
                            RebuildPluginMonitorsList();
                        });
                }

                RebuildPluginMonitorsList();
                posPanel.Children.Add(pluginMonitorsList);
            }

            posBox.Child = posPanel;
            return posBox;
        }

        private static string FormatAnchorLabel(string anchor)
        {
            return PluginManager.NormalizeAnchor(anchor) switch
            {
                "top-left" => "Top Left",
                "top-center" => "Top Center",
                "top-right" => "Top Right",
                "center-left" => "Center Left",
                "center" => "Center",
                "center-right" => "Center Right",
                "bottom-left" => "Bottom Left",
                "bottom-center" => "Bottom Center",
                "bottom-right" => "Bottom Right",
                _ => "Top Left"
            };
        }

        private static bool ParseBoolSetting(object? raw)
        {
            if (raw == null) return false;
            if (raw is bool b) return b;
            if (raw is System.Text.Json.JsonElement elem)
            {
                if (elem.ValueKind == System.Text.Json.JsonValueKind.True) return true;
                if (elem.ValueKind == System.Text.Json.JsonValueKind.False) return false;
            }
            return bool.TryParse(raw.ToString(), out bool parsed) && parsed;
        }
    }
}
