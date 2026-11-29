using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FuncOverlay.Core;

using MediaColor = System.Windows.Media.Color;

namespace FuncOverlay
{
    /// <summary>
    /// Secondary per-monitor topmost overlay window used in "Multiple monitors" mode
    /// so every connected display is tinted cleanly and hosts any plugins assigned to that monitor.
    /// </summary>
    public sealed class MonitorOverlayWindow : Window
    {
        public MonitorDescriptor Monitor { get; private set; }
        public Grid OverlayRootGrid { get; }
        public Border BackdropTint { get; }
        public Canvas PluginsCanvas { get; }

        public event Action? BackdropClicked;
        public event Action? BackdropRightClicked;
        public event Action<MouseButtonEventArgs>? SurfacePreviewMouseDown;
        public event Action? CanvasSizeUpdated;

        public MonitorOverlayWindow(MonitorDescriptor monitor, double overlayOpacity)
        {
            Monitor = monitor;
            Title = $"FuncOverlay ({monitor.FriendlyName})";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            Topmost = true;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;

            OverlayRootGrid = new Grid
            {
                Background = new SolidColorBrush(MediaColor.FromArgb(0, 0, 0, 0)),
                Opacity = 0
            };

            BackdropTint = new Border
            {
                Background = CreateTintBrush(overlayOpacity)
            };
            BackdropTint.MouseLeftButtonDown += (s, e) =>
            {
                BackdropClicked?.Invoke();
                e.Handled = true;
            };
            BackdropTint.MouseRightButtonDown += (s, e) =>
            {
                BackdropRightClicked?.Invoke();
                e.Handled = true;
            };

            PluginsCanvas = new Canvas
            {
                Background = null
            };
            PluginsCanvas.SizeChanged += (s, e) => CanvasSizeUpdated?.Invoke();

            OverlayRootGrid.Children.Add(BackdropTint);
            OverlayRootGrid.Children.Add(PluginsCanvas);
            Content = OverlayRootGrid;

            AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((s, e) =>
            {
                SurfacePreviewMouseDown?.Invoke(e);
            }), handledEventsToo: true);
        }

        private static SolidColorBrush CreateTintBrush(double overlayOpacity)
        {
            byte alphaByte = (byte)Math.Clamp(overlayOpacity * 255, 1, 255);
            return new SolidColorBrush(MediaColor.FromArgb(alphaByte, 0, 0, 0));
        }

        public void RefreshBackdropTint(double overlayOpacity)
        {
            BackdropTint.Background = CreateTintBrush(overlayOpacity);
        }

        public void SyncBounds(MonitorDescriptor monitor, bool setTopmost = true)
        {
            Monitor = monitor;
            MonitorManager.PositionWindowToMonitor(this, monitor, setTopmost: setTopmost);
        }

        public void ShowWithFade(double overlayOpacity, int fadeDurationMs)
        {
            RefreshBackdropTint(overlayOpacity);
            if (!IsVisible)
            {
                Show();
            }
            Topmost = true;
            MonitorManager.PositionWindowToMonitor(this, Monitor, setTopmost: true);

            DoubleAnimation fade = new DoubleAnimation
            {
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(Math.Clamp(fadeDurationMs, 50, 1500)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            OverlayRootGrid.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        public void HideWithFade(int fadeDurationMs, Func<bool> isStillHiddenCheck)
        {
            DoubleAnimation fade = new DoubleAnimation
            {
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(Math.Clamp(fadeDurationMs, 50, 1500)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            fade.Completed += (s, e) =>
            {
                if (isStillHiddenCheck())
                {
                    Visibility = Visibility.Collapsed;
                }
            };
            OverlayRootGrid.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        public void HideImmediately()
        {
            OverlayRootGrid.BeginAnimation(UIElement.OpacityProperty, null);
            OverlayRootGrid.Opacity = 0;
            Topmost = false;
            Visibility = Visibility.Collapsed;
        }
    }
}
