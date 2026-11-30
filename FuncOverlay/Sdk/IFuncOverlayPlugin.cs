using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace FuncOverlay.Sdk
{
    public interface IFuncOverlayPlugin
    {
        void OnLoad(IOverlayContext context);
        void OnRender();
        void OnUnload();
    }

    public sealed class PluginHostEvent
    {
        public string EventName { get; set; } = string.Empty; // "overlay_opened", "overlay_closed", "settings_updated", "ui_action", "plugin_unload"
        public string? ActionId { get; set; }
        public string? Query { get; set; }
        public double? Value { get; set; }
        public IReadOnlyDictionary<string, object?>? Settings { get; set; }
    }

    public interface IFuncOverlayLifecyclePlugin : IFuncOverlayPlugin
    {
        void OnHostEvent(PluginHostEvent evt);
        object? CreateWidgetView(IOverlayContext context);
    }

    public abstract class FuncOverlayPluginBase : IFuncOverlayLifecyclePlugin
    {
        protected IOverlayContext? Context { get; private set; }

        public virtual void OnLoad(IOverlayContext context)
        {
            Context = context;
        }

        public virtual void OnRender()
        {
        }

        public virtual void OnUnload()
        {
        }

        public virtual void OnHostEvent(PluginHostEvent evt)
        {
        }

        public virtual object? CreateWidgetView(IOverlayContext context)
        {
            return null;
        }
    }

    public interface IOverlayContext
    {
        string PluginDirectory { get; }
        string PluginId { get; }
        string FolderName { get; }
        bool IsOverlayVisible { get; }
        IntPtr OverlayWindowHandle { get; }
        Dispatcher UiDispatcher { get; }

        IReadOnlyDictionary<string, object?> GetSettings();
        bool UpdateSetting(string key, object? value);
        bool UpdateSettings(IReadOnlyDictionary<string, object?> updates);
        void SendRenderJson(string renderJson);
        void InvokeIntent(string intentName, string? dataJson = null);
        void ShowToast(string message, int durationMs = 2500);
        void RequestReposition();
        void Log(string message);
    }
}
