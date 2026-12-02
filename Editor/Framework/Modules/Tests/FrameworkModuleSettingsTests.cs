using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.Editor.Tests
{
    public sealed class FrameworkModuleSettingsTests
    {
        private static IEnumerable<string> ModuleIds => FrameworkModuleSettings.Modules.Select(module => module.Id);

        [TestCaseSource(nameof(ModuleIds))]
        public void DefaultOnAndReversibleWithoutTouchingOtherSymbols(string id)
        {
            const string existing = "UNRELATED_A;UNITY_PURCHASING;UNRELATED_B";
            FrameworkModuleDefinition module = FrameworkModuleSettings.Find(id);
            Assert.That(FrameworkModuleSettings.IsEnabled(module, FrameworkModuleSettings.ParseDefines(existing)), Is.True);

            string disabled = FrameworkModuleSettings.ChangeDefines(existing, id, false);
            HashSet<string> values = FrameworkModuleSettings.ParseDefines(disabled);
            Assert.That(values.Contains(module.DisableSymbol), Is.True);
            Assert.That(values.IsSupersetOf(FrameworkModuleSettings.ParseDefines(existing)), Is.True);
            Assert.That(FrameworkModuleSettings.IsEnabled(module, values), Is.False);
            string restored = FrameworkModuleSettings.ChangeDefines(disabled, id, true);
            Assert.That(FrameworkModuleSettings.ParseDefines(restored).SetEquals(FrameworkModuleSettings.ParseDefines(existing)), Is.True);
        }

        [TestCase("GRID_SYSTEM", "SAND_ENGINE")]
        [TestCase("HAPTICS", "USER_INTERFACE")]
        [TestCase("ITEM_DATABASE", "ECONOMY")]
        public void RequirementExcludesDependentWithoutChangingItsOwnPreference(string requirement, string dependent)
        {
            string disabled = FrameworkModuleSettings.ChangeDefines("OTHER", requirement, false);
            HashSet<string> values = FrameworkModuleSettings.ParseDefines(disabled);
            Assert.That(FrameworkModuleSettings.IsEnabled(FrameworkModuleSettings.Find(dependent), values), Is.False);
            Assert.That(values.Contains(FrameworkModuleSettings.Find(dependent).DisableSymbol), Is.False);
            Assert.That(FrameworkModuleSettings.GetAffected("OTHER", disabled).Select(module => module.Id),
                Is.EquivalentTo(new[] { requirement, dependent }));
            string restored = FrameworkModuleSettings.ChangeDefines(disabled, dependent, true);
            Assert.That(FrameworkModuleSettings.ParseDefines(restored).SetEquals(new[] { "OTHER" }), Is.True);
        }

        [Test]
        public void EnablingRequirementDoesNotOverrideExplicitlyDisabledDependent()
        {
            string disabled = FrameworkModuleSettings.ChangeDefines("", "HAPTICS", false);
            disabled = FrameworkModuleSettings.ChangeDefines(disabled, "USER_INTERFACE", false);
            string restored = FrameworkModuleSettings.ChangeDefines(disabled, "HAPTICS", true);
            Assert.That(FrameworkModuleSettings.IsEnabled(FrameworkModuleSettings.Find("USER_INTERFACE"),
                FrameworkModuleSettings.ParseDefines(restored)), Is.False);
        }

        [Test]
        public void NoOpPreservesOriginalStringAndParsingIsOrdinal()
        {
            const string current = " Z ;a;Z;;";
            Assert.That(FrameworkModuleSettings.ChangeDefines(current, "SOUND", true), Is.EqualTo(current));
            Assert.That(FrameworkModuleSettings.ParseDefines("a;A;a; ;"), Is.EquivalentTo(new[] { "a", "A" }));
            Assert.Throws<ArgumentException>(() => FrameworkModuleSettings.ChangeDefines(current, "NOT_A_MODULE", false));
        }

        [Test]
        public void CatalogHasUniqueIdsSymbolsAssembliesAndSettingsPaths()
        {
            var modules = FrameworkModuleSettings.Modules;
            Assert.That(modules.Count, Is.EqualTo(16));
            Assert.That(modules.Select(module => module.Id).Distinct().Count(), Is.EqualTo(modules.Count));
            Assert.That(modules.Select(module => module.DisableSymbol).Distinct().Count(), Is.EqualTo(modules.Count));
            Assert.That(modules.Select(module => module.RuntimeAssembly).Distinct().Count(), Is.EqualTo(modules.Count));
            Assert.That(modules.Select(module => module.SettingsPath).Distinct().Count(), Is.EqualTo(modules.Count));
        }

        [Test]
        public void PreviousItemSystem_IsNotRegisteredOrLoaded()
        {
            Assert.Throws<ArgumentException>(() => FrameworkModuleSettings.Find("ITEM_SYSTEM"));
            Assert.That(AppDomain.CurrentDomain.GetAssemblies()
                .Any(assembly => assembly.GetName().Name == "Com.Scheherazade.ItemSystem"), Is.False);
        }

        [Test]
        public void StaleTargetOrDefinitionsNeverChangePlayerSettings()
        {
            var target = FrameworkModuleSettings.ActiveTarget;
            string before = PlayerSettings.GetScriptingDefineSymbols(target);
            Assert.Throws<InvalidOperationException>(() => FrameworkModuleSettings.ApplyChange(
                "SOUND", false, UnityEditor.Build.NamedBuildTarget.Unknown, before));
            Assert.Throws<InvalidOperationException>(() => FrameworkModuleSettings.ApplyChange(
                "SOUND", false, target, before + ";FRAMEWORK_TEST_STALE_EXPECTATION"));
            Assert.That(PlayerSettings.GetScriptingDefineSymbols(target), Is.EqualTo(before));
        }

        [Test]
        public void NoOpApplyDoesNotWriteSettingsOrRequestCompilation()
        {
            var target = FrameworkModuleSettings.ActiveTarget;
            string before = PlayerSettings.GetScriptingDefineSymbols(target);
            bool enabled = FrameworkModuleSettings.IsEnabled(FrameworkModuleSettings.Find("SOUND"),
                FrameworkModuleSettings.ParseDefines(before));
            Assert.That(FrameworkModuleSettings.ApplyChange("SOUND", enabled, target, before), Is.False);
            Assert.That(PlayerSettings.GetScriptingDefineSymbols(target), Is.EqualTo(before));
        }

        [Test]
        public void BatchedChangesPreviewAllDependenciesWithoutWriting()
        {
            const string before = "UNRELATED;UNITY_PURCHASING";
            string draft = FrameworkModuleSettings.ChangeDefines(before, "GRID_SYSTEM", false);
            draft = FrameworkModuleSettings.ChangeDefines(draft, "ITEM_DATABASE", false);
            Assert.That(FrameworkModuleSettings.GetAffected(before, draft).Select(module => module.Id),
                Is.EquivalentTo(new[] { "GRID_SYSTEM", "SAND_ENGINE", "ITEM_DATABASE", "ECONOMY" }));
            Assert.That(FrameworkModuleSettings.ParseDefines(draft), Is.SupersetOf(FrameworkModuleSettings.ParseDefines(before)));
        }

        [Test]
        public void BatchApplyRejectsStaleTargetBaseAndUnrelatedSymbolChanges()
        {
            var target = FrameworkModuleSettings.ActiveTarget;
            string before = PlayerSettings.GetScriptingDefineSymbols(target);
            string draft = FrameworkModuleSettings.ChangeDefines(before, "SOUND", false);
            Assert.Throws<InvalidOperationException>(() => FrameworkModuleSettings.ApplyChanges(
                draft, UnityEditor.Build.NamedBuildTarget.Unknown, before));
            Assert.Throws<InvalidOperationException>(() => FrameworkModuleSettings.ApplyChanges(
                draft, target, before + ";FRAMEWORK_TEST_STALE_EXPECTATION"));
            Assert.Throws<InvalidOperationException>(() => FrameworkModuleSettings.ApplyChanges(
                draft + ";FRAMEWORK_TEST_UNRELATED_CHANGE", target, before));
            Assert.That(PlayerSettings.GetScriptingDefineSymbols(target), Is.EqualTo(before));
        }

        [Test]
        public void NoOpBatchDoesNotWriteSettingsOrRequestCompilation()
        {
            var target = FrameworkModuleSettings.ActiveTarget;
            string before = PlayerSettings.GetScriptingDefineSymbols(target);
            Assert.That(FrameworkModuleSettings.ApplyChanges(before, target, before), Is.False);
            Assert.That(PlayerSettings.GetScriptingDefineSymbols(target), Is.EqualTo(before));
        }

        [TestCaseSource(nameof(ModuleIds))]
        public void EachModuleRuntimeBoundaryHasItsOwnGuard(string id)
        {
            FrameworkModuleDefinition module = FrameworkModuleSettings.Find(id);
            string[] paths = AssetDatabase.FindAssets("t:AssemblyDefinitionAsset")
                .Select(AssetDatabase.GUIDToAssetPath).ToArray();
            Definition definition = paths.Select(path => JsonUtility.FromJson<Definition>(File.ReadAllText(path)))
                .Single(item => item.name == module.RuntimeAssembly);
            Assert.That(definition.defineConstraints, Does.Contain("!" + module.DisableSymbol));
        }

        [Test]
        public void MasterAssemblyRemainsIndependentAndChildPagesMatchCompiledState()
        {
            Assert.That(typeof(FrameworkSettingsProvider).Assembly.GetReferencedAssemblies()
                .Any(assembly => assembly.Name.StartsWith("Com.Scheherazade.", StringComparison.Ordinal)), Is.False);
            SettingsProvider[] pages = FrameworkSettingsProvider.CreateModulePages();
            foreach (FrameworkModuleDefinition module in FrameworkModuleSettings.Modules)
            {
                bool expectedPage = module.HasSettingsProvider && !FrameworkSettingsProvider.IsCompiled(module);
                Assert.That(pages.Count(page => page.settingsPath == module.SettingsPath), Is.EqualTo(expectedPage ? 1 : 0));
                Assert.That(FrameworkSettingsProvider.DisabledMessage(module),
                    Is.EqualTo(module.DisplayName.ToUpperInvariant() + " IS DISABLED"));
            }
        }

        [Test]
        public void ExistingEditorFrameworkHelpersKeepTheirOriginalAssembly()
        {
            foreach (string relativePath in new[]
                     {
                         "Assets/EditorAssetStore.cs", "Assets/SettingsAssetDefinition.cs",
                         "Binding/SerializedBindingSession.cs", "State/EditorStateStore.cs"
                     })
            {
                string owner = UnityEditor.Compilation.CompilationPipeline.GetAssemblyNameFromScriptPath(
                    "Assets/Plugins/Scheherazade/Editor/Framework/" + relativePath);
                Assert.That(Path.GetFileNameWithoutExtension(owner), Is.EqualTo("Com.Scheherazade.Editor"), relativePath);
            }
        }

        [Test]
        public void ConfiguredStateMatchesLoadedRuntimeAndExcludedCodeHasNoBootstrap()
        {
            HashSet<string> defines = FrameworkModuleSettings.ParseDefines(
                PlayerSettings.GetScriptingDefineSymbols(FrameworkModuleSettings.ActiveTarget));
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (FrameworkModuleDefinition module in FrameworkModuleSettings.Modules)
            {
                bool enabled = FrameworkModuleSettings.IsEnabled(module, defines);
                Assert.That(FrameworkSettingsProvider.IsCompiled(module), Is.EqualTo(enabled), module.DisplayName);
                if (enabled) continue;
                Assert.That(assemblies.Any(assembly => assembly.GetName().Name == module.RuntimeAssembly), Is.False);
                Assert.That(assemblies.Any(assembly => assembly.GetName().Name == module.RuntimeAssembly + ".Editor"), Is.False);
            }

            if (defines.Contains(FrameworkModuleSettings.Find("PUZZLE_LEVELS").DisableSymbol))
            {
                Assert.That(assemblies.Select(assembly => assembly.GetType(
                    "Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Validation.PuzzleLevelValidationService"))
                    .Any(type => type != null), Is.False);
            }
        }

        [Test]
        public void EveryReferencedFrameworkConstraintPropagatesToItsConsumers()
        {
            var definitions = AssetDatabase.FindAssets("t:AssemblyDefinitionAsset")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(path => new { Path = path, Definition = JsonUtility.FromJson<Definition>(File.ReadAllText(path)) })
                .ToDictionary(item => item.Definition.name, StringComparer.Ordinal);
            foreach (var item in definitions.Values)
            {
                foreach (string reference in item.Definition.references ?? Array.Empty<string>())
                {
                    string dependencyName = reference;
                    if (reference.StartsWith("GUID:", StringComparison.Ordinal))
                    {
                        string path = AssetDatabase.GUIDToAssetPath(reference.Substring(5));
                        if (string.IsNullOrEmpty(path)) continue;
                        dependencyName = JsonUtility.FromJson<Definition>(File.ReadAllText(path)).name;
                    }

                    if (!definitions.TryGetValue(dependencyName, out var dependency)) continue;
                    foreach (string guard in dependency.Definition.defineConstraints ?? Array.Empty<string>())
                    {
                        if (!guard.StartsWith("!SCHEHERAZADE_DISABLE_", StringComparison.Ordinal)) continue;
                        Assert.That(item.Definition.defineConstraints ?? Array.Empty<string>(), Does.Contain(guard), item.Path);
                    }
                }
            }
        }

        [Serializable]
        private sealed class Definition
        {
            public string name;
            public string[] references;
            public string[] defineConstraints;
        }
    }
}
