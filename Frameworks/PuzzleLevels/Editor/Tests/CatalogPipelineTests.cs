using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.AsyncResourceLoader;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class CatalogPipelineTests
    {
        private string _root;
        public static IEnumerable<int> OmissionMasks => Enumerable.Range(0, 32);

        [SetUp]
        public void SetUp()
        {
            _root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/puzzlelevels/test-runs", Guid.NewGuid().ToString("N"), "Project"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            // An isolated per-test artifact directory, never a project asset or user checkout.
            string owned = Path.GetDirectoryName(_root);
            if (Directory.Exists(owned)) Directory.Delete(owned, true);
        }

        [Serializable]
        public sealed class FixtureCollector : CatalogCollector
        {
            public string resourceId = "fixture";
            public string resourcePath = "fixture.json";
            public override Task<IReadOnlyList<CatalogArtifact>> CollectAsync(CatalogPipelineContext context)
                => Task.FromResult<IReadOnlyList<CatalogArtifact>>(new[] { new CatalogArtifact(resourceId, resourcePath, Encoding.UTF8.GetBytes("{\"v\":1}"), DataType.Text) });
        }

        [Serializable]
        public sealed class FailingPublisher : CatalogUploader
        {
            private int _writes;
            public override CatalogPublishTrigger Trigger => CatalogPublishTrigger.Manual;
            public override IReadOnlyList<CatalogDelivery> Plan(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> files)
                => files.Reverse().Select(file => new CatalogDelivery(file, "fixture:/" + file.Path, file.Path, this)).ToArray();
            public override Task<string> PublishAsync(CatalogDelivery delivery, CancellationToken token)
            {
                if (++_writes == 2) throw new IOException("Fixture transport failed.");
                Assert.That(delivery.Artifact.IsCatalog, Is.False, "Host must write payloads before any catalog even for custom uploaders.");
                return Task.FromResult("accepted");
            }
        }

        private static PuzzleLevelCatalog Fixture(string id = "fixture-catalog") => new PuzzleLevelCatalog
        {
            id = id,
            collectors = new List<CatalogPluginEntry> { new CatalogPluginEntry(new FixtureCollector()) },
            validators = new List<CatalogPluginEntry> { new CatalogPluginEntry(new CatalogJsonValidator()) },
            transformers = new List<CatalogPluginEntry> { new CatalogPluginEntry(new CatalogGZipTransformer()) },
            packers = new List<CatalogPluginEntry> { new CatalogPluginEntry(new LooseCatalogPacker { payloadPaths = "TestPayloads/{branch}/{id}{ext}" }) },
            uploaders = new List<CatalogPluginEntry> { new CatalogPluginEntry(new StreamingAssetsCatalogPublisher()) }
        };

        private Task<CatalogCollectionPlan> Prepare(params PuzzleLevelCatalog[] catalogs)
            => CatalogPipeline.PrepareAsync(catalogs, _root, "fixture-settings", CancellationToken.None);

        [TestCaseSource(nameof(OmissionMasks))]
        public async Task AllOptionalStageCombinationsAreValid(int mask)
        {
            PuzzleLevelCatalog catalog = Fixture();
            for (int index = 0; index < 5; index++) if ((mask & (1 << index)) == 0) catalog.GetStage((CatalogStage)index).Clear();
            CatalogCollectionPlan plan = await Prepare(catalog);
            Assert.That(plan.IsValid, Is.True, string.Join("; ", plan.Catalogs[0].Errors));
            Assert.That(plan.Catalogs[0].Trace.Count, Is.EqualTo(5));
            if ((mask & 1) == 0) Assert.That(plan.Deliveries, Is.Empty);
            if ((mask & 8) == 0) Assert.That(plan.Catalogs[0].Outputs, Is.Empty);
            if ((mask & 16) == 0) Assert.That(plan.Deliveries, Is.Empty);
            if ((mask & 17) == 17 && (mask & 8) == 0) Assert.That(plan.Deliveries.Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task EmptyCollectionAndDisabledNullPluginsDoNothing()
        {
            Assert.That((await Prepare()).IsValid, Is.True);
            var catalog = new PuzzleLevelCatalog();
            catalog.collectors.Add(new CatalogPluginEntry { enabled = false });
            Assert.That((await Prepare(catalog)).IsValid, Is.True);
            catalog.collectors[0].enabled = true;
            Assert.That((await Prepare(catalog)).IsValid, Is.False);
        }

        [Test]
        public async Task ArtifactBytesAreImmutableAndFinalHashesPopulateCatalog()
        {
            CatalogCollectionPlan plan = await Prepare(Fixture());
            CatalogPlan catalog = plan.Catalogs.Single();
            CatalogArtifact file = catalog.Outputs.First(item => !item.IsCatalog);
            byte[] copy = file.ReadBytes();
            copy[0] ^= 0xFF;
            Assert.That(CatalogPaths.Hash(file.ReadBytes()), Is.EqualTo(file.Hash));
            Assert.That(catalog.Inputs[0].Hash, Is.Not.EqualTo(file.Hash));
            string manifest = Encoding.UTF8.GetString(catalog.Outputs.Single(item => item.IsCatalog).ReadBytes());
            StringAssert.Contains(file.Hash, manifest);
            StringAssert.Contains(file.Path, manifest);
        }

        [Test]
        public async Task NoTransformerPreservesExactBytesAndNoPackerFallsBackToArtifacts()
        {
            PuzzleLevelCatalog catalog = Fixture();
            catalog.transformers.Clear();
            catalog.packers.Clear();
            CatalogCollectionPlan plan = await Prepare(catalog);
            Assert.That(plan.Deliveries.Single().Artifact.ReadBytes(), Is.EqualTo(plan.Catalogs[0].Inputs[0].ReadBytes()));
            ((CatalogUploader)catalog.uploaders[0].plugin).input = CatalogUploadInput.PackedOutputs;
            Assert.That((await Prepare(catalog)).Deliveries, Is.Empty);
        }

        [Test]
        public async Task CatalogStagingIsIndependentButFinalDestinationsConflict()
        {
            PuzzleLevelCatalog first = Fixture("first"), second = Fixture("second");
            Assert.That((await Prepare(first, second)).IsValid, Is.False);
            first.uploaders.Clear(); second.uploaders.Clear();
            Assert.That((await Prepare(first, second)).IsValid, Is.True);
            second.id = first.id;
            Assert.That((await Prepare(first, second)).IsValid, Is.False);
        }

        [Test]
        public async Task WrongRoleDuplicateResourceAndUnsafeOutputAreRejected()
        {
            PuzzleLevelCatalog catalog = Fixture();
            catalog.validators[0].plugin = new CatalogGZipTransformer();
            Assert.That((await Prepare(catalog)).IsValid, Is.False);
            catalog = Fixture(); catalog.collectors.Add(new CatalogPluginEntry(new FixtureCollector()));
            Assert.That((await Prepare(catalog)).IsValid, Is.False);
            catalog = Fixture(); ((LooseCatalogPacker)catalog.packers[0].plugin).payloadPaths = "../escape/{id}";
            Assert.That((await Prepare(catalog)).IsValid, Is.False);
        }

        [TestCase("../outside")]
        [TestCase("a/../outside")]
        [TestCase("a\\outside")]
        [TestCase("C:/outside")]
        [TestCase("a//b")]
        [TestCase("a/%2e%2e/b")]
        [TestCase("CON.json")]
        [TestCase("a./file")]
        [TestCase("{unknown}/file")]
        public void UnsafePathsAreRejected(string path) => Assert.Throws<InvalidDataException>(() => CatalogPaths.RequireRelative(path));

        [Test]
        public void CancellationIsNotReportedAsSuccess()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.CatchAsync<OperationCanceledException>(async () => await CatalogPipeline.PrepareAsync(new[] { Fixture() }, _root, "fixture", cancellation.Token));
        }

        [Test]
        public async Task BuildStagingIncludesOnlyBuildDeliveriesAndNeverCopiesIntoAssets()
        {
            PuzzleLevelCatalog catalog = Fixture();
            catalog.uploaders.Add(new CatalogPluginEntry(new LocalFolderCatalogPublisher { rootFolder = "../out", folder = "{release}" }));
            CatalogCollectionPlan plan = await Prepare(catalog);
            var staged = CatalogProjectActions.StageBuild(plan, _root);
            Assert.That(staged.Count, Is.EqualTo(2));
            Assert.That(Directory.Exists(Path.Combine(_root, "Assets/StreamingAssets")), Is.False);
            foreach (var file in staged) Assert.That(File.Exists(file.Key), Is.True);
            Assert.That(Directory.Exists(Path.Combine(Path.GetDirectoryName(_root), "artifacts/puzzlelevels/catalogs/CatalogReleases")), Is.False);
        }

        [Test]
        public async Task IdenticalLegacyFilesDeduplicateAndDifferentOnesFailWithoutOverwriting()
        {
            CatalogCollectionPlan plan = await Prepare(Fixture());
            CatalogDelivery delivery = plan.Deliveries.First();
            string path = CatalogPaths.UnderRoot(Path.Combine(_root, "Assets/StreamingAssets"), delivery.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, delivery.Artifact.ReadBytes());
            Assert.That(CatalogProjectActions.StageBuild(plan, _root).Count, Is.EqualTo(1));
            File.WriteAllText(path, "user data");
            Assert.Throws<InvalidDataException>(() => CatalogProjectActions.StageBuild(plan, _root));
            Assert.That(File.ReadAllText(path), Is.EqualTo("user data"));
        }

        [Test]
        public async Task LocalPublicationIsExplicitCatalogLastAndDoesNotRunBuildPublisher()
        {
            PuzzleLevelCatalog catalog = Fixture();
            catalog.uploaders.Add(new CatalogPluginEntry(new LocalFolderCatalogPublisher { rootFolder = "../out", folder = "{release}" }));
            CatalogCollectionPlan plan = await Prepare(catalog);
            CatalogDelivery[] manual = plan.Deliveries.Where(file => file.Trigger == CatalogPublishTrigger.Manual).ToArray();
            Assert.That(manual.All(file => !File.Exists(new Uri(file.Destination).LocalPath)), Is.True);
            var receipt = new CatalogPublishReceipt();
            await CatalogPipeline.PublishAsync(plan, catalog.id, receipt, CancellationToken.None);
            Assert.That(receipt.Completed.Count, Is.EqualTo(2), receipt.Status + " · " + receipt.Error);
            StringAssert.Contains("LevelCatalogs/Test.json", receipt.Completed.Last());
            Assert.That(manual.All(file => File.Exists(new Uri(file.Destination).LocalPath)), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_root, "Assets/StreamingAssets")), Is.False);
        }

        [Test]
        public async Task PublicationCancellationProducesHonestReceipt()
        {
            PuzzleLevelCatalog catalog = Fixture(); catalog.uploaders.Clear();
            catalog.uploaders.Add(new CatalogPluginEntry(new LocalFolderCatalogPublisher { rootFolder = "../out", folder = "{release}" }));
            CatalogCollectionPlan plan = await Prepare(catalog);
            using var source = new CancellationTokenSource(); source.Cancel();
            var receipt = new CatalogPublishReceipt();
            await CatalogPipeline.PublishAsync(plan, catalog.id, receipt, source.Token);
            StringAssert.Contains("Cancelled", receipt.Status);
            Assert.That(receipt.Completed, Is.Empty);
        }

        [Test]
        public async Task FailedPublicationPreservesPartialReceiptAndDoesNotClaimRollback()
        {
            PuzzleLevelCatalog catalog = Fixture();
            catalog.uploaders.Clear();
            catalog.uploaders.Add(new CatalogPluginEntry(new FailingPublisher()));
            CatalogCollectionPlan plan = await Prepare(catalog);
            var receipt = new CatalogPublishReceipt();
            await CatalogPipeline.PublishAsync(plan, catalog.id, receipt, CancellationToken.None);
            Assert.That(receipt.Completed.Count, Is.EqualTo(1));
            StringAssert.Contains("Failed; partial writes may remain", receipt.Status);
            Assert.That(receipt.Error, Is.EqualTo("Fixture transport failed."));
        }

        [Test]
        public void FileDirectoryOutputConflictsAreRejectedInEitherOrder()
        {
            var parent = new CatalogArtifact("one", "output", new byte[] { 1 });
            var child = new CatalogArtifact("two", "output/file", new byte[] { 2 });
            Assert.Throws<InvalidDataException>(() => CatalogPipeline.ValidateFiles(new[] { parent, child }, true));
            Assert.Throws<InvalidDataException>(() => CatalogPipeline.ValidateFiles(new[] { child, parent }, true));
        }

        [Test]
        public async Task RemotePlansUseImmutableReleasesWithoutResolvingCredentialsOrNetworking()
        {
            PuzzleLevelCatalog catalog = Fixture(); catalog.uploaders.Clear();
            catalog.uploaders.Add(new CatalogPluginEntry(new HttpPutCatalogPublisher { bearerTokenReference = "env:UNSET_CATALOG_TEST_CREDENTIAL", readBaseUrl = "https://cdn.example.invalid" }));
            CatalogCollectionPlan plan = await Prepare(catalog);
            Assert.That(plan.IsValid, Is.True);
            CatalogDelivery[] files = plan.Deliveries.ToArray();
            Assert.That(files.Last().Artifact.IsCatalog, Is.True);
            Assert.That(new Uri(files[0].ReadUrl).Host, Is.EqualTo("cdn.example.invalid"));
            Assert.That(files[0].Key.Split('/')[3].Length, Is.EqualTo(64));
            ((HttpPutCatalogPublisher)catalog.uploaders[0].plugin).bearerTokenReference = "raw-value-not-a-reference";
            Assert.That((await Prepare(catalog)).IsValid, Is.False);
        }

        [Test]
        public async Task ZipIsDeterministicAndRejectedByDefaultBuildPublisher()
        {
            PuzzleLevelCatalog catalog = Fixture(); catalog.packers[0].plugin = new ZipCatalogPacker();
            Assert.That((await Prepare(catalog)).IsValid, Is.False);
            catalog.uploaders.Clear();
            CatalogArtifact first = (await Prepare(catalog)).Catalogs[0].Outputs.Single();
            CatalogArtifact second = (await Prepare(catalog)).Catalogs[0].Outputs.Single();
            Assert.That(first.Hash, Is.EqualTo(second.Hash));
            using var stream = new MemoryStream(first.ReadBytes()); using var archive = new ZipArchive(stream);
            Assert.That(archive.Entries.Count, Is.EqualTo(2));
        }

        [Test]
        public void ManagedReferenceDraftSnapshotsPreserveTypesAndDoNotSharePlugins()
        {
            var draft = ScriptableObject.CreateInstance<PuzzleLevelCatalogDraft>();
            draft.catalogs.Add(Fixture());
            var snapshot = CatalogProjectActions.Snapshot(draft);
            try
            {
                Assert.That(snapshot.catalogs[0].collectors[0].plugin, Is.TypeOf<FixtureCollector>());
                ((FixtureCollector)snapshot.catalogs[0].collectors[0].plugin).resourceId = "changed";
                Assert.That(((FixtureCollector)draft.catalogs[0].collectors[0].plugin).resourceId, Is.EqualTo("fixture"));
                Assert.Throws<InvalidOperationException>(() => CatalogProjectActions.Apply(null, draft, "not-current-settings"));
            }
            finally { UnityEngine.Object.DestroyImmediate(draft); UnityEngine.Object.DestroyImmediate(snapshot); }
        }

        [Test]
        public void NativeSettingsDraftFieldsRemainEditable()
        {
            var draft = CatalogProjectActions.CreateDraft();
            try
            {
                draft.catalogs.Clear();
                draft.catalogs.Add(Fixture());
                using var serialized = new SerializedObject(draft);
                SerializedProperty catalog = serialized.FindProperty("catalogs").GetArrayElementAtIndex(0);
                Assert.That(catalog.FindPropertyRelative("name").editable, Is.True);
                SerializedProperty plugin = catalog.FindPropertyRelative("collectors").GetArrayElementAtIndex(0).FindPropertyRelative("plugin");
                Assert.That(plugin.FindPropertyRelative("resourceId").editable, Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(draft); }
        }

        [Test]
        public void BuildSelectionDistinguishesOmittedUploaderFromMissingConfiguredType()
        {
            var draft = ScriptableObject.CreateInstance<PuzzleLevelCatalogDraft>();
            var select = typeof(CatalogProjectActions).GetMethod("SelectBuildCatalogs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            try
            {
                var catalog = new PuzzleLevelCatalog();
                draft.catalogs.Add(catalog);
                Assert.DoesNotThrow(() => select.Invoke(null, new object[] { draft }));
                Assert.That(draft.catalogs, Is.Empty);
                catalog.uploaders.Add(new CatalogPluginEntry());
                draft.catalogs.Add(catalog);
                var failure = Assert.Throws<System.Reflection.TargetInvocationException>(() => select.Invoke(null, new object[] { draft }));
                Assert.That(failure.InnerException, Is.TypeOf<InvalidDataException>());
                catalog.uploaders[0].enabled = false;
                Assert.DoesNotThrow(() => select.Invoke(null, new object[] { draft }));
                Assert.That(draft.catalogs, Is.Empty);
            }
            finally { UnityEngine.Object.DestroyImmediate(draft); }
        }
    }
}
