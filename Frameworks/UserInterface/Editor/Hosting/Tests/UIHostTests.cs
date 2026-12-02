using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Tests
{
    public sealed class UIHostTests
    {
        private GameObject _parent;
        private GameObject _prefab;
        private TextAsset _source;
        private UIPluginDefinition _definition;
        private UIHost _host;
        private FakePlugin _plugin;
        private FakePackage _package;
        private UIActionRegistry _actions;

        [SetUp]
        public void SetUp()
        {
            _parent = new GameObject("UIHost isolated test owner");
            _parent.SetActive(false);
            _prefab = new GameObject("UIHost isolated test prefab");
            _prefab.SetActive(false);
            _source = new TextAsset("return function(api) return { version=1, activate=function() return false end, back=function() return false end, dispose=function() end } end");
            _definition = ScriptableObject.CreateInstance<UIPluginDefinition>();
            _definition.Configure("test.host", "test.adapter", _prefab, "main",
                new[] { new UILuaModule { moduleName = "main", source = _source } },
                new[] { "main", "other" }, new[] { "dialog", "nested" }, "main", "fixture-ui");
            _plugin = new FakePlugin();
            _package = new FakePackage(_definition);
            _actions = new UIActionRegistry();
            var registry = new UIPluginRegistry();
            registry.Register("test.adapter", instance => _plugin);
            _host = new UIHost(registry, _actions);
        }

        [TearDown]
        public void TearDown()
        {
            _plugin.ThrowOnDispose = false;
            _host.Dispose();
            Object.DestroyImmediate(_parent);
            Object.DestroyImmediate(_prefab);
            Object.DestroyImmediate(_source);
            Object.DestroyImmediate(_definition);
        }

        [Test]
        public void MountTransfersOwnershipWithoutPublishingReadyBeforeShow()
        {
            _host.Mount(_package, _parent.transform);
            Assert.That(_host.State, Is.EqualTo(UIHostState.PackageLoaded));
            Assert.That(_host.Instance.activeInHierarchy, Is.False);
            Assert.That(_host.IsReady, Is.False);
            Assert.That(_plugin.MountCount, Is.EqualTo(1));
            _parent.SetActive(true);
            _host.Show();
            Assert.That(_host.IsReady, Is.True);
            Assert.That(_host.Activate("action"), Is.True);
        }

        [Test]
        public void HiddenAndDisposedContextsCannotInvokeGameActions()
        {
            int invoked = 0;
            _actions.Register("play", () => true, () => invoked++);
            _host.Mount(_package, _parent.transform);
            UIPluginContext context = _host.Context;
            Assert.That(context.RequestAction("play"), Is.False);
            _parent.SetActive(true);
            _host.Show();
            Assert.That(context.RequestAction("play"), Is.True);
            Assert.That(invoked, Is.EqualTo(1));
            _host.Hide();
            Assert.That(_host.Activate("action"), Is.False);
            Assert.That(context.RequestAction("play"), Is.False);
            _host.Show();
            Assert.That(context.RequestAction("play"), Is.True);
            _host.Dispose();
            Assert.That(context.Lifetime.IsCancellationRequested, Is.True);
            Assert.That(context.RequestAction("play"), Is.False);
            Assert.That(_package.DisposeCount, Is.EqualTo(1));
            Assert.That(_plugin.DisposeCount, Is.EqualTo(1));
            _host.Dispose();
            Assert.That(_package.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void ActionAcceptanceRequiresRegisteredAvailability()
        {
            bool available = false;
            int invoked = 0;
            _actions.Register("play", () => available, () => invoked++);
            _host.Mount(_package, _parent.transform);
            _parent.SetActive(true);
            _host.Show();
            Assert.That(_host.Context.RequestAction("missing"), Is.False);
            Assert.That(_host.Context.RequestAction("play"), Is.False);
            available = true;
            Assert.That(_host.Context.RequestAction("play"), Is.True);
            Assert.That(invoked, Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => _actions.Register("play", () => true, () => { }));
        }

        [Test]
        public void InvalidDefinitionOrUnknownAdapterCleansCandidateWithoutFallback()
        {
            _definition.Configure("test.host", "missing.adapter", _prefab, "main",
                new[] { new UILuaModule { moduleName = "main", source = _source } },
                new[] { "main" }, Array.Empty<string>(), "main", "fixture-ui");
            Assert.Throws<InvalidOperationException>(() => _host.Mount(_package, _parent.transform));
            Assert.That(_host.State, Is.EqualTo(UIHostState.Failed));
            Assert.That(_host.LoadError, Does.Contain("not registered"));
            Assert.That(_host.Instance, Is.Null);
            Assert.That(_package.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void DisposeReleasesNativePackageEvenIfPluginCleanupThrows()
        {
            _host.Mount(_package, _parent.transform);
            _plugin.ThrowOnDispose = true;
            Assert.Throws<InvalidOperationException>(() => _host.Dispose());
            Assert.That(_host.State, Is.EqualTo(UIHostState.Disposed));
            Assert.That(_host.Instance, Is.Null);
            Assert.That(_package.DisposeCount, Is.EqualTo(1));
            Assert.That(_plugin.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void ThrowingCancellationObserverCannotSkipNativeCleanup()
        {
            _host.Mount(_package, _parent.transform);
            _host.Context.Lifetime.Register(() => throw new InvalidOperationException("cancellation observer failure"));
            Assert.Throws<AggregateException>(() => _host.Dispose());
            Assert.That(_host.State, Is.EqualTo(UIHostState.Disposed));
            Assert.That(_package.DisposeCount, Is.EqualTo(1));
            Assert.That(_plugin.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void FailedShowCannotRunActionsOrBecomeReady()
        {
            _host.Mount(_package, _parent.transform);
            _parent.SetActive(true);
            _plugin.ThrowOnShow = true;
            _host.Show();
            Assert.That(_host.State, Is.EqualTo(UIHostState.Failed));
            Assert.That(_host.LoadError, Does.Contain("show failure"));
            Assert.That(_host.Instance.activeInHierarchy, Is.False);
            Assert.That(_host.Activate("action"), Is.False);
        }

        [Test]
        public void HideShowRetainsInstanceWithoutRemounting()
        {
            _host.Mount(_package, _parent.transform);
            GameObject instance = _host.Instance;
            _parent.SetActive(true);
            _host.Show();
            _host.Hide();
            Assert.That(_host.State, Is.EqualTo(UIHostState.Hidden));
            _host.Show();
            Assert.That(_host.Instance, Is.SameAs(instance));
            Assert.That(_plugin.MountCount, Is.EqualTo(1));
            Assert.That(_package.DisposeCount, Is.Zero);
        }

        [Test]
        public void IdleMaintenanceDispatchDoesNotAllocateOrPollActions()
        {
            _host.Mount(_package, _parent.transform);
            _parent.SetActive(true);
            _host.Show();
            for (int index = 0; index < 32; index++) _host.Tick();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < 1000; index++) _host.Tick();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero, "This measures host-owned dispatch only, not renderer/Lua/device frame cost.");
            Assert.That(_plugin.ActivateCount, Is.Zero);
        }

        [Test]
        public void PluginDefinitionRejectsDuplicateModulesBeforeNativeOrLuaExecution()
        {
            _definition.Configure("test.host", "test.adapter", _prefab, "main",
                new[] { new UILuaModule { moduleName = "main", source = _source }, new UILuaModule { moduleName = "main", source = _source } },
                new[] { "main" }, Array.Empty<string>(), "main", "fixture-ui");
            Assert.Throws<InvalidDataException>(() => _host.Mount(_package, _parent.transform));
            Assert.That(_plugin.MountCount, Is.Zero);
            Assert.That(_package.DisposeCount, Is.EqualTo(1));
        }

        private sealed class FakePackage : IUIPluginPackage
        {
            public UIPluginDefinition Definition { get; }
            public GameObject Prefab => Definition.Prefab;
            public int DisposeCount;
            public FakePackage(UIPluginDefinition definition) => Definition = definition;
            public void Dispose() => DisposeCount++;
        }

        private sealed class FakePlugin : IUIPlugin
        {
            public event Action StateChanged;
            public bool IsReady { get; private set; }
            public string LoadError => null;
            public bool ThrowOnDispose;
            public bool ThrowOnShow;
            public int MountCount;
            public int DisposeCount;
            public int ActivateCount;
            public void Mount(UIPluginDefinition definition, UIPluginContext context) => MountCount++;
            public void Show()
            {
                if (ThrowOnShow) throw new InvalidOperationException("show failure");
                IsReady = true;
                StateChanged?.Invoke();
            }
            public void Hide() { IsReady = false; StateChanged?.Invoke(); }
            public bool Activate(string action) { ActivateCount++; return IsReady; }
            public bool HandleBack() => IsReady;
            public void Tick() { }
            public void Dispose()
            {
                DisposeCount++;
                if (ThrowOnDispose) throw new InvalidOperationException("dispose failure");
            }
        }
    }
}
