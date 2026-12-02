using System;
using System.Collections.Generic;
using System.Reflection;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Providers;
using Com.Scheherazade.Common.Singleton;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class PuzzleLevelProviderActionTests
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance;

        private readonly List<Object> _owned = new List<Object>();
        private string _folder;
        private PuzzleLevelManager _manager;
        private PuzzleLevelStreamingAssetProvider _first;
        private PuzzleLevelStreamingAssetProvider _second;
        private Type _actions;
        private FieldInfo _singleton;
        private object _previousSingleton;

        [SetUp]
        public void SetUp()
        {
            _singleton = typeof(SingletonScriptableObject<PuzzleLevelManager>)
                .GetField("_instance", Flags);
            _previousSingleton = _singleton.GetValue(null);
            string name = "__PuzzleProviderActions_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            _folder = "Assets/" + name;
            _actions = typeof(Editor.PuzzleLevelSettingsProvider).Assembly.GetType(
                "Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.PuzzleLevelProviderActions", true);
            _manager = CreateAsset<PuzzleLevelManager>("Manager");
            _first = CreateAsset<PuzzleLevelStreamingAssetProvider>("First");
            _second = CreateAsset<PuzzleLevelStreamingAssetProvider>("Second");
            SetReferences(_first, _second);
            _singleton.SetValue(null, _previousSingleton);
        }

        [TearDown]
        public void TearDown()
        {
            _singleton?.SetValue(null, _previousSingleton);
            foreach (Object owned in _owned)
            {
                if (owned != null) Undo.ClearUndo(owned);
            }

            if (!string.IsNullOrEmpty(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }

            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                if (_owned[i] != null) Object.DestroyImmediate(_owned[i]);
            }

            _owned.Clear();
        }

        [Test]
        public void DetachTargetsTheDisplayedAssetNotTheFirstInstanceOfItsType()
        {
            Assert.That((bool)Call("Detach", _manager, _second), Is.True);
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first }));
            Assert.That(AssetDatabase.LoadAssetAtPath<Object>(_folder + "/Second.asset"), Is.EqualTo(_second));
        }

        [Test]
        public void DedicatedSettingsDisableRoutesTheExactDisplayedAsset()
        {
            var settings = Editor.PuzzleLevelSettingsProvider.CreateSettingsProvider();
            Type infoType = typeof(Editor.PuzzleLevelSettingsProvider).Assembly
                .GetType("Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.PuzzleLevelSettingsProvider");
            Type managerInfoType = infoType.GetField("_managerInfo", Flags).FieldType;
            object info = Activator.CreateInstance(managerInfoType);
            managerInfoType.GetField("AttachedAsset").SetValue(info, _manager);
            infoType.GetField("_managerInfo", Flags).SetValue(settings, info);
            infoType.GetMethod("EnsureProviderCache", Flags).Invoke(settings, null);
            var cache = (Dictionary<Type, List<ScriptableObject>>)infoType.GetField("_providerCache", Flags).GetValue(settings);
            Assert.That(cache[typeof(PuzzleLevelStreamingAssetProvider)], Is.EqualTo(new[] { _first, _second }));
            ScriptableObject displayed = cache[typeof(PuzzleLevelStreamingAssetProvider)][1];

            infoType.GetMethod("DisablePuzzleLevelProvider", Flags).Invoke(settings, new object[] { displayed });

            Assert.That(displayed, Is.EqualTo(_second));
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first }));
        }

        [Test]
        public void DetachPreservesUnrelatedNullSlotsAndRemovesRepeatedExactReferences()
        {
            SetReferences(_first, null, _second, null, _second);

            Call("Detach", _manager, _second);

            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first, null, null }));
        }

        [Test]
        public void StaleDetachDoesNotChangeConfiguration()
        {
            SetReferences(_first);
            Assert.That((bool)Call("Detach", _manager, _second), Is.False);
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first }));
        }

        [Test]
        public void AttachSupportsMultipleInstancesAndRejectsOnlyExactDuplicates()
        {
            SetReferences(_first);
            Assert.That((bool)Call("Attach", _manager, _second), Is.True);
            Assert.That((bool)Call("Attach", _manager, _second), Is.False);
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first, _second }));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TrashFailureLeavesExactOriginalOrderAndNullSlotsUntouched(bool throws)
        {
            SetReferences(_first, null, _second, _first);
            bool called = false;
            Func<string, bool> trash = path =>
            {
                called = true;
                Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first, null, _second, _first }));
                if (throws) throw new InvalidOperationException("fixture failure");
                return false;
            };
            object[] arguments = { _manager, _second, trash, null };

            Assert.That((bool)Call("TryDelete", arguments), Is.False);
            Assert.That(called, Is.True);
            Assert.That(arguments[3], Is.Not.Null);
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first, null, _second, _first }));
            Assert.That(AssetDatabase.LoadAssetAtPath<Object>(_folder + "/Second.asset"), Is.EqualTo(_second));
        }

        [Test]
        public void NestedDetachedWrapperPreventsDeletingItsSource()
        {
            PuzzleLevelCachedProvider inner = CreateAsset<PuzzleLevelCachedProvider>("Inner");
            PuzzleLevelCachedProvider outer = CreateAsset<PuzzleLevelCachedProvider>("Outer");
            SetWrapped(inner, _second);
            SetWrapped(outer, inner);
            bool called = false;
            object[] arguments = { _manager, _second, new Func<string, bool>(path => called = true), null };

            Assert.That((bool)Call("TryDelete", arguments), Is.False);
            Assert.That(called, Is.False);
            Assert.That(arguments[3].ToString(), Does.Contain("Inner.asset"));
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first, _second }));
        }

        [Test]
        public void AnotherManagerPreventsDeletingItsSource()
        {
            PuzzleLevelManager other = CreateAsset<PuzzleLevelManager>("OtherManager");
            WriteReferences(other, _second);
            var dependents = (List<string>)Call("FindDependents", _second, _manager);

            Assert.That(dependents, Does.Contain(_folder + "/OtherManager.asset"));
            Assert.That(dependents, Does.Not.Contain(_folder + "/Manager.asset"));
        }

        [Test]
        public void SubassetCannotTrashItsContainingAssetFile()
        {
            PuzzleLevelStreamingAssetProvider subasset = ScriptableObject.CreateInstance<PuzzleLevelStreamingAssetProvider>();
            subasset.name = "Subasset";
            _owned.Add(subasset);
            AssetDatabase.AddObjectToAsset(subasset, _first);
            AssetDatabase.SaveAssetIfDirty(_first);
            SetReferences(subasset);
            bool called = false;
            object[] arguments = { _manager, subasset, new Func<string, bool>(path => called = true), null };

            Assert.That((bool)Call("TryDelete", arguments), Is.False);
            Assert.That(called, Is.False);
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { subasset }));
        }

        [Test]
        public void StaleDeleteNeverCallsTrash()
        {
            SetReferences(_first);
            bool called = false;
            object[] arguments = { _manager, _second, new Func<string, bool>(path => called = true), null };

            Assert.That((bool)Call("TryDelete", arguments), Is.False);
            Assert.That(called, Is.False);
        }

        [Test]
        public void SuccessfulDeleteDetachesAndTargetsOnlyTheSelectedAsset()
        {
            string requestedPath = null;
            object[] arguments =
            {
                _manager,
                _second,
                new Func<string, bool>(path => { requestedPath = path; return true; }),
                null
            };

            Assert.That((bool)Call("TryDelete", arguments), Is.True);
            Assert.That(requestedPath, Is.EqualTo(_folder + "/Second.asset"));
            Assert.That(References(), Is.EqualTo(new ScriptableObject[] { _first }));
            Assert.That(arguments[3], Is.Null);
        }

        [Test]
        public void ReimportingReferenceContentChangesIdentityWithoutEditingTheTable()
        {
            string path = _folder + "/level.json";
            System.IO.File.WriteAllText(path, "{\"value\":1}");
            AssetDatabase.ImportAsset(path);
            TextAsset asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            PuzzleLevelReferenceTable table = CreateAsset<PuzzleLevelReferenceTable>("Table");
            using (SerializedObject serialized = new SerializedObject(table))
            {
                SerializedProperty entries = serialized.FindProperty("_entries");
                entries.arraySize = 1;
                SerializedProperty entry = entries.GetArrayElementAtIndex(0);
                entry.FindPropertyRelative("Id").stringValue = "level_1";
                entry.FindPropertyRelative("Asset").objectReferenceValue = asset;
                entry.FindPropertyRelative("DataType").intValue = 1;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            string before = table.GetContentHash("level_1");
            System.IO.File.WriteAllText(path, "{\"value\":2}");
            AssetDatabase.ImportAsset(path);

            Assert.That(table.GetContentHash("level_1"), Is.Not.EqualTo(before));
        }

        private T CreateAsset<T>(string name) where T : ScriptableObject
        {
            T asset = ScriptableObject.CreateInstance<T>();
            _owned.Add(asset);
            AssetDatabase.CreateAsset(asset, _folder + "/" + name + ".asset");
            return asset;
        }

        private void SetReferences(params ScriptableObject[] references)
            => WriteReferences(_manager, references);

        private static void WriteReferences(ScriptableObject manager, params ScriptableObject[] references)
        {
            using SerializedObject serialized = new SerializedObject(manager);
            SerializedProperty providers = serialized.FindProperty("initialProviders");
            providers.arraySize = references.Length;
            for (int i = 0; i < references.Length; i++)
            {
                providers.GetArrayElementAtIndex(i).objectReferenceValue = references[i];
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(manager);
        }

        private static void SetWrapped(PuzzleLevelCachedProvider wrapper, ScriptableObject source)
        {
            using SerializedObject serialized = new SerializedObject(wrapper);
            serialized.FindProperty("_wrappedProviderAsset").objectReferenceValue = source;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(wrapper);
        }

        private ScriptableObject[] References() => (ScriptableObject[])Call("GetReferences", _manager);

        private object Call(string method, params object[] arguments)
            => _actions.GetMethod(method, Flags).Invoke(null, arguments);
    }
}
