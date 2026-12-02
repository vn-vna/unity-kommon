using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Com.Scheherazade.Common.AsyncResourceLoader;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Providers;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class PuzzleLevelProviderSafetyTests
    {
        private const BindingFlags InstanceFlags = BindingFlags.Instance
            | BindingFlags.Public | BindingFlags.NonPublic;

        private readonly List<Object> _owned = new List<Object>();
        private string _directory;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(
                Application.temporaryCachePath,
                "PuzzleProviderSafety_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                if (_owned[i] != null)
                {
                    Object.DestroyImmediate(_owned[i]);
                }
            }

            _owned.Clear();
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, true);
            }
        }

        [Test]
        public void ReferenceCacheKeysSeparateDifferentPayloadsWithTheSameId()
        {
            PuzzleLevelReferenceTableProvider first = CreateReference("A");
            PuzzleLevelReferenceTableProvider second = CreateReference("B");
            PuzzleLevelCachedProvider cachedFirst = CreateCached(first);
            PuzzleLevelCachedProvider cachedSecond = CreateCached(second);
            PuzzleLevelId id = "level_1";

            Assert.That(cachedFirst.GetCacheKey(id), Is.Not.EqualTo(cachedSecond.GetCacheKey(id)));
            Invoke(cachedFirst, "SaveToDisk", id, cachedFirst.GetCacheKey(id),
                first.ReferenceTable.RequestResourceById("level_1"));

            Assert.That(ReadDisk(cachedSecond, id, cachedSecond.GetCacheKey(id), out _), Is.False);
            Assert.That(second.ReferenceTable.RequestResourceById("level_1").text, Is.EqualTo("B"));
        }

        [Test]
        public void EquivalentReferenceContentHasAStableCacheKey()
        {
            PuzzleLevelReferenceTableProvider first = CreateReference("same");
            PuzzleLevelReferenceTableProvider second = CreateReference("same");

            Assert.That(first.GetCacheKey((PuzzleLevelId)"level_1"),
                Is.EqualTo(second.GetCacheKey((PuzzleLevelId)"level_1")));
        }

        [Test]
        public void ReferenceIdentityIncludesDeclaredDataType()
        {
            PuzzleLevelReferenceTableProvider text = CreateReference("same", DataType.Text);
            PuzzleLevelReferenceTableProvider binary = CreateReference("same", DataType.Binary);

            Assert.That(text.GetCacheKey((PuzzleLevelId)"level_1"),
                Is.Not.EqualTo(binary.GetCacheKey((PuzzleLevelId)"level_1")));
        }

        [Test]
        public void LegacyIdOnlyCacheIsNotTrustedOrPurged()
        {
            PuzzleLevelCachedProvider cached = CreateCached(CreateReference("current"));
            PuzzleLevelId id = "level_1";
            string legacyPath = WriteDisk(cached, id.ResourceId, "old-source");

            Assert.That(ReadDisk(cached, id, cached.GetCacheKey(id), out _), Is.False);
            Assert.That(File.Exists(legacyPath), Is.True);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DiskPayloadWithTheWrongHashIsRejected(bool ownCatalog)
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            PuzzleLevelCachedProvider cached = CreateCached(source);
            SetExpectedHash(cached, source, "expected", ownCatalog);
            PuzzleLevelId id = "level_1";
            string key = cached.GetCacheKey(id);
            string path = WriteDisk(cached, key, "corrupt");

            Assert.That(ReadDisk(cached, id, key, out TextAsset resource), Is.False);
            Assert.That(resource, Is.Null);
            Assert.That(File.Exists(path), Is.False);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void VerifiedDiskPayloadIsReturnedWithoutChangingItsBytes(bool ownCatalog)
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            PuzzleLevelCachedProvider cached = CreateCached(source);
            const string expected = "unicode: \u0111\u1ed3ng c\u00e1t";
            SetExpectedHash(cached, source, expected, ownCatalog);
            PuzzleLevelId id = "level_1";
            string key = cached.GetCacheKey(id);
            WriteDisk(cached, key, expected);

            Assert.That(ReadDisk(cached, id, key, out TextAsset resource), Is.True);
            Assert.That(resource.bytes, Is.EqualTo(Encoding.UTF8.GetBytes(expected)));
        }

        [Test]
        public void EquivalentHashPrefixesAndCasingAreAccepted()
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            source.ContentHash = Hash("expected");
            PuzzleLevelCachedProvider cached = CreateCached(source);
            SetCatalog(cached, " SHA256:" + source.ContentHash.ToUpperInvariant() + " ");

            Assert.That(cached.GetContentHash((PuzzleLevelId)"level_1"), Is.EqualTo(source.ContentHash));
        }

        [TestCase("sha256:")]
        [TestCase(" SHA256:   ")]
        public void DeclaredEmptyHashCannotDowngradeToUnverifiedContent(string hash)
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            PuzzleLevelCachedProvider cached = CreateCached(source);
            SetCatalog(cached, hash);

            Assert.Throws<InvalidDataException>(() => cached.GetCacheKey((PuzzleLevelId)"level_1"));
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
        }

        [Test]
        public void ExistingDownloadCacheIdentityIsPreservedWhenNoWrapperCatalogIsUsed()
        {
            PuzzleLevelDownloadableProvider source = Own(ScriptableObject.CreateInstance<PuzzleLevelDownloadableProvider>());
            SetField(source, "_baseUrl", "https://example.invalid/");
            SetCatalog(source, Hash("expected"));
            PuzzleLevelCachedProvider cached = CreateCached(source);
            PuzzleLevelId id = "level_1";

            Assert.That(cached.GetCacheKey(id), Is.EqualTo(source.GetCacheKey(id)));
            string path = WriteDisk(cached, source.GetCacheKey(id), "expected");
            Assert.That(ReadDisk(cached, id, cached.GetCacheKey(id), out _), Is.True);
            Assert.That(File.Exists(path), Is.True);
        }

        [Test]
        public void ConflictingCatalogHashesFailBeforeReadingOrWritingCache()
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            source.ContentHash = Hash("source");
            PuzzleLevelCachedProvider cached = CreateCached(source);
            SetCatalog(cached, Hash("different"));

            Assert.Throws<InvalidDataException>(() => cached.GetCacheKey((PuzzleLevelId)"level_1"));
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
        }

        [Test]
        public void NestedWrapperCannotHideAConflictingHash()
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            source.ContentHash = Hash("source");
            PuzzleLevelCachedProvider inner = CreateCached(source);
            SetCatalog(inner, Hash("conflict"));
            PuzzleLevelCachedProvider outer = CreateCached(inner);

            Assert.Throws<InvalidDataException>(() => outer.GetCacheKey((PuzzleLevelId)"level_1"));
        }

        [Test]
        public void InvalidWrappedTextIsReleasedAndNeverCachedOrReturned()
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            source.Resource = Own(new TextAsset("wrong"));
            PuzzleLevelCachedProvider cached = CreateCached(source);
            SetCatalog(cached, Hash("expected"));
            ResourceLoadingHandler<TextAsset> handler = new ResourceLoadingHandler<TextAsset>();
            IEnumerator operation = (IEnumerator)Invoke(
                cached, "LoadFromProviderCoroutine", (PuzzleLevelId)"level_1",
                handler, "test-key", 0, source);

            Assert.That(operation.MoveNext(), Is.False);
            Assert.That(handler.ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(handler.Resouce, Is.Null);
            Assert.That(source.ReleaseCount, Is.EqualTo(1));
            Assert.That(((IDictionary)GetField(cached, "_memoryCache")).Count, Is.Zero);
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
        }

        [TestCase("key")]
        [TestCase("tags")]
        [TestCase("type")]
        [TestCase("ids")]
        [TestCase("clear")]
        [TestCase("selective-clear")]
        [TestCase("refresh")]
        public void SelfWrapperFailsSafelyBeforeTraversalOrDiskMutation(string operation)
        {
            PuzzleLevelCachedProvider cached = Own(ScriptableObject.CreateInstance<PuzzleLevelCachedProvider>());
            SetField(cached, "_wrappedProviderAsset", cached);
            SetField(cached, "_diskCacheRoot", _directory);
            string sentinel = Path.Combine(_directory, "preserve.txt");
            File.WriteAllText(sentinel, "owned fixture");

            Assert.Throws<InvalidOperationException>(() => Exercise(cached, operation));
            Assert.That(File.Exists(sentinel), Is.True);
        }

        [Test]
        public void IndirectCycleFailsInitializationWithoutStartingAnotherProvider()
        {
            PuzzleLevelCachedProvider first = Own(ScriptableObject.CreateInstance<PuzzleLevelCachedProvider>());
            PuzzleLevelCachedProvider second = Own(ScriptableObject.CreateInstance<PuzzleLevelCachedProvider>());
            SetField(first, "_wrappedProviderAsset", second);
            SetField(second, "_wrappedProviderAsset", first);

            Assert.DoesNotThrow(first.Initialize);
            Assert.That(first.IsInitialized, Is.False);
            Assert.That(first.InitializationException, Is.TypeOf<InvalidOperationException>());
        }

        [Test]
        public void StaleBindingsCannotFormACycleBehindAnAcyclicSerializedGraph()
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            PuzzleLevelCachedProvider second = CreateCached(source);
            PuzzleLevelCachedProvider first = CreateCached(second);
            typeof(CachedAsyncResourceProvider<TextAsset>).GetProperty("WrappedProvider", InstanceFlags)
                .GetValue(first);
            SetField(first, "_wrappedProviderAsset", source);
            SetField(second, "_wrappedProviderAsset", first);

            Assert.Throws<InvalidOperationException>(() => second.GetCacheKey((PuzzleLevelId)"level_1"));
        }

        [Test]
        public void WrongWrappedResourceTypeIsRejectedWithoutAStackOrDispatcher()
        {
            PuzzleLevelCachedProvider cached = Own(ScriptableObject.CreateInstance<PuzzleLevelCachedProvider>());
            PuzzleLevelReferenceTable notAProvider = Own(ScriptableObject.CreateInstance<PuzzleLevelReferenceTable>());
            SetField(cached, "_wrappedProviderAsset", notAProvider);

            Assert.DoesNotThrow(cached.Initialize);
            Assert.That(cached.InitializationException, Is.TypeOf<InvalidOperationException>());
        }

        [Test]
        public void ValidNestedWrappersStillResolveTheirSource()
        {
            PuzzleLevelProviderStub source = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            source.ContentHash = Hash("source");
            PuzzleLevelCachedProvider inner = CreateCached(source);
            PuzzleLevelCachedProvider outer = CreateCached(inner);

            Assert.DoesNotThrow(() => AsyncResourceProviderGraph.Validate(outer));
            Assert.That(outer.GetContentHash((PuzzleLevelId)"level_1"), Is.EqualTo(source.ContentHash));
        }

        [Test]
        public void ExcessivelyDeepGraphIsBounded()
        {
            ScriptableObject provider = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            for (int i = 0; i < 65; i++)
            {
                provider = CreateCached(provider);
            }

            Assert.Throws<InvalidOperationException>(() =>
                AsyncResourceProviderGraph.Validate((IAsyncResourceProvider<TextAsset>)provider));
        }

        [Test]
        public void MaximumSupportedWrapperDepthIsAccepted()
        {
            ScriptableObject provider = Own(ScriptableObject.CreateInstance<PuzzleLevelProviderStub>());
            for (int i = 0; i < 64; i++)
            {
                provider = CreateCached(provider);
            }

            Assert.DoesNotThrow(() =>
                AsyncResourceProviderGraph.Validate((IAsyncResourceProvider<TextAsset>)provider));
        }

        [TestCase(typeof(PuzzleLevelDownloadableProvider))]
        [TestCase(typeof(PuzzleLevelStreamingAssetProvider))]
        [TestCase(typeof(PuzzleLevelResourceFolderProvider))]
        public void CatalogBackedSourcesExposeExpectedHashesToWrappers(Type providerType)
        {
            ScriptableObject source = Own(ScriptableObject.CreateInstance(providerType));
            SetCatalog(source, Hash("expected"));

            Assert.That(((IAsyncResourceContentHashResolver)source).GetContentHash(
                (PuzzleLevelId)"level_1"), Is.EqualTo(Hash("expected")));
        }

        private void Exercise(PuzzleLevelCachedProvider cached, string operation)
        {
            switch (operation)
            {
                case "key": cached.GetCacheKey((PuzzleLevelId)"level_1"); break;
                case "tags": cached.SetInterpolationTags(new Dictionary<string, string>()); break;
                case "type": cached.GetDataType("level_1"); break;
                case "ids": _ = cached.CatalogedIds; break;
                case "clear": cached.ClearCache(); break;
                case "selective-clear": cached.ClearCache("level_1"); break;
                case "refresh": cached.InvalidateCatalogCoroutine(CatalogInvalidationMode.PreserveResources).MoveNext(); break;
                default: throw new ArgumentException(operation);
            }
        }

        private PuzzleLevelReferenceTableProvider CreateReference(string content, DataType type = DataType.Text)
        {
            TextAsset asset = Own(new TextAsset(content));
            PuzzleLevelReferenceTable table = Own(ScriptableObject.CreateInstance<PuzzleLevelReferenceTable>());
            SetField(table, "_entries", new List<PuzzleLevelReferenceTable.Entry>
            {
                new PuzzleLevelReferenceTable.Entry { Id = "level_1", Asset = asset, DataType = type }
            });
            Invoke(table, "BuildLookup");
            PuzzleLevelReferenceTableProvider provider = Own(ScriptableObject.CreateInstance<PuzzleLevelReferenceTableProvider>());
            SetField(provider, "_table", table);
            return provider;
        }

        private PuzzleLevelCachedProvider CreateCached(ScriptableObject source)
        {
            PuzzleLevelCachedProvider cached = Own(ScriptableObject.CreateInstance<PuzzleLevelCachedProvider>());
            SetField(cached, "_wrappedProviderAsset", source);
            SetField(cached, "_diskCacheRoot", _directory);
            return cached;
        }

        private void SetExpectedHash(PuzzleLevelCachedProvider cached, PuzzleLevelProviderStub source,
            string payload, bool ownCatalog)
        {
            if (ownCatalog)
            {
                SetCatalog(cached, Hash(payload));
            }
            else
            {
                source.ContentHash = Hash(payload);
            }
        }

        private static void SetCatalog(object provider, string hash)
        {
            Type type = typeof(CatalogConfig).Assembly.GetType(
                "Com.Scheherazade.Common.AsyncResourceLoader.CatalogData", true);
            object catalog = Activator.CreateInstance(type, true);
            type.GetMethod("LoadFromJson", InstanceFlags).Invoke(catalog, new object[]
            {
                "{\"Version\":1,\"Entries\":[{\"Id\":\"level_1\",\"Type\":1,\"ContentHash\":\""
                    + hash + "\"}]}"
            });
            SetField(provider, "_catalogData", catalog);
        }

        private string WriteDisk(PuzzleLevelCachedProvider cached, string key, string payload)
        {
            string path = (string)Invoke(cached, "GetDiskCachePath", key);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            byte[] record = new byte[8 + bytes.Length];
            BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).CopyTo(record, 0);
            bytes.CopyTo(record, 8);
            File.WriteAllBytes(path, record);
            return path;
        }

        private bool ReadDisk(PuzzleLevelCachedProvider cached, PuzzleLevelId id, string key, out TextAsset resource)
        {
            object[] arguments = { id, key, null };
            bool result = (bool)Invoke(cached, "TryLoadFromDisk", arguments);
            resource = arguments[2] as TextAsset;
            if (resource != null)
            {
                Own(resource);
            }

            return result;
        }

        private T Own<T>(T value) where T : Object
        {
            _owned.Add(value);
            return value;
        }

        private static string Hash(string text)
        {
            using SHA256 sha256 = SHA256.Create();
            return BitConverter.ToString(sha256.ComputeHash(Encoding.UTF8.GetBytes(text)))
                .Replace("-", string.Empty).ToLowerInvariant();
        }

        private static FieldInfo FindField(object target, string name)
        {
            for (Type type = target.GetType(); type != null; type = type.BaseType)
            {
                FieldInfo field = type.GetField(name, InstanceFlags | BindingFlags.DeclaredOnly);
                if (field != null) return field;
            }

            throw new MissingFieldException(target.GetType().FullName, name);
        }

        private static void SetField(object target, string name, object value)
            => FindField(target, name).SetValue(target, value);

        private static object GetField(object target, string name)
            => FindField(target, name).GetValue(target);

        private static object Invoke(object target, string name, params object[] arguments)
        {
            for (Type type = target.GetType(); type != null; type = type.BaseType)
            {
                MethodInfo method = type.GetMethod(name, InstanceFlags | BindingFlags.DeclaredOnly);
                if (method != null) return method.Invoke(target, arguments);
            }

            throw new MissingMethodException(target.GetType().FullName, name);
        }
    }

    internal sealed class PuzzleLevelProviderStub : ScriptableObject,
        IAsyncResourceProvider<TextAsset>, IAsyncResourceCacheKeyProvider,
        IAsyncResourceContentHashResolver, IAsyncResourceReleaseProvider<TextAsset>
    {
        public int Priority => 0;
        public bool IsInitialized => true;
        public float ResourceLoadingTimeout => 30f;
        public string ContentHash;
        public TextAsset Resource;
        public int ReleaseCount;

        public void Initialize() { }
        public string GetCacheKey(IAsyncResourceId id) => id.ResourceId;
        public string GetContentHash(IAsyncResourceId id) => ContentHash;
        public void ReleaseResource(TextAsset resource) => ReleaseCount++;

        public void TryLoadResource(IAsyncResourceId id, ResourceLoadingHandler<TextAsset> handler)
        {
            handler.Resouce = Resource;
            handler.ResourceStatus = Resource == null ? ResourceStatus.Failed : ResourceStatus.Loaded;
            handler.LoadingStatus = LoadingStatus.Completed;
        }
    }
}
