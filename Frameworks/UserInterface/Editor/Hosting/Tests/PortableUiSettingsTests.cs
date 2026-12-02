using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Editor.Tests
{
    public sealed class PortableUiSettingsTests
    {
        private const string GuidA = "0123456789abcdef0123456789abcdef";
        private static PortableUiSettingsData Valid() => new PortableUiSettingsData
        {
            preferredPackageGuid = GuidA,
            packages = new System.Collections.Generic.List<PortableUiPackageProfile>
            {
                new PortableUiPackageProfile { definitionGuid = GuidA, version = "1.2.3", bundleFile = "home.bundle" }
            }
        };

        private static string SavedDefinitionPath()
        {
            foreach (string guid in UnityEditor.AssetDatabase.FindAssets("t:UIPluginDefinition", new[] { "Assets" }))
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                var definition = UnityEditor.AssetDatabase.LoadAssetAtPath<UIPluginDefinition>(path);
                if (definition == null) continue;
                try { definition.Validate(); }
                catch (InvalidDataException) { continue; }
                return path;
            }
            Assert.Ignore("A valid saved plugin definition is required.");
            return null;
        }

        [Test]
        public void EmptySettingsAreReadOnlyDefaultsWithoutRegisteredPackages()
        {
            var session = new PortableUiSettingsSession("");
            Assert.That(session.Draft.packages, Is.Empty);
            Assert.That(session.IsDirty, Is.False);
            Assert.That(session.ExpectedRevision, Is.EqualTo(PortableUiSettingsSession.Hash("")));
            Assert.That(session.BaselineJson, Is.Empty);
        }

        [Test]
        public void RequiredDefaultIsAvailableWithoutAnEditAndNeverSharesMutableProfileState()
        {
            PortableUiPackageProfile required = Valid().packages[0];
            var session = new PortableUiSettingsSession("", required);
            Assert.That(session.Draft.packages, Has.Count.EqualTo(1));
            Assert.That(session.IsDirty, Is.False);
            Assert.That(session.BaselineJson, Is.Empty);
            Assert.That(session.ExpectedRevision, Is.EqualTo(PortableUiSettingsSession.Hash("")));
            session.Draft.packages[0].version = "2.0.0";
            Assert.That(required.version, Is.EqualTo("1.2.3"));
            Assert.That(session.IsDirty, Is.True);
            session.Revert("");
            Assert.That(session.Draft.packages[0].version, Is.EqualTo("1.2.3"));
        }

        [Test]
        public void DefaultDiscoveryPreservesSavedAndIncompleteSessionProfileFieldsWithoutDuplicates()
        {
            PortableUiPackageProfile required = Valid().packages[0];
            var saved = Valid();
            saved.packages[0].version = "4.5.6";
            saved.packages[0].bundleFile = "custom-private.bundle";
            string json = JsonUtility.ToJson(saved);
            var session = new PortableUiSettingsSession(json, required);
            Assert.That(session.IsDirty, Is.False);
            Assert.That(session.Draft.packages, Has.Count.EqualTo(1));
            Assert.That(session.Draft.packages[0].bundleFile, Is.EqualTo("custom-private.bundle"));
            saved.packages[0].version = "unfinished/";
            session.RestoreDraft(JsonUtility.ToJson(saved));
            Assert.That(session.Draft.packages[0].version, Is.EqualTo("unfinished/"));
            Assert.That(session.Draft.packages, Has.Count.EqualTo(1));
            Assert.That(session.IsDirty, Is.True);
        }

        [Test]
        public void RestoringAnOlderEmptyDraftStillIncludesTheApplicationDefaultWithoutSaving()
        {
            var session = new PortableUiSettingsSession("", Valid().packages[0]);
            session.RestoreDraft(JsonUtility.ToJson(new PortableUiSettingsData()));
            Assert.That(session.Draft.packages, Has.Count.EqualTo(1));
            Assert.That(session.IsDirty, Is.False);
        }

        [Test]
        public void ShippedPublicationRejectsOptionalAndTestOnlyProfilesBeforeAuthoringPreparation()
        {
            string path = SavedDefinitionPath();
            int prepared = 0;
            using (PortableUiPackageActions.RegisterDefaultPackage(path, "default.bundle", "../artifacts/not-published"))
            using (PortableUiPackageActions.RegisterAuthoringPreparation(path, () => prepared++))
            {
                var settings = Valid();
                Assert.Throws<InvalidOperationException>(() => PortableUiPackageActions.BuildShippedDefault(settings, settings.packages[0], UnityEditor.BuildTarget.StandaloneWindows64));
                PortableUiPackageProfile profile = PortableUiPackageActions.DefaultProfile;
                profile.testOnly = true;
                settings.preferredPackageGuid = null;
                settings.packages.Clear();
                settings.packages.Add(profile);
                Assert.Throws<InvalidOperationException>(() => PortableUiPackageActions.BuildShippedDefault(settings, profile, UnityEditor.BuildTarget.StandaloneWindows64));
                Assert.That(prepared, Is.Zero);
            }
        }

        [Test]
        public void DefaultRegistrationIsScopedAndItsShippedArtifactIsNotAPrivateBuild()
        {
            string definitionPath = SavedDefinitionPath();
            var previous = PortableUiPackageActions.DefaultPackage;
            string folder = Path.Combine(Path.GetTempPath(), "opencode", "PortableUiDefault-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                using (PortableUiPackageActions.RegisterDefaultPackage(definitionPath, "default.bundle", folder))
                {
                    PortableUiPackageProfile profile = PortableUiPackageActions.DefaultProfile;
                    var settings = new PortableUiSettingsData();
                    settings.packages.Add(profile);
                    string targetFolder = PortableUiPackageActions.ShippedOutputFolder("StandaloneWindows64");
                    Directory.CreateDirectory(targetFolder);
                    string bundle = Path.Combine(targetFolder, "default.bundle");
                    string catalog = Path.Combine(targetFolder, "default.json");
                    File.WriteAllText(bundle, "proof");
                    File.WriteAllText(catalog, "proof");
                    var artifact = new PortableUiArtifact
                    {
                        definitionGuid = profile.definitionGuid, version = profile.version, target = "StandaloneWindows64",
                        inputHash = "proof", bundlePath = bundle, catalogPath = catalog, shippedDefault = true
                    };
                    Assert.That(PortableUiPackageActions.IsDefaultPackage(profile), Is.True);
                    Assert.That(PortableUiPackageActions.IsCurrent(artifact, settings, profile, "proof", artifact.target), Is.True);
                    artifact.catalogPath = Path.Combine(folder, "default.json");
                    File.WriteAllText(artifact.catalogPath, "legacy");
                    Assert.That(PortableUiPackageActions.IsCurrent(artifact, settings, profile, "proof", artifact.target), Is.False,
                        "An old flat catalog cannot make a platform artifact current.");
                    File.Delete(artifact.catalogPath);
                    artifact.catalogPath = catalog;
                    Assert.That(PortableUiPackageActions.IsCurrent(artifact, settings, profile, "proof", "Android"), Is.False);
                    Assert.That(PortableUiPackageActions.ShippedOutputFolder("Android"), Is.Not.EqualTo(targetFolder));
                    artifact.shippedDefault = false;
                    Assert.That(PortableUiPackageActions.IsCurrent(artifact, settings, profile, "proof", artifact.target), Is.False);
                    File.Delete(bundle);
                    File.Delete(catalog);
                    Directory.Delete(targetFolder);
                }
                Assert.That(PortableUiPackageActions.DefaultPackage, Is.SameAs(previous));
            }
            finally
            {
                foreach (string file in Directory.GetFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
        }

        [Test]
        public void DraftChangesNeverMutateSavedInputAndRevertRestoresIt()
        {
            string saved = JsonUtility.ToJson(Valid());
            var session = new PortableUiSettingsSession(saved);
            session.Draft.packages[0].version = "2.0.0";
            Assert.That(session.IsDirty, Is.True);
            Assert.That(PortableUiSettingsData.Parse(saved).packages[0].version, Is.EqualTo("1.2.3"));
            session.Revert(saved);
            Assert.That(session.IsDirty, Is.False);
            Assert.That(session.Draft.packages[0].version, Is.EqualTo("1.2.3"));
        }

        [Test]
        public void RevisionGuardRetainsDraftWhenSavedFileChangesElsewhere()
        {
            string saved = JsonUtility.ToJson(Valid());
            var session = new PortableUiSettingsSession(saved);
            session.Draft.packages[0].version = "2.0.0";
            var external = Valid();
            external.outputRoot = "../artifacts/other";
            Assert.That(session.IsStale(JsonUtility.ToJson(external)), Is.True);
            Assert.That(session.Draft.packages[0].version, Is.EqualTo("2.0.0"));
            Assert.That(session.BaselineJson, Is.EqualTo(saved));
        }

        [Test]
        public void SessionRestorationRetainsInvalidFieldEditsButApplyValidationRejectsThem()
        {
            var first = new PortableUiSettingsSession(JsonUtility.ToJson(Valid()));
            first.Draft.packages[0].version = "../unfinished";
            var restored = new PortableUiSettingsSession(first.BaselineJson);
            restored.RestoreDraft(JsonUtility.ToJson(first.Draft));
            Assert.That(restored.Draft.packages[0].version, Is.EqualTo("../unfinished"));
            Assert.That(restored.IsDirty, Is.True);
            Assert.Throws<InvalidDataException>(() => restored.Draft.Validate());
        }

        [TestCase("../outside")]
        [TestCase("..")]
        [TestCase("foo/bar")]
        [TestCase("foo\\bar")]
        [TestCase("foo:bar")]
        [TestCase("")]
        public void TraversalAndMalformedOutputSegmentsAreRejected(string version)
        {
            var data = Valid();
            data.packages[0].version = version;
            Assert.Throws<InvalidDataException>(() => data.Validate());
        }

        [Test]
        public void TestOnlyPackageCannotBecomePreferred()
        {
            var data = Valid();
            data.packages[0].testOnly = true;
            Assert.Throws<InvalidDataException>(() => data.Validate());
        }

        [Test]
        public void DuplicateOrMissingRegistrationCannotBeSaved()
        {
            var data = Valid();
            data.packages.Add(data.packages[0]);
            Assert.Throws<InvalidDataException>(() => data.Validate());
            data.packages.Clear();
            Assert.Throws<InvalidDataException>(() => data.Validate());
        }

        [TestCase("Assets")]
        [TestCase("Assets/StreamingAssets/UI")]
        [TestCase("Packages")]
        [TestCase("ProjectSettings")]
        [TestCase("Library")]
        [TestCase("Temp")]
        public void NativeBuildOutputsCannotOverwriteProjectInputsOrCaches(string root)
        {
            var data = Valid();
            data.outputRoot = root;
            Assert.Throws<InvalidOperationException>(() => PortableUiPackageActions.OutputFolder(data, "test.ui", "1.0.0", "StandaloneWindows64"));
        }

        [Test]
        public void OutputIsNamespacedByPluginVersionAndTargetWithoutSwitchingTarget()
        {
            var data = Valid();
            string target = UnityEditor.EditorUserBuildSettings.activeBuildTarget.ToString();
            string path = PortableUiPackageActions.OutputFolder(data, "test.ui", "1.2.3", "StandaloneWindows64");
            Assert.That(path.Replace('\\', '/'), Does.EndWith("/test.ui/1.2.3/StandaloneWindows64"));
            Assert.That(UnityEditor.EditorUserBuildSettings.activeBuildTarget.ToString(), Is.EqualTo(target));
        }

        [Test]
        public void MissingDefinitionIsAnActionableInspectionResultNotAReadyPlugin()
        {
            PortableUiInspection result = PortableUiPackageActions.Inspect(null);
            Assert.That(result.Valid, Is.False);
            Assert.That(result.Issues, Has.Count.EqualTo(1));
            Assert.That(result.Contents, Is.Empty);
        }

        [Test]
        public void InvalidUnsavedDefinitionIsReportedWithoutCreatingNativeResources()
        {
            var definition = ScriptableObject.CreateInstance<UIPluginDefinition>();
            try
            {
                PortableUiInspection result = PortableUiPackageActions.Inspect(definition);
                Assert.That(result.Valid, Is.False);
                Assert.That(result.Issues.Count, Is.GreaterThanOrEqualTo(1));
                Assert.That(UILuaRuntime.LiveEnvironmentCount, Is.Zero);
                Assert.That(UIPluginPackage.PendingLoadCount, Is.Zero);
            }
            finally { Object.DestroyImmediate(definition); }
        }

        [Test]
        public void LooseAuthoringSourceInvalidatesArtifactFingerprintWithoutPreparingOrMutatingAssets()
        {
            string[] definitions = UnityEditor.AssetDatabase.FindAssets("t:UIPluginDefinition", new[] { "Assets" });
            if (definitions.Length == 0) Assert.Ignore("No saved plugin authoring asset is installed in this project.");
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath(definitions[0]);
            UIPluginDefinition definition = UnityEditor.AssetDatabase.LoadAssetAtPath<UIPluginDefinition>(path);
            string directory = Path.Combine(Path.GetTempPath(), "opencode", "PortableUiFingerprint-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string source = Path.Combine(directory, "controller.lua");
            int preparations = 0;
            try
            {
                File.WriteAllText(source, "first");
                using (PortableUiPackageActions.RegisterAuthoringPreparation(path, () => preparations++, source))
                {
                    PortableUiInspection first = PortableUiPackageActions.Inspect(definition);
                    File.WriteAllText(source, "second");
                    PortableUiInspection second = PortableUiPackageActions.Inspect(definition);
                    Assert.That(second.AssetDependencyHash, Is.EqualTo(first.AssetDependencyHash));
                    Assert.That(second.InputHash, Is.Not.EqualTo(first.InputHash));
                    Assert.That(preparations, Is.Zero, "Inspection must never capture/save generated source assets.");
                }
            }
            finally
            {
                File.Delete(source);
                Directory.Delete(directory);
            }
        }

        [Test]
        public void PageFactoryRegistersExactRequestedProjectSettingsPath()
        {
            UnityEditor.SettingsProvider provider = PortableUiSettingsProvider.CreateSettingsProvider();
            Assert.That(provider.settingsPath, Is.EqualTo("Project/Portable UI"));
            Assert.That(provider.scope, Is.EqualTo(UnityEditor.SettingsScope.Project));
            Assert.That(provider.keywords, Does.Contain("Lua"));
        }

        [Test]
        public void UnsupportedSettingsSchemaFailsClosed()
        {
            Assert.Throws<InvalidDataException>(() => PortableUiSettingsData.Parse("{\"schemaVersion\":99,\"packages\":[]}"));
            Assert.Throws<InvalidDataException>(() => PortableUiSettingsData.Parse(new string('x', 131073)));
        }

        [Test]
        public void PrivateStoreOpeningCreatesNothingAndCommitSupportsUndoRedo()
        {
            string folder = Path.Combine(Path.GetTempPath(), "opencode", "PortableUiSettingsTests-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, "settings.json");
            PortableUiSettingsStore store = PortableUiSettingsStore.Open(path);
            try
            {
                Assert.That(Directory.Exists(folder), Is.False);
                string revision = store.Revision;
                store.Commit(Valid(), revision);
                UnityEditor.Undo.FlushUndoRecordObjects();
                Assert.That(PortableUiSettingsData.Parse(File.ReadAllText(path)).packages.Count, Is.EqualTo(1));
                UnityEditor.Undo.PerformUndo();
                Assert.That(PortableUiSettingsData.Parse(File.ReadAllText(path)).packages, Is.Empty);
                UnityEditor.Undo.PerformRedo();
                Assert.That(PortableUiSettingsData.Parse(File.ReadAllText(path)).packages.Count, Is.EqualTo(1));
            }
            finally
            {
                store.Dispose();
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(folder)) Directory.Delete(folder);
            }
        }

        [Test]
        public void PrivateStoreRejectsConflictingApplyAndUndoWithoutOverwritingExternalWork()
        {
            string folder = Path.Combine(Path.GetTempPath(), "opencode", "PortableUiSettingsTests-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, "settings.json");
            PortableUiSettingsStore store = PortableUiSettingsStore.Open(path);
            try
            {
                string revision = store.Revision;
                store.Commit(Valid(), revision);
                UnityEditor.Undo.FlushUndoRecordObjects();
                var external = Valid();
                external.outputRoot = "../artifacts/external-owner";
                string bytes = JsonUtility.ToJson(external);
                File.WriteAllText(path, bytes);
                Assert.Throws<InvalidOperationException>(() => store.Commit(Valid(), revision));
                UnityEditor.Undo.PerformUndo();
                Assert.That(File.ReadAllText(path), Is.EqualTo(bytes));
                Assert.That(store.LastError, Does.Contain("External"));
            }
            finally
            {
                store.Dispose();
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(folder)) Directory.Delete(folder);
            }
        }

        [Test]
        public void ProfileBudgetIsBounded()
        {
            var data = new PortableUiSettingsData();
            for (int index = 0; index < 65; index++) data.packages.Add(new PortableUiPackageProfile());
            Assert.Throws<InvalidDataException>(() => data.Validate());
        }
    }
}
