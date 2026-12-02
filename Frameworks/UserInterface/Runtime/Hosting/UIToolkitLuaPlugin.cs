#if UNITY_EDITOR || !CREATIVE_SIMULATOR_BUILD
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    /// <summary>A compiled, game-neutral adapter; package Lua supplies screen/action policy.</summary>
    public sealed class UIToolkitLuaPlugin : IUIPlugin, IUINavigationPresenter
    {
        public const string AdapterId = "toolkit.lua.v1";
        private readonly UIDocument _document;
        private readonly Dictionary<string, VisualElement> _elements = new Dictionary<string, VisualElement>(StringComparer.Ordinal);
        private readonly List<(Button Button, Action Handler)> _bindings = new List<(Button, Action)>();
        private UIPluginDefinition _definition;
        private UIPluginContext _context;
        private UILuaRuntime _controller;
        private VisualElement _root;
        private LuaApi _api;
        private bool _disposed;
        private readonly List<VisualElement> _focusable = new List<VisualElement>();

        public event Action StateChanged;
        public bool IsReady { get; private set; }
        public string LoadError { get; private set; }

        public UIToolkitLuaPlugin(GameObject instance)
        {
            _document = instance.GetComponent<UIDocument>()
                ?? throw new InvalidOperationException("Toolkit UI plugin has no UIDocument.");
        }

        public void Mount(UIPluginDefinition definition, UIPluginContext context)
        {
            if (_definition != null || _disposed) throw new InvalidOperationException("Toolkit plugin mounts once.");
            _definition = definition;
            _context = context;
        }

        public void Show()
        {
            if (_disposed || IsReady) return;
            LoadError = null;
            try
            {
                _root = _document.rootVisualElement.Q(_definition.RootName)
                    ?? throw new InvalidOperationException("UI plugin document is missing root '" + _definition.RootName + "'.");
                _root.SetEnabled(false);
                _root.Query<VisualElement>().ForEach(element =>
                {
                    if (string.IsNullOrEmpty(element.name) || element.name.StartsWith("unity-", StringComparison.Ordinal)) return;
                    if (_elements.ContainsKey(element.name)) throw new InvalidOperationException("Duplicate UI element name: " + element.name);
                    _elements.Add(element.name, element);
                });
                foreach (string modal in _definition.Modals) SetVisible(Required(modal), false);
                _context.Navigation.Attach(this);
                _api = new LuaApi(this);
                _controller = new UILuaRuntime(_definition.GetModuleSource(_definition.EntryModule), _api,
                    "@ui/" + _definition.PluginId + "/" + _definition.EntryModule, _definition.Modules);
                foreach (var entry in _elements)
                {
                    if (!(entry.Value is Button button)) continue;
                    string action = entry.Key;
                    Action handler = () => Activate(action);
                    button.clicked += handler;
                    _bindings.Add((button, handler));
                }
                _root.RegisterCallback<NavigationCancelEvent>(HandleNavigationCancel, TrickleDown.TrickleDown);
                _root.RegisterCallback<KeyDownEvent>(HandleKeyDown, TrickleDown.TrickleDown);
                _root.SetEnabled(true);
                IsReady = true;
            }
            catch (Exception exception)
            {
                LoadError = exception.Message;
                Hide();
                throw;
            }
            finally { StateChanged?.Invoke(); }
        }

        public void Hide()
        {
            IsReady = false;
            if (_root != null) _root.SetEnabled(false);
            foreach (var binding in _bindings) binding.Button.clicked -= binding.Handler;
            _bindings.Clear();
            _root?.UnregisterCallback<NavigationCancelEvent>(HandleNavigationCancel, TrickleDown.TrickleDown);
            _root?.UnregisterCallback<KeyDownEvent>(HandleKeyDown, TrickleDown.TrickleDown);
            _focusable.Clear();
            try { _context?.Navigation.Detach(this); }
            finally
            {
                try { _controller?.Dispose(); }
                finally
                {
                    _api?.Deactivate();
                    _api = null;
                    _controller = null;
                    _elements.Clear();
                    _root = null;
                }
            }
        }

        public bool Activate(string action)
        {
            if (!IsReady || _disposed) return false;
            if (action == null || !_elements.TryGetValue(action, out VisualElement element) || !element.enabledInHierarchy) return false;
            if (_context.Navigation.ModalCount > 0 && !Required(_context.Navigation.ActiveModal).Contains(element)) return false;
            try { return _controller.Activate(action); }
            catch (Exception exception) { LoadError = exception.Message; StateChanged?.Invoke(); return false; }
        }

        public bool HandleBack()
        {
            if (!IsReady || _disposed) return false;
            try { return _controller.HandleBack(); }
            catch (Exception exception) { LoadError = exception.Message; StateChanged?.Invoke(); return false; }
        }

        public void Tick() => _controller?.Tick();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { Hide(); }
            finally { StateChanged = null; }
        }

        public void ShowScreen(string screen)
        {
            foreach (string id in _definition.Screens) SetVisible(Required(id), id == screen);
        }

        public void OpenModal(string modal, string invoker, string previous)
        {
            VisualElement element = Required(modal);
            Required(invoker);
            if (previous != null) Required(previous).SetEnabled(false);
            else Required(_context.Navigation.Screen).SetEnabled(false);
            SetVisible(element, true);
            element.BringToFront();
            element.Q<Button>()?.Focus();
        }

        public void CloseModal(string modal, string invoker, string previous, bool restoreFocus)
        {
            SetVisible(Required(modal), false);
            Required(previous ?? _context.Navigation.Screen).SetEnabled(true);
            if (restoreFocus) Required(invoker).Focus();
        }

        private VisualElement Required(string name) => name != null && _elements.TryGetValue(name, out VisualElement element)
            ? element : throw new InvalidOperationException("UI plugin element is missing: " + name);

        private static void SetVisible(VisualElement element, bool visible)
        {
            element.SetEnabled(visible);
            element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void HandleNavigationCancel(NavigationCancelEvent cancel)
        {
            if (!HandleBack()) return;
            _root.focusController?.IgnoreEvent(cancel);
            cancel.StopImmediatePropagation();
        }

        private void HandleKeyDown(KeyDownEvent key)
        {
            if (key.keyCode != KeyCode.Tab || _context.Navigation.ModalCount == 0) return;
            _focusable.Clear();
            Required(_context.Navigation.ActiveModal).Query<VisualElement>().ForEach(element =>
            {
                if (element.focusable && element.canGrabFocus && element.enabledInHierarchy &&
                    element.resolvedStyle.display != DisplayStyle.None) _focusable.Add(element);
            });
            if (_focusable.Count == 0) return;
            int index = _focusable.IndexOf(_root.focusController?.focusedElement as VisualElement);
            index = index < 0 ? (key.shiftKey ? _focusable.Count - 1 : 0)
                : (index + (key.shiftKey ? -1 : 1) + _focusable.Count) % _focusable.Count;
            _focusable[index].Focus();
            _root.focusController?.IgnoreEvent(key);
            key.StopImmediatePropagation();
        }

        [Preserve]
        public sealed class LuaApi
        {
            private UIToolkitLuaPlugin _owner;
            internal LuaApi(UIToolkitLuaPlugin owner) => _owner = owner;
            internal void Deactivate() => _owner = null;
            private UIToolkitLuaPlugin Owner => _owner ?? throw new ObjectDisposedException(nameof(LuaApi));
            [Preserve] public string GetScreen() => Owner._context.Navigation.Screen;
            [Preserve] public string GetActiveModal() => Owner._context.Navigation.ActiveModal;
            [Preserve] public int GetModalCount() => Owner._context.Navigation.ModalCount;
            [Preserve] public bool ShowScreen(string id) => Owner._context.Navigation.ShowScreen(id);
            [Preserve] public bool OpenModal(string id, string invoker) => Owner._context.Navigation.OpenModal(id, invoker);
            [Preserve] public bool CloseModal() => Owner._context.Navigation.CloseModal();
            [Preserve] public bool RequestAction(string id) => Owner._context.RequestAction(id);
            [Preserve] public void SetText(string id, string text)
            {
                if (Owner.Required(id) is TextField field) { field.SetValueWithoutNotify(text); return; }
                if (!(Owner.Required(id) is TextElement element)) throw new InvalidOperationException("UI element is not text: " + id);
                element.text = text;
            }
            [Preserve] public string GetText(string id)
            {
                VisualElement element = Owner.Required(id);
                if (element is TextField field) return field.value;
                if (element is TextElement text) return text.text;
                throw new InvalidOperationException("UI element is not text: " + id);
            }
            [Preserve] public void SetEnabled(string id, bool enabled) => ContentElement(id).SetEnabled(enabled);
            [Preserve] public void SetVisible(string id, bool visible) => UIToolkitLuaPlugin.SetVisible(ContentElement(id), visible);
            [Preserve] public void Focus(string id) => Owner.Required(id).Focus();
            [Preserve] public void SetClass(string id, string className, bool enabled) => Owner.Required(id).EnableInClassList(className, enabled);

            private VisualElement ContentElement(string id)
            {
                foreach (string window in Owner._definition.Screens)
                    if (window == id) throw new InvalidOperationException("Use navigation to control a UI screen.");
                foreach (string window in Owner._definition.Modals)
                    if (window == id) throw new InvalidOperationException("Use navigation to control a UI modal.");
                return Owner.Required(id);
            }
        }
    }
}
#endif
