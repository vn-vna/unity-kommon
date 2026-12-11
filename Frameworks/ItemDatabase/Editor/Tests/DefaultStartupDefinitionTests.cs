using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    public sealed class DefaultStartupDefinitionTests
    {
        // These tests exercise discovery and schema preparation only; never call Bootstrap,
        // Awake, or a storage-backed initialization.
        private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        private Scene _scene;
        private ItemDefinition _definition;

        [SetUp]
        public void SetUp()
        {
            // Edit Mode Test Runner may already own an untitled active scene.
            // A preview scene is independent and never asks to save it.
            _scene = EditorSceneManager.NewPreviewScene();
            _definition = ScriptableObject.CreateInstance<ItemDefinition>();
            _definition.ItemId = "startup-item";
        }

        [TearDown]
        public void TearDown()
        {
            if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene);
            Object.DestroyImmediate(_definition);
        }

        [Test]
        public void NoActiveRootProviderLeavesLegacyPathUnbound()
        {
            AddProvider().enabled = false;
            var child = AddProvider();
            child.transform.SetParent(NewRoot().transform);
            var inactive = AddProvider();
            inactive.gameObject.SetActive(false);

            Assert.That(Resolve(), Is.Null);
            Assert.That(child.Calls + inactive.Calls, Is.Zero);
        }

        [Test]
        public void DecliningWithNullLeavesLegacyPathUnbound()
        {
            var provider = AddProvider();
            provider.Provides = false;
            provider.Definition = null;

            Assert.That(Resolve(), Is.Null);
            Assert.That(provider.Calls, Is.EqualTo(1));
        }

        [Test]
        public void ResolvesExactObjectAndMergesItIntoEachFreshBaseLookup()
        {
            var provider = AddProvider();
            Assert.That(Resolve(), Is.SameAs(_definition));
            Assert.That(provider.Calls, Is.EqualTo(1));
            provider.Definition = null;

            var root = NewRoot();
            root.SetActive(false);
            var director = root.AddComponent<ItemDatabaseDirector>();
            typeof(ItemDatabaseDirector).GetField("_defaultStartupDefinition", PrivateInstance)
                .SetValue(director, _definition);
            var merge = typeof(ItemDatabaseDirector).GetMethod("MergeDefaultStartupDefinition", PrivateInstance);
            for (int generation = 0; generation < 2; generation++)
            {
                var definitions = new Dictionary<string, ItemDefinition>(StringComparer.Ordinal)
                {
                    ["canonical"] = null
                };
                merge.Invoke(director, new object[] { definitions });
                Assert.That(definitions.Count, Is.EqualTo(2));
                Assert.That(definitions[_definition.ItemId], Is.SameAs(_definition));
            }
            Assert.That(provider.Calls, Is.EqualTo(1));
            Assert.That(director.HasDefaultStartupDefinition(_definition), Is.False,
                "Preparation alone does not certify schema admission.");

            var duplicate = new Dictionary<string, ItemDefinition> { [_definition.ItemId] = _definition };
            var error = Assert.Throws<TargetInvocationException>(() => merge.Invoke(director, new object[] { duplicate }));
            Assert.That(error.InnerException.Message, Does.Contain("already exists"));
            Assert.That(typeof(ItemDatabaseDirector).GetField("_defaultStartupError", PrivateInstance)
                .GetValue(director), Is.SameAs(error.InnerException));
        }

        [TestCase("false-with-definition")]
        [TestCase("null")]
        [TestCase("empty")]
        [TestCase("throw")]
        [TestCase("multiple")]
        [TestCase("editor-conflict")]
        public void RejectsInvalidOrConflictingProviders(string scenario)
        {
            var provider = AddProvider();
            switch (scenario)
            {
                case "false-with-definition": provider.Provides = false; break;
                case "null": provider.Definition = null; break;
                case "empty": _definition.ItemId = " "; break;
                case "throw": provider.Throws = true; break;
                case "multiple": AddProvider(); break;
                case "editor-conflict": NewRoot().AddComponent<EditorBindingProbe>(); break;
            }

            var error = Assert.Throws<TargetInvocationException>(() => Resolve());
            Assert.That(error.InnerException, Is.TypeOf<ItemDatabaseException>());
            Assert.That(provider.Calls, Is.EqualTo(scenario == "multiple" || scenario == "editor-conflict" ? 0 : 1));
        }

        [Test]
        public void PreparedChecksRequireExactIdentityAndRefuseCurrentOrStickyErrorsWithoutValidation()
        {
            var root = NewRoot();
            root.SetActive(false);
            var director = root.AddComponent<ItemDatabaseDirector>();
            var other = ScriptableObject.CreateInstance<ItemDefinition>();
            other.ItemId = _definition.ItemId;
            const string preference = ItemDatabaseDirector.EditorStartupSaveKeyPreference;
            const string key = "isolated";
            const string absent = "<absent>";
            string previous = SessionState.GetString(preference, absent);
            try
            {
                SessionState.EraseString(preference);
                SetDirectorField(director, "_defaultStartupDefinition", _definition);
                Assert.That(director.HasPreparedDefaultStartupDefinition(_definition), Is.True);
                Assert.That(director.HasPreparedDefaultStartupDefinition(other), Is.False);
                Assert.That(director.HasDefaultStartupDefinition(_definition), Is.False);
                SetDirectorField(director, "_defaultStartupError", new ItemDatabaseException("rejected"));
                Assert.That(director.HasPreparedDefaultStartupDefinition(_definition), Is.False);

                SetDirectorField(director, "_startupDefinition", _definition);
                SetDirectorField(director, "_startupSaveKey", key);
                Assert.That(director.HasPreparedStartupBinding(_definition, key), Is.True);
                Assert.That(director.HasPreparedStartupBinding(other, key), Is.False);
                Assert.That(director.HasPreparedStartupBinding(_definition, "ISOLATED"), Is.False);
                Assert.That(director.HasStartupBinding(_definition, key), Is.False);
                SessionState.SetString(preference, "mismatch");
                Assert.That(director.HasPreparedStartupBinding(_definition, key), Is.False);
                SetDirectorField(director, "_startupBindingError", new ItemDatabaseException("sticky mismatch"));
                SessionState.EraseString(preference);
                Assert.That(director.HasPreparedStartupBinding(_definition, key), Is.False);
            }
            finally
            {
                if (previous == absent) SessionState.EraseString(preference);
                else SessionState.SetString(preference, previous);
                Object.DestroyImmediate(other);
            }
        }

        private static void SetDirectorField(ItemDatabaseDirector director, string name, object value) =>
            typeof(ItemDatabaseDirector).GetField(name, PrivateInstance).SetValue(director, value);

        private ItemDefinition Resolve() => (ItemDefinition)typeof(ItemDatabaseDirector)
            .GetMethod("ResolveDefaultStartupDefinition", PrivateStatic).Invoke(null, new object[] { _scene });

        private GameObject NewRoot()
        {
            var root = new GameObject("Temporary Item Database Startup Test");
            SceneManager.MoveGameObjectToScene(root, _scene);
            return root;
        }

        private DefinitionProbe AddProvider()
        {
            var provider = NewRoot().AddComponent<DefinitionProbe>();
            provider.Definition = _definition;
            return provider;
        }

        public sealed class DefinitionProbe : MonoBehaviour, IItemDatabaseStartupDefinition
        {
            public ItemDefinition Definition;
            public bool Provides = true;
            public bool Throws;
            public int Calls;

            public bool TryGetItemDatabaseStartupDefinition(out ItemDefinition definition)
            {
                Calls++;
                if (Throws) throw new InvalidOperationException("Provider exception");
                definition = Definition;
                return Provides;
            }
        }

        public sealed class EditorBindingProbe : MonoBehaviour, IItemDatabaseStartupBinding
        {
            public bool TryGetItemDatabaseStartupBinding(out ItemDefinition definition, out string saveKey)
            {
                definition = null;
                saveKey = null;
                return false;
            }
        }
    }
}
