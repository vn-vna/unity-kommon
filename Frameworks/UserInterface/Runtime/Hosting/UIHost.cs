using System;
using System.Threading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    /// <summary>One non-global plugin session. Owns its instance, context and native package.</summary>
    public sealed class UIHost : IDisposable
    {
        private readonly UIPluginRegistry _registry;
        private readonly UIActionRegistry _actions;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private IUIPluginPackage _package;
        private IUIPlugin _plugin;
        private UIPluginContext _context;
        private bool _visible;
        private bool _disposed;
        private bool _mountAttempted;
        private bool _failing;

        public event Action StateChanged;
        public UIHostState State { get; private set; }
        public GameObject Instance { get; private set; }
        public string LoadError { get; private set; }
        public bool IsReady => State == UIHostState.Ready;
        public UIPluginContext Context => _context;

        public UIHost(UIPluginRegistry registry, UIActionRegistry actions = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _actions = actions ?? new UIActionRegistry();
        }

        /// <summary>Transfers package ownership, including when validation/mounting fails.</summary>
        public void Mount(IUIPluginPackage package, Transform inactiveParent)
        {
            if (package == null) throw new ArgumentNullException(nameof(package));
            if (_disposed || _mountAttempted) throw new InvalidOperationException("A UIHost mounts once; create a new host to change packages.");
            _mountAttempted = true;
            _package = package;
            try
            {
                if (inactiveParent == null || inactiveParent.gameObject.activeInHierarchy)
                    throw new InvalidOperationException("Mount UI under an inactive owner so initialization cannot run before configuration.");
                UIPluginDefinition definition = package.Definition ?? throw new InvalidOperationException("UI package has no plugin definition. Rebuild it with the plugin builder.");
                definition.Validate();
                if (package.Prefab != definition.Prefab) throw new InvalidOperationException("UI package prefab differs from its plugin definition.");
                _context = new UIPluginContext(definition, _actions, _lifetime.Token);
                Instance = Object.Instantiate(package.Prefab, inactiveParent, false);
                Instance.SetActive(false);
                _plugin = _registry.Create(definition.AdapterId, Instance);
                _plugin.StateChanged += HandlePluginStateChanged;
                _plugin.Mount(definition, _context);
                SetState(UIHostState.PackageLoaded);
            }
            catch (Exception exception)
            {
                LoadError = exception.Message;
                try { _lifetime.Cancel(); }
                finally
                {
                    try { Release(); }
                    finally { SetState(UIHostState.Failed); }
                }
                throw;
            }
        }

        public void Show()
        {
            if (_disposed || _plugin == null || State == UIHostState.Failed) return;
            if (_visible) return;
            _visible = true;
            try
            {
                if (Instance.transform.parent == null || !Instance.transform.parent.gameObject.activeInHierarchy)
                    throw new InvalidOperationException("Enable the UI owner before showing its plugin.");
                Instance.SetActive(true);
                _plugin.Show();
                HandlePluginStateChanged();
            }
            catch (Exception exception) { Fail(exception); }
        }

        public void Hide()
        {
            if (_disposed || _plugin == null || !_visible) return;
            _visible = false;
            _context.IsActive = false;
            try { _plugin.Hide(); }
            catch (Exception exception) { LoadError = exception.Message; throw; }
            finally
            {
                if (Instance != null) Instance.SetActive(false);
                SetState(LoadError == null ? UIHostState.Hidden : UIHostState.Failed);
            }
        }

        public bool Activate(string action)
        {
            if (!IsReady) return false;
            try { return _plugin.Activate(action); }
            catch (Exception exception) { Fail(exception); return false; }
        }

        public bool HandleBack()
        {
            if (!IsReady) return false;
            try { return _plugin.HandleBack(); }
            catch (Exception exception) { Fail(exception); return false; }
        }

        public void Tick()
        {
            if (_disposed || !_visible || _plugin == null || State == UIHostState.Failed) return;
            try { _plugin.Tick(); }
            catch (Exception exception) { Fail(exception); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifetime.Cancel(); }
            finally
            {
                try { Release(); }
                finally
                {
                    _lifetime.Dispose();
                    SetState(UIHostState.Disposed);
                    StateChanged = null;
                }
            }
        }

        private void HandlePluginStateChanged()
        {
            if (_disposed || _failing || _plugin == null) return;
            if (_plugin.LoadError != null) { Fail(new InvalidOperationException(_plugin.LoadError)); return; }
            _context.IsActive = _visible && _plugin.IsReady;
            SetState(!_visible ? UIHostState.Hidden : _plugin.IsReady ? UIHostState.Ready : UIHostState.Initializing);
        }

        private void Fail(Exception exception)
        {
            if (_failing || _disposed) return;
            _failing = true;
            LoadError = exception.Message;
            if (_context != null) _context.IsActive = false;
            _visible = false;
            try { _lifetime.Cancel(); }
            catch (Exception cancellation) { LoadError += " Cancellation also failed: " + cancellation.Message; }
            try { _plugin?.Hide(); }
            catch (Exception cleanup) { LoadError += " Cleanup also failed: " + cleanup.Message; }
            finally
            {
                if (Instance != null) Instance.SetActive(false);
                SetState(UIHostState.Failed);
                _failing = false;
            }
        }

        private void Release()
        {
            if (_context != null) _context.IsActive = false;
            IUIPlugin plugin = _plugin;
            _plugin = null;
            if (plugin != null) plugin.StateChanged -= HandlePluginStateChanged;
            try
            {
                if (Instance != null) Instance.SetActive(false);
                plugin?.Dispose();
            }
            finally
            {
                GameObject instance = Instance;
                Instance = null;
                try
                {
                    if (instance != null)
                    {
                        if (Application.isPlaying) Object.Destroy(instance);
                        else Object.DestroyImmediate(instance);
                    }
                }
                finally
                {
                    IUIPluginPackage package = _package;
                    _package = null;
                    package?.Dispose();
                }
            }
        }

        private void SetState(UIHostState state)
        {
            if (State == state) return;
            State = state;
            StateChanged?.Invoke();
        }
    }
}
