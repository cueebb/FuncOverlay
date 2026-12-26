using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using FuncOverlay.Sdk;

namespace FuncOverlay.Core
{
    public class PluginRenderButton
    {
        public string id { get; set; } = string.Empty;
        public string? secondaryAction { get; set; }
        public string? tooltip { get; set; }
        public string? dotColor { get; set; }
        public string? icon { get; set; }
        public List<string>? iconPaths { get; set; }
        public string? iconColor { get; set; }
        public double? iconStrokeWidth { get; set; }
        public bool blinking { get; set; }
        public bool active { get; set; }
    }

    public class PluginStatusItem
    {
        public string id { get; set; } = string.Empty;
        public string dotColor { get; set; } = "#71717A";
        public string text { get; set; } = string.Empty;
        public string? label { get; set; }
    }

    public class PluginDisplayPayload
    {
        public string primary { get; set; } = string.Empty;
        public string secondary { get; set; } = string.Empty;
        public string fractionWhole { get; set; } = string.Empty;
        public string fractionNum { get; set; } = string.Empty;
        public string fractionDen { get; set; } = string.Empty;
    }

    public class PluginKeypadButton
    {
        public string id { get; set; } = string.Empty;
        public string label { get; set; } = string.Empty;
        public string? icon { get; set; }
        public List<string>? iconPaths { get; set; }
        public string? iconColor { get; set; }
        public double? iconStrokeWidth { get; set; }
        public string variant { get; set; } = "digit"; // "digit" | "operator" | "equals"
    }

    public class PluginSearchBarPayload
    {
        public string placeholder { get; set; } = "Search...";
        public string submitAction { get; set; } = "search_text";
        public string? initialText { get; set; }
    }

    public class PluginMediaPayload
    {
        public double marqueeSpeedPxPerSec { get; set; } = 24.0;
        public bool focusAppOnSwitch { get; set; } = true;
        public bool showSourceDropdown { get; set; } = true;
    }

    public class PluginUiOption
    {
        public string value { get; set; } = string.Empty;
        public string label { get; set; } = string.Empty;
    }

    public class PluginUiNode
    {
        // Node type: "vstack" | "hstack" | "grid" | "box" | "text" | "badge" | "divider" | "spacer" | "button" | "input" | "select" | "toggle" | "keybind"
        public string type { get; set; } = "vstack";
        public string? id { get; set; }
        public string? changeAction { get; set; }
        public string? submitAction { get; set; }
        public string? clickAction { get; set; }

        // Layout
        public List<string>? columns { get; set; }
        public List<string>? rows { get; set; }
        public int? row { get; set; }
        public int? col { get; set; }
        public int? rowSpan { get; set; }
        public int? colSpan { get; set; }
        public double? spacing { get; set; }
        public double[]? padding { get; set; }
        public double[]? margin { get; set; }
        public double? width { get; set; }
        public double? height { get; set; }
        public double? minWidth { get; set; }
        public double? maxWidth { get; set; }
        public string? align { get; set; }  // "left" | "center" | "right" | "stretch"
        public string? valign { get; set; } // "top" | "center" | "bottom" | "stretch"

        // Appearance
        public string? background { get; set; }
        public string? borderColor { get; set; }
        public double? borderThickness { get; set; }
        public double? cornerRadius { get; set; }
        public string? color { get; set; }
        public double? fontSize { get; set; }
        public string? fontFamily { get; set; }
        public bool bold { get; set; }
        public bool italic { get; set; }
        public bool wrap { get; set; }
        public bool muted { get; set; }
        public double? opacity { get; set; }
        public bool disabled { get; set; }

        // Content & controls
        public string? text { get; set; }
        public string? label { get; set; }
        public string? value { get; set; }
        public string? placeholder { get; set; }
        public string? tooltip { get; set; }
        public bool readOnly { get; set; }
        public string? inputType { get; set; } // "text" | "int" | "number"
        public string? variant { get; set; }   // "primary" | "secondary" | "ghost" | "danger" | "accent"
        public bool @checked { get; set; }
        public bool listening { get; set; }
        public bool blinking { get; set; }
        public bool active { get; set; }
        public string? dotColor { get; set; }
        public string? icon { get; set; }
        public List<string>? iconPaths { get; set; }
        public string? iconColor { get; set; }
        public double? iconStrokeWidth { get; set; }
        public List<PluginUiOption>? options { get; set; }
        public List<PluginUiNode>? children { get; set; }
    }

    public class PluginRenderPayload
    {
        public string type { get; set; } = "render";
        public string style { get; set; } = "gray";
        public string? layout { get; set; }
        public double? width { get; set; }
        public PluginUiNode? ui { get; set; }
        public PluginSearchBarPayload? searchBar { get; set; }
        public PluginMediaPayload? mediaConfig { get; set; }
        public PluginDisplayPayload? display { get; set; }
        public List<List<PluginKeypadButton>>? keypad { get; set; }
        public List<PluginRenderButton> buttons { get; set; } = new List<PluginRenderButton>();
        public List<PluginStatusItem> statusItems { get; set; } = new List<PluginStatusItem>();
    }

    internal sealed class PluginAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginAssemblyLoadContext(string pluginDllPath) : base(isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(pluginDllPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string? name = assemblyName.Name;
            if (!string.IsNullOrEmpty(name))
            {
                // Always share FuncOverlay host/SDK and WPF/desktop/system assemblies with Default context
                if (string.Equals(name, "FuncOverlay", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "WindowsBase", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "PresentationCore", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "PresentationFramework", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "netstandard", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                foreach (var loaded in Default.Assemblies)
                {
                    if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                }
            }

            string? assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
            if (!string.IsNullOrEmpty(assemblyPath) && File.Exists(assemblyPath))
            {
                return LoadFromAssemblyPath(assemblyPath);
            }
            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            string? libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (!string.IsNullOrEmpty(libraryPath) && File.Exists(libraryPath))
            {
                return LoadUnmanagedDllFromPath(libraryPath);
            }
            return IntPtr.Zero;
        }
    }

    internal interface IRunningPluginHandle : IDisposable
    {
        PluginFolderItem Folder { get; }
        bool IsAlive { get; }
        void NotifyOverlayOpened();
        void NotifyOverlayClosed();
        void NotifySettingsUpdated();
        bool SendAction(string actionId, string? query, double? value);
        object? TryGetNativeView();
        void StopAndDispose();
    }

    internal sealed class RunningPluginProcess : IRunningPluginHandle
    {
        public PluginFolderItem Folder { get; }
        public Process Process { get; }
        public CancellationTokenSource Cts { get; } = new CancellationTokenSource();
        public object WriteLock { get; } = new object();

        public bool IsAlive
        {
            get
            {
                try { return !Process.HasExited; }
                catch { return false; }
            }
        }

        public RunningPluginProcess(PluginFolderItem folder, Process process)
        {
            Folder = folder;
            Process = process;
        }

        public bool WriteJsonLine(object payload)
        {
            lock (WriteLock)
            {
                try
                {
                    if (Process.HasExited) return false;
                    string json = JsonSerializer.Serialize(payload);
                    Process.StandardInput.WriteLine(json);
                    Process.StandardInput.Flush();
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PluginHost WriteJsonLine error ({Folder.FolderName}): {ex.Message}");
                    return false;
                }
            }
        }

        public void NotifyOverlayOpened()
        {
            WriteJsonLine(new
            {
                @event = "overlay_opened",
                pluginId = Folder.Metadata.id,
                folder = Folder.FolderName,
                settings = PluginManager.GetMergedSettings(Folder.Metadata)
            });
        }

        public void NotifyOverlayClosed()
        {
            WriteJsonLine(new
            {
                @event = "overlay_closed",
                pluginId = Folder.Metadata.id
            });
        }

        public void NotifySettingsUpdated()
        {
            WriteJsonLine(new
            {
                @event = "settings_updated",
                settings = PluginManager.GetMergedSettings(Folder.Metadata)
            });
        }

        public bool SendAction(string actionId, string? query, double? value)
        {
            if (!IsAlive) return false;
            var dict = new Dictionary<string, object?>
            {
                ["event"] = "ui_action",
                ["action"] = actionId
            };
            if (query != null) dict["query"] = query;
            if (value.HasValue) dict["value"] = value.Value;
            return WriteJsonLine(dict);
        }

        public object? TryGetNativeView() => null;

        public void StopAndDispose()
        {
            try
            {
                Cts.Cancel();
                WriteJsonLine(new { @event = "plugin_unload" });
                WriteJsonLine(new { @event = "overlay_closed" });

                lock (WriteLock)
                {
                    try { Process.StandardInput.Close(); } catch { }
                }

                if (!Process.HasExited && !Process.WaitForExit(140))
                {
                    Process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PluginHost Stop error ({Folder.FolderName}): {ex.Message}");
            }
            finally
            {
                try { Process.Dispose(); } catch { }
                try { Cts.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            StopAndDispose();
        }
    }

    internal sealed class RunningCSharpPlugin : IRunningPluginHandle
    {
        public PluginFolderItem Folder { get; }
        private readonly PluginAssemblyLoadContext _loadContext;
        private readonly IFuncOverlayPlugin _instance;
        private readonly IOverlayContext _context;
        private readonly Action<string> _logError;
        private bool _disposed;

        public bool IsAlive => !_disposed;

        public RunningCSharpPlugin(
            PluginFolderItem folder,
            PluginAssemblyLoadContext loadContext,
            IFuncOverlayPlugin instance,
            IOverlayContext context,
            Action<string> logError)
        {
            Folder = folder;
            _loadContext = loadContext;
            _instance = instance;
            _context = context;
            _logError = logError;
        }

        public void NotifyOverlayOpened()
        {
            try
            {
                if (_instance is IFuncOverlayLifecyclePlugin lc)
                {
                    lc.OnHostEvent(new PluginHostEvent
                    {
                        EventName = "overlay_opened",
                        Settings = PluginManager.GetMergedSettings(Folder.Metadata)
                    });
                }
                _instance.OnRender();
            }
            catch (Exception ex)
            {
                _logError($"[{Folder.FolderName}] OnOverlayOpened error: {ex.Message}");
            }
        }

        public void NotifyOverlayClosed()
        {
            try
            {
                if (_instance is IFuncOverlayLifecyclePlugin lc)
                {
                    lc.OnHostEvent(new PluginHostEvent
                    {
                        EventName = "overlay_closed",
                        Settings = PluginManager.GetMergedSettings(Folder.Metadata)
                    });
                }
            }
            catch (Exception ex)
            {
                _logError($"[{Folder.FolderName}] OnOverlayClosed error: {ex.Message}");
            }
        }

        public void NotifySettingsUpdated()
        {
            try
            {
                if (_instance is IFuncOverlayLifecyclePlugin lc)
                {
                    lc.OnHostEvent(new PluginHostEvent
                    {
                        EventName = "settings_updated",
                        Settings = PluginManager.GetMergedSettings(Folder.Metadata)
                    });
                }
            }
            catch (Exception ex)
            {
                _logError($"[{Folder.FolderName}] OnSettingsUpdated error: {ex.Message}");
            }
        }

        public bool SendAction(string actionId, string? query, double? value)
        {
            if (_disposed) return false;
            try
            {
                if (_instance is IFuncOverlayLifecyclePlugin lc)
                {
                    lc.OnHostEvent(new PluginHostEvent
                    {
                        EventName = "ui_action",
                        ActionId = actionId,
                        Query = query,
                        Value = value,
                        Settings = PluginManager.GetMergedSettings(Folder.Metadata)
                    });
                    return true;
                }
                _instance.OnRender();
                return true;
            }
            catch (Exception ex)
            {
                _logError($"[{Folder.FolderName}] ui_action('{actionId}') error: {ex.Message}");
                return false;
            }
        }

        public object? TryGetNativeView()
        {
            try
            {
                if (_instance is IFuncOverlayLifecyclePlugin lc)
                {
                    return lc.CreateWidgetView(_context);
                }
            }
            catch (Exception ex)
            {
                _logError($"[{Folder.FolderName}] CreateWidgetView error: {ex.Message}");
            }
            return null;
        }

        public void StopAndDispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_instance is IFuncOverlayLifecyclePlugin lc)
                {
                    lc.OnHostEvent(new PluginHostEvent { EventName = "plugin_unload" });
                }
            }
            catch { }

            try
            {
                _instance.OnUnload();
            }
            catch (Exception ex)
            {
                _logError($"[{Folder.FolderName}] OnUnload error: {ex.Message}");
            }

            try
            {
                _loadContext.Unload();
            }
            catch { }
        }

        public void Dispose() => StopAndDispose();
    }

    internal sealed class HostOverlayContext : IOverlayContext
    {
        private readonly PluginFolderItem _folder;
        private readonly Dispatcher _dispatcher;
        private readonly PluginIntentRouter _intentRouter;
        private readonly Func<PluginManager?> _getPluginManager;
        private readonly Func<bool> _getOverlayVisible;
        private readonly Func<IntPtr> _getOverlayHwnd;
        private readonly Action _requestReposition;
        private readonly Action _syncSettingsUi;
        private readonly Action<string, PluginRenderPayload> _emitRender;
        private readonly Action<string> _log;

        private readonly Action<string, string>? _emitStartupError;

        public string PluginDirectory => _folder.FolderPath;
        public string PluginId => _folder.Metadata.id;
        public string FolderName => _folder.FolderName;
        public bool IsOverlayVisible => _getOverlayVisible();
        public IntPtr OverlayWindowHandle => _getOverlayHwnd();
        public Dispatcher UiDispatcher => _dispatcher;

        public HostOverlayContext(
            PluginFolderItem folder,
            Dispatcher dispatcher,
            PluginIntentRouter intentRouter,
            Func<PluginManager?> getPluginManager,
            Func<bool> getOverlayVisible,
            Func<IntPtr> getOverlayHwnd,
            Action requestReposition,
            Action syncSettingsUi,
            Action<string, PluginRenderPayload> emitRender,
            Action<string> log,
            Action<string, string>? emitStartupError = null)
        {
            _folder = folder;
            _dispatcher = dispatcher;
            _intentRouter = intentRouter;
            _getPluginManager = getPluginManager;
            _getOverlayVisible = getOverlayVisible;
            _getOverlayHwnd = getOverlayHwnd;
            _requestReposition = requestReposition;
            _syncSettingsUi = syncSettingsUi;
            _emitRender = emitRender;
            _log = log;
            _emitStartupError = emitStartupError;
        }

        public IReadOnlyDictionary<string, object?> GetSettings()
        {
            return PluginManager.GetMergedSettings(_folder.Metadata);
        }

        public bool UpdateSetting(string key, object? value)
        {
            var pm = _getPluginManager();
            if (pm == null) return false;
            bool ok = pm.UpdatePluginSetting(_folder.FolderName, key, value);
            if (ok)
            {
                _ = _dispatcher.InvokeAsync(_syncSettingsUi);
            }
            return ok;
        }

        public bool UpdateSettings(IReadOnlyDictionary<string, object?> updates)
        {
            var pm = _getPluginManager();
            if (pm == null) return false;
            bool ok = pm.UpdatePluginSettings(_folder.FolderName, updates);
            if (ok)
            {
                _ = _dispatcher.InvokeAsync(_syncSettingsUi);
            }
            return ok;
        }

        public void SendRenderJson(string renderJson)
        {
            if (string.IsNullOrWhiteSpace(renderJson)) return;
            try
            {
                var payload = JsonSerializer.Deserialize<PluginRenderPayload>(renderJson, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (payload != null)
                {
                    _ = _dispatcher.InvokeAsync(() => _emitRender(_folder.Metadata.id, payload));
                }
            }
            catch (Exception ex)
            {
                string err = $"UI render error: {ex.Message}";
                Log($"SendRenderJson error: {ex.Message}");
                _emitStartupError?.Invoke(_folder.Metadata.id, err);
            }
        }

        public void InvokeIntent(string intentName, string? dataJson = null)
        {
            if (string.IsNullOrWhiteSpace(intentName)) return;
            try
            {
                JsonElement? dataEl = null;
                if (!string.IsNullOrWhiteSpace(dataJson))
                {
                    using JsonDocument doc = JsonDocument.Parse(dataJson);
                    dataEl = doc.RootElement.Clone();
                }
                _ = _dispatcher.InvokeAsync(() => _intentRouter.Dispatch(intentName, dataEl, _folder));
            }
            catch (Exception ex)
            {
                Log($"InvokeIntent('{intentName}') error: {ex.Message}");
            }
        }

        public void ShowToast(string message, int durationMs = 2500)
        {
            string payload = JsonSerializer.Serialize(new { message, durationMs });
            InvokeIntent("app.toast", payload);
        }

        public void RequestReposition()
        {
            _ = _dispatcher.InvokeAsync(_requestReposition);
        }

        public void Log(string message)
        {
            _log($"[{_folder.FolderName}] {message}");
        }
    }

    /// <summary>
    /// Universal Plugin Runtime supporting both Python (main.py) and C# (.NET 8 plugin.dll) plugins.
    /// Standard plugins run while FuncOverlay is open; plugins with metadata.json keepAlive=true
    /// remain active in the background while enabled so global hooks/workers continue functioning.
    /// </summary>
    public class PluginHostService : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly PluginIntentRouter _intentRouter;
        private readonly ConcurrentDictionary<string, IRunningPluginHandle> _running =
            new ConcurrentDictionary<string, IRunningPluginHandle>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _startupErrors =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private PluginManager? _pluginManager;
        private Func<bool> _getOverlayVisible = () => false;
        private Func<IntPtr> _getOverlayHwnd = () => IntPtr.Zero;
        private Action _requestReposition = () => { };
        private Action _syncSettingsUi = () => { };

        private readonly object _pythonResolveLock = new object();
        private string? _cachedPythonExe;
        private string? _cachedPythonPrefixArgs;
        private bool _pythonResolveAttempted;
        private bool _reportedMissingPython = false;

        public event Action<string, PluginRenderPayload>? PluginRenderReceived;
        public event Action<string>? PluginHostNotice;
        public event Action<string, string>? PluginStartupError;

        public string LastStartupIssue { get; private set; } = string.Empty;

        public string? GetStartupError(string pluginId)
        {
            return _startupErrors.TryGetValue(pluginId, out string? err) ? err : null;
        }

        public PluginHostService(Dispatcher dispatcher, PluginIntentRouter intentRouter)
        {
            _dispatcher = dispatcher;
            _intentRouter = intentRouter;
        }

        public void AttachHost(
            PluginManager pluginManager,
            Func<bool> getOverlayVisible,
            Func<IntPtr> getOverlayHwnd,
            Action requestReposition,
            Action syncSettingsUi)
        {
            _pluginManager = pluginManager;
            _getOverlayVisible = getOverlayVisible;
            _getOverlayHwnd = getOverlayHwnd;
            _requestReposition = requestReposition;
            _syncSettingsUi = syncSettingsUi;
        }

        public object? TryGetNativePluginView(string pluginId)
        {
            if (_running.TryGetValue(pluginId, out IRunningPluginHandle? handle) && handle.IsAlive)
            {
                return handle.TryGetNativeView();
            }
            return null;
        }

        public void SyncKeepAlivePlugins(IEnumerable<PluginFolderItem> folders)
        {
            var enabledIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folderList = folders.ToList();

            foreach (var f in folderList)
            {
                if (f.Metadata.enabled)
                {
                    enabledIds.Add(f.Metadata.id);
                }
            }

            // Unload any running plugin that was disabled, uninstalled, or lost keepAlive when overlay closed
            foreach (string runningId in _running.Keys.ToList())
            {
                var matched = folderList.FirstOrDefault(f => string.Equals(f.Metadata.id, runningId, StringComparison.OrdinalIgnoreCase));
                bool shouldStay = matched != null && matched.Metadata.enabled &&
                    (matched.Metadata.keepAlive || _getOverlayVisible());

                if (!shouldStay && _running.TryRemove(runningId, out IRunningPluginHandle? stale))
                {
                    stale.StopAndDispose();
                }
            }

            // Ensure all enabled keepAlive plugins are running immediately (even when overlay is closed)
            foreach (var folder in folderList)
            {
                if (!folder.Metadata.enabled || !folder.Metadata.keepAlive) continue;

                if (_running.TryGetValue(folder.Metadata.id, out IRunningPluginHandle? existing))
                {
                    if (existing.IsAlive) continue;
                    if (_running.TryRemove(folder.Metadata.id, out IRunningPluginHandle? dead))
                    {
                        dead.StopAndDispose();
                    }
                }

                StartPluginInternal(folder, notifyOpenIfStarted: _getOverlayVisible());
            }
        }

        public void StartAllForOpenOverlay(IEnumerable<PluginFolderItem> folders)
        {
            var folderList = folders.ToList();
            SyncKeepAlivePlugins(folderList);

            foreach (var folder in folderList)
            {
                if (!folder.Metadata.enabled) continue;

                if (_running.TryGetValue(folder.Metadata.id, out IRunningPluginHandle? existing))
                {
                    if (existing.IsAlive)
                    {
                        existing.NotifyOverlayOpened();
                        continue;
                    }
                    if (_running.TryRemove(folder.Metadata.id, out IRunningPluginHandle? dead))
                    {
                        dead.StopAndDispose();
                    }
                }

                StartPluginInternal(folder, notifyOpenIfStarted: true);
            }
        }

        private void RecordStartupError(PluginFolderItem folder, string issue, Exception? ex = null)
        {
            LastStartupIssue = issue;
            _startupErrors[folder.Metadata.id] = issue;
            LogHostDiagnostic(ex != null
                ? $"[{folder.FolderName}] {issue}: {ex}"
                : $"[{folder.FolderName}] {issue}");
            _ = _dispatcher.InvokeAsync(() =>
            {
                PluginStartupError?.Invoke(folder.Metadata.id, issue);
                PluginHostNotice?.Invoke($"{folder.Metadata.name}: {issue}");
            });
        }

        private void StartPluginInternal(PluginFolderItem folder, bool notifyOpenIfStarted)
        {
            _startupErrors.TryRemove(folder.Metadata.id, out _);

            string entryPoint = (folder.Metadata.entryPoint ?? string.Empty).Trim();
            string lang = (folder.Metadata.language ?? string.Empty).Trim().ToLowerInvariant();

            bool isCSharp = lang == "csharp" || lang == "c#" ||
                            entryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

            if (isCSharp)
            {
                string dllName = string.IsNullOrEmpty(entryPoint) ? "plugin.dll" : entryPoint;
                string dllPath = Path.Combine(folder.FolderPath, dllName);
                if (File.Exists(dllPath))
                {
                    StartCSharpPlugin(folder, dllPath, notifyOpenIfStarted);
                }
                else
                {
                    RecordStartupError(folder, $"Missing {dllName} in plugin folder (install compiled plugin .zip from Releases).");
                }
                return;
            }

            bool isPython = lang == "python" || entryPoint.EndsWith(".py", StringComparison.OrdinalIgnoreCase);
            if (!isPython) return;

            string scriptPath = Path.Combine(folder.FolderPath, string.IsNullOrEmpty(entryPoint) ? "main.py" : entryPoint);
            if (!File.Exists(scriptPath))
            {
                RecordStartupError(folder, $"Missing {Path.GetFileName(scriptPath)} in plugin folder.");
                return;
            }

            StartPythonPlugin(folder, scriptPath, notifyOpenIfStarted);
        }

        private void StartCSharpPlugin(PluginFolderItem folder, string dllPath, bool notifyOpenIfStarted)
        {
            try
            {
                var loadCtx = new PluginAssemblyLoadContext(dllPath);
                Assembly pluginAsm = loadCtx.LoadFromAssemblyPath(dllPath);

                Type? pluginType = pluginAsm
                    .GetTypes()
                    .FirstOrDefault(t =>
                        !t.IsAbstract &&
                        !t.IsInterface &&
                        typeof(IFuncOverlayPlugin).IsAssignableFrom(t));

                if (pluginType == null)
                {
                    loadCtx.Unload();
                    RecordStartupError(folder, $"No IFuncOverlayPlugin class found in {Path.GetFileName(dllPath)}.");
                    return;
                }

                if (Activator.CreateInstance(pluginType) is not IFuncOverlayPlugin instance)
                {
                    loadCtx.Unload();
                    RecordStartupError(folder, $"Could not instantiate {pluginType.FullName}.");
                    return;
                }

                var hostCtx = new HostOverlayContext(
                    folder: folder,
                    dispatcher: _dispatcher,
                    intentRouter: _intentRouter,
                    getPluginManager: () => _pluginManager,
                    getOverlayVisible: _getOverlayVisible,
                    getOverlayHwnd: _getOverlayHwnd,
                    requestReposition: _requestReposition,
                    syncSettingsUi: _syncSettingsUi,
                    emitRender: (id, payload) =>
                    {
                        _startupErrors.TryRemove(id, out _);
                        PluginRenderReceived?.Invoke(id, payload);
                    },
                    log: LogHostDiagnostic,
                    emitStartupError: (id, err) => RecordStartupError(folder, err));

                var handle = new RunningCSharpPlugin(folder, loadCtx, instance, hostCtx, LogHostDiagnostic);
                if (!_running.TryAdd(folder.Metadata.id, handle))
                {
                    handle.StopAndDispose();
                    return;
                }

                LastStartupIssue = string.Empty;
                _startupErrors.TryRemove(folder.Metadata.id, out _);
                instance.OnLoad(hostCtx);

                if (notifyOpenIfStarted)
                {
                    handle.NotifyOverlayOpened();
                }
                else
                {
                    instance.OnRender();
                }
            }
            catch (Exception ex)
            {
                string issue = ex.InnerException?.Message ?? ex.Message;
                RecordStartupError(folder, $"C# load error: {issue}", ex);
            }
        }

        private void StartPythonPlugin(PluginFolderItem folder, string scriptPath, bool notifyOpenIfStarted)
        {
            Process? proc = TrySpawnPython(scriptPath, folder.FolderPath);
            if (proc == null)
            {
                LastStartupIssue = "Python 3 not found on Windows. Install Python 3 from python.org to run Python plugins.";
                LogHostDiagnostic($"[{folder.FolderName}] {LastStartupIssue}");
                if (!_reportedMissingPython)
                {
                    _reportedMissingPython = true;
                    _ = _dispatcher.InvokeAsync(() => PluginHostNotice?.Invoke(LastStartupIssue));
                }
                return;
            }

            LastStartupIssue = string.Empty;
            var runner = new RunningPluginProcess(folder, proc);
            if (!_running.TryAdd(folder.Metadata.id, runner))
            {
                runner.StopAndDispose();
                return;
            }

            _ = Task.Run(() => ReadStdoutLoopAsync(runner), runner.Cts.Token);
            _ = Task.Run(() => ReadStderrLoopAsync(runner), runner.Cts.Token);

            if (notifyOpenIfStarted)
            {
                runner.NotifyOverlayOpened();
            }
        }

        public void PreWarmPythonResolverAsync(IEnumerable<PluginFolderItem> folders)
        {
            bool hasPythonPlugin = false;
            foreach (var f in folders)
            {
                if (!f.Metadata.enabled) continue;
                string entry = (f.Metadata.entryPoint ?? string.Empty).Trim();
                string lang = (f.Metadata.language ?? string.Empty).Trim().ToLowerInvariant();
                if (lang == "python" || entry.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                {
                    hasPythonPlugin = true;
                    break;
                }
            }
            if (!hasPythonPlugin) return;

            _ = Task.Run(() =>
            {
                lock (_pythonResolveLock)
                {
                    if (!_pythonResolveAttempted && string.IsNullOrEmpty(_cachedPythonExe))
                    {
                        _pythonResolveAttempted = true;
                        ResolveWorkingPython(out _cachedPythonExe, out _cachedPythonPrefixArgs);
                    }
                }
            });
        }

        private Process? TrySpawnPython(string scriptPath, string workingDir)
        {
            string? exe;
            string? prefix;
            lock (_pythonResolveLock)
            {
                if (string.IsNullOrEmpty(_cachedPythonExe))
                {
                    _pythonResolveAttempted = true;
                    ResolveWorkingPython(out _cachedPythonExe, out _cachedPythonPrefixArgs);
                }
                exe = _cachedPythonExe;
                prefix = _cachedPythonPrefixArgs;
            }

            if (!string.IsNullOrEmpty(exe))
            {
                Process? p = LaunchPythonWithExecutable(exe, prefix ?? string.Empty, scriptPath, workingDir);
                if (p != null) return p;

                lock (_pythonResolveLock)
                {
                    _cachedPythonExe = null;
                    _cachedPythonPrefixArgs = null;
                    ResolveWorkingPython(out _cachedPythonExe, out _cachedPythonPrefixArgs);
                    exe = _cachedPythonExe;
                    prefix = _cachedPythonPrefixArgs;
                }
                if (!string.IsNullOrEmpty(exe))
                {
                    return LaunchPythonWithExecutable(exe, prefix ?? string.Empty, scriptPath, workingDir);
                }
            }

            return null;
        }

        private static Process? LaunchPythonWithExecutable(string exe, string prefixArgs, string scriptPath, string workingDir)
        {
            try
            {
                string fullArgs = string.IsNullOrEmpty(prefixArgs)
                    ? $"-u \"{scriptPath}\""
                    : $"{prefixArgs} -u \"{scriptPath}\"";

                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = fullArgs,
                    WorkingDirectory = workingDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                psi.EnvironmentVariables["PYTHONUTF8"] = "1";
                psi.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";

                return Process.Start(psi);
            }
            catch (Exception ex)
            {
                LogHostDiagnostic($"LaunchPythonWithExecutable failed ({exe}): {ex.Message}");
                return null;
            }
        }

        private static void ResolveWorkingPython(out string? resolvedExe, out string? resolvedPrefixArgs)
        {
            resolvedExe = null;
            resolvedPrefixArgs = null;

            var candidates = new List<(string exe, string prefix)>();

            string windowsPy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
            if (File.Exists(windowsPy))
            {
                candidates.Add((windowsPy, "-3"));
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrEmpty(dir)) continue;
                if (dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                foreach (string name in new[] { "python.exe", "python3.exe", "py.exe" })
                {
                    string candidatePath = Path.Combine(dir, name);
                    if (File.Exists(candidatePath))
                    {
                        candidates.Add((candidatePath, name.Equals("py.exe", StringComparison.OrdinalIgnoreCase) ? "-3" : ""));
                    }
                }
            }

            var searchRoots = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Python"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "C:\\"
            };

            foreach (string root in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    var pythonDirs = Directory.GetDirectories(root, "Python3*")
                        .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase);
                    foreach (string pyDir in pythonDirs)
                    {
                        string exe = Path.Combine(pyDir, "python.exe");
                        if (File.Exists(exe))
                        {
                            candidates.Add((exe, ""));
                        }
                    }
                }
                catch { }
            }

            candidates.Add(("py", "-3"));
            candidates.Add(("python3", ""));
            candidates.Add(("python", ""));

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (exe, prefix) in candidates)
            {
                string key = $"{exe}|{prefix}";
                if (!seen.Add(key)) continue;

                if (ProbePythonWorks(exe, prefix))
                {
                    resolvedExe = exe;
                    resolvedPrefixArgs = prefix;
                    LogHostDiagnostic($"Resolved Python interpreter: {exe} {prefix}");
                    return;
                }
            }
        }

        private static bool ProbePythonWorks(string exe, string prefix)
        {
            try
            {
                string args = string.IsNullOrEmpty(prefix)
                    ? "-c \"import sys; print(sys.version_info[0])\""
                    : $"{prefix} -c \"import sys; print(sys.version_info[0])\"";

                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using Process? p = Process.Start(psi);
                if (p == null) return false;

                string output = p.StandardOutput.ReadToEnd().Trim();
                if (!p.WaitForExit(1500))
                {
                    try { p.Kill(true); } catch { }
                    return false;
                }

                return p.ExitCode == 0 && output.StartsWith("3");
            }
            catch
            {
                return false;
            }
        }

        private async Task ReadStdoutLoopAsync(RunningPluginProcess runner)
        {
            try
            {
                while (!runner.Cts.IsCancellationRequested)
                {
                    string? line = await runner.Process.StandardOutput.ReadLineAsync();
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    HandlePluginLine(runner.Folder, line);
                }
            }
            catch (Exception ex)
            {
                LogHostDiagnostic($"[{runner.Folder.FolderName}] stdout loop ended: {ex.Message}");
            }
        }

        private async Task ReadStderrLoopAsync(RunningPluginProcess runner)
        {
            try
            {
                var errLines = new List<string>();
                while (!runner.Cts.IsCancellationRequested)
                {
                    string? line = await runner.Process.StandardError.ReadLineAsync();
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    LogHostDiagnostic($"[{runner.Folder.FolderName} STDERR] {line}");
                    if (errLines.Count < 4) errLines.Add(line);
                }

                if (!runner.Cts.IsCancellationRequested && errLines.Count > 0)
                {
                    LastStartupIssue = errLines[errLines.Count - 1];
                    _ = _dispatcher.InvokeAsync(() => PluginHostNotice?.Invoke($"{runner.Folder.Metadata.name}: {LastStartupIssue}"));
                }
            }
            catch { }
        }

        private static void LogHostDiagnostic(string message)
        {
            try
            {
                Debug.WriteLine(message);
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FuncOverlay");
                Directory.CreateDirectory(dir);
                string logPath = Path.Combine(dir, "plugin_host.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        private void HandlePluginLine(PluginFolderItem caller, string line)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;

                if (!root.TryGetProperty("type", out JsonElement typeEl) || typeEl.ValueKind != JsonValueKind.String)
                {
                    return;
                }

                string msgType = typeEl.GetString() ?? string.Empty;
                if (string.Equals(msgType, "render", StringComparison.OrdinalIgnoreCase))
                {
                    var payload = JsonSerializer.Deserialize<PluginRenderPayload>(line, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                    if (payload != null)
                    {
                        _ = _dispatcher.InvokeAsync(() => PluginRenderReceived?.Invoke(caller.Metadata.id, payload));
                    }
                }
                else if (string.Equals(msgType, "intent", StringComparison.OrdinalIgnoreCase))
                {
                    string intentName = root.TryGetProperty("intent", out JsonElement intentEl) && intentEl.ValueKind == JsonValueKind.String
                        ? intentEl.GetString() ?? string.Empty
                        : string.Empty;

                    JsonElement? dataClone = null;
                    if (root.TryGetProperty("data", out JsonElement dataEl))
                    {
                        dataClone = dataEl.Clone();
                    }

                    _ = _dispatcher.InvokeAsync(() => _intentRouter.Dispatch(intentName, dataClone, caller));
                }
            }
            catch (Exception ex)
            {
                LogHostDiagnostic($"Invalid JSON from plugin {caller.FolderName}: {ex.Message}");
            }
        }

        public bool SendAction(string pluginId, string actionId, string? query = null, double? value = null)
        {
            if (_running.TryGetValue(pluginId, out IRunningPluginHandle? handle) && handle.IsAlive)
            {
                return handle.SendAction(actionId, query, value);
            }
            return false;
        }

        public void NotifySettingsUpdated(PluginFolderItem folder)
        {
            if (_running.TryGetValue(folder.Metadata.id, out IRunningPluginHandle? handle) && handle.IsAlive)
            {
                handle.NotifySettingsUpdated();
            }
        }

        public void StopAllOnOverlayClosed()
        {
            foreach (string key in _running.Keys.ToList())
            {
                if (_running.TryGetValue(key, out IRunningPluginHandle? handle))
                {
                    if (handle.Folder.Metadata.keepAlive && handle.Folder.Metadata.enabled)
                    {
                        handle.NotifyOverlayClosed();
                    }
                    else if (_running.TryRemove(key, out IRunningPluginHandle? transient))
                    {
                        transient.StopAndDispose();
                    }
                }
            }
        }

        public void StopAllPlugins()
        {
            foreach (string key in _running.Keys.ToList())
            {
                if (_running.TryRemove(key, out IRunningPluginHandle? handle))
                {
                    handle.StopAndDispose();
                }
            }
        }

        public void Dispose()
        {
            StopAllPlugins();
        }
    }
}
