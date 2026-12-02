using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    public enum UIHostState { Empty, PackageLoaded, Initializing, Ready, Hidden, Failed, Disposed }

    public interface IUIPluginPackage : IDisposable
    {
        UIPluginDefinition Definition { get; }
        GameObject Prefab { get; }
    }

    public interface IUIPlugin : IDisposable
    {
        event Action StateChanged;
        bool IsReady { get; }
        string LoadError { get; }
        void Mount(UIPluginDefinition definition, UIPluginContext context);
        void Show();
        void Hide();
        bool Activate(string action);
        bool HandleBack();
        void Tick();
    }

    public sealed class UIActionRegistry
    {
        private readonly Dictionary<string, Entry> _actions = new Dictionary<string, Entry>(StringComparer.Ordinal);

        public void Register(string id, Func<bool> available, Action execute)
        {
            UIPluginDefinition.ValidateId(id, "action ID");
            if (available == null) throw new ArgumentNullException(nameof(available));
            if (execute == null) throw new ArgumentNullException(nameof(execute));
            if (_actions.ContainsKey(id)) throw new InvalidOperationException("UI action is already registered: " + id);
            _actions.Add(id, new Entry(available, execute));
        }

        internal bool TryExecute(string id)
        {
            if (id == null || !_actions.TryGetValue(id, out Entry action) || !action.Available()) return false;
            action.Execute();
            return true;
        }

        private sealed class Entry
        {
            public readonly Func<bool> Available;
            public readonly Action Execute;
            public Entry(Func<bool> available, Action execute) { Available = available; Execute = execute; }
        }
    }

    public sealed class UIPluginContext
    {
        private readonly UIActionRegistry _actions;
        internal bool IsActive;
        public UINavigation Navigation { get; }
        public CancellationToken Lifetime { get; }

        internal UIPluginContext(UIPluginDefinition definition, UIActionRegistry actions, CancellationToken lifetime)
        {
            Navigation = new UINavigation(definition.Screens, definition.Modals, definition.InitialScreen);
            _actions = actions;
            Lifetime = lifetime;
        }

        /// <summary>Returns action acceptance, not proof that an asynchronous game operation completed.</summary>
        public bool RequestAction(string id) => IsActive && !Lifetime.IsCancellationRequested && _actions.TryExecute(id);
    }

    public sealed class UIPluginRegistry
    {
        private readonly Dictionary<string, Func<GameObject, IUIPlugin>> _factories =
            new Dictionary<string, Func<GameObject, IUIPlugin>>(StringComparer.Ordinal);

        public void Register(string adapterId, Func<GameObject, IUIPlugin> factory)
        {
            UIPluginDefinition.ValidateId(adapterId, "adapter ID");
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            if (_factories.ContainsKey(adapterId)) throw new InvalidOperationException("UI adapter is already registered: " + adapterId);
            _factories.Add(adapterId, factory);
        }

        internal IUIPlugin Create(string adapterId, GameObject instance)
        {
            if (!_factories.TryGetValue(adapterId, out Func<GameObject, IUIPlugin> factory))
                throw new InvalidOperationException("UI plugin adapter is not registered: " + adapterId);
            return factory(instance) ?? throw new InvalidOperationException("UI adapter returned no plugin: " + adapterId);
        }
    }
}
