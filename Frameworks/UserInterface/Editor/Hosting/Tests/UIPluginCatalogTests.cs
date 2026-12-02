using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Tests
{
    public sealed class UIPluginCatalogTests
    {
        private static UIPluginCatalog ValidCatalog() => new UIPluginCatalog
        {
            schemaVersion = 2, target = UIPluginCatalog.CurrentTarget, unityVersion = Application.unityVersion,
            bundleFile = "test.bundle", prefabAsset = "assets/test.prefab", definitionAsset = "assets/test.asset",
            pluginId = "test.plugin", hostApiVersion = UIPluginDefinition.CurrentHostApiVersion,
            crc = 1, sizeBytes = 1, dependencyHash = "test"
        };

        [Test]
        public void VersionTwoPackageIdentityRoundTripsWithoutLosingIntegrityFields()
        {
            UIPluginCatalog source = ValidCatalog();
            UIPluginCatalog parsed = UIPluginCatalog.Parse(JsonUtility.ToJson(source), source.target);
            Assert.That(parsed.schemaVersion, Is.EqualTo(2));
            Assert.That(parsed.pluginId, Is.EqualTo(source.pluginId));
            Assert.That(parsed.definitionAsset, Is.EqualTo(source.definitionAsset));
            Assert.That(parsed.prefabAsset, Is.EqualTo(source.prefabAsset));
            Assert.That(parsed.crc, Is.EqualTo(source.crc));
        }

        [Test]
        public void LegacyMetadataRemainsExplicitlyReadableWithoutInventingPluginDefinition()
        {
            UIPluginCatalog source = ValidCatalog();
            source.schemaVersion = 1;
            source.pluginId = null;
            source.hostApiVersion = 0;
            source.definitionAsset = null;
            UIPluginCatalog parsed = UIPluginCatalog.Parse(JsonUtility.ToJson(source), source.target);
            Assert.That(parsed.schemaVersion, Is.EqualTo(1));
            Assert.That(string.IsNullOrEmpty(parsed.definitionAsset), Is.True);
        }

        [TestCase(RuntimePlatform.WindowsEditor, "StandaloneWindows64")]
        [TestCase(RuntimePlatform.WindowsPlayer, "StandaloneWindows64")]
        [TestCase(RuntimePlatform.Android, "Android")]
        [TestCase(RuntimePlatform.OSXEditor, "StandaloneOSX")]
        [TestCase(RuntimePlatform.OSXPlayer, "StandaloneOSX")]
        [TestCase(RuntimePlatform.LinuxEditor, "StandaloneLinux64")]
        [TestCase(RuntimePlatform.LinuxPlayer, "StandaloneLinux64")]
        [TestCase(RuntimePlatform.IPhonePlayer, "iOS")]
        [TestCase(RuntimePlatform.WebGLPlayer, "WebGL")]
        public void RuntimePlatformSelectsBundleTarget(RuntimePlatform platform, string target)
            => Assert.That(UIPluginCatalog.TargetForPlatform(platform), Is.EqualTo(target));

        [TestCase("StandaloneWindows64")]
        [TestCase("Android")]
        [TestCase("StandaloneOSX")]
        [TestCase("StandaloneLinux64")]
        [TestCase("iOS")]
        [TestCase("WebGL")]
        public void LogicalCatalogPathsResolveOnceAndExplicitPathsRemainStable(string target)
        {
            string expected = "UI/Bundles/" + target + "/homeui.json";
            Assert.That(UIPluginCatalog.ResolveCatalogPath("UI/Bundles/homeui.json", target), Is.EqualTo(expected));
            Assert.That(UIPluginCatalog.ResolveCatalogPath(expected, target), Is.EqualTo(expected));
            Assert.That(UIPluginCatalog.ResolveCatalogPath("UI/Plugins/test.ui/1.0.0/" + target + "/pack.json", target),
                Is.EqualTo("UI/Plugins/test.ui/1.0.0/" + target + "/pack.json"));
        }

        [Test]
        public void ExplicitWrongPlatformAndWrongCatalogTargetFailClosed()
        {
            Assert.Throws<InvalidDataException>(() => UIPluginCatalog.ResolveCatalogPath("UI/Bundles/Android/homeui.json", "StandaloneWindows64"));
            UIPluginCatalog catalog = ValidCatalog();
            catalog.target = "Android";
            Assert.Throws<InvalidDataException>(() => catalog.Validate("StandaloneWindows64"));
        }

        [TestCase(null)]
        [TestCase("../Android")]
        [TestCase("WrongPlatform")]
        [TestCase("StandaloneWindows")]
        public void UnsupportedOrUnsafeTargetsCannotBecomeOutputDirectories(string target)
            => Assert.Throws<NotSupportedException>(() => UIPluginCatalog.ResolveCatalogPath("UI/pack.json", target));

        [TestCase("UI/../pack.json")]
        [TestCase("UI/%2e%2e/pack.json")]
        [TestCase("UI\\pack.json")]
        [TestCase("https://example.test/pack.json")]
        public void PlatformResolutionRetainsLocalPathSafety(string path)
            => Assert.Throws<ArgumentException>(() => UIPluginCatalog.ResolveCatalogPath(path, "Android"));

        [Test]
        public void StreamingAssetsUrisRetainAndroidJarRootsAndEscapeLocalFilePaths()
        {
            string relative = UIPluginCatalog.ResolveCatalogPath("UI/Bundles/homeui.json", "Android");
            Assert.That(UIPluginCatalog.ToStreamingAssetsUri("jar:file:///data/app/base.apk!/assets", relative),
                Is.EqualTo("jar:file:///data/app/base.apk!/assets/UI/Bundles/Android/homeui.json"));
            Assert.That(UIPluginCatalog.ToStreamingAssetsUri("https://localhost/game/StreamingAssets/", relative),
                Is.EqualTo("https://localhost/game/StreamingAssets/" + relative));
            string local = Path.Combine(Path.GetTempPath(), "UI Game Files");
            string uri = UIPluginCatalog.ToStreamingAssetsUri(local, relative);
            Assert.That(uri, Does.Contain("UI%20Game%20Files"));
            Assert.That(new Uri(uri).LocalPath.Replace('\\', '/'), Is.EqualTo((local + "/" + relative).Replace('\\', '/')));
        }

        [TestCase("id")]
        [TestCase("api")]
        [TestCase("definition")]
        [TestCase("definition-case")]
        [TestCase("prefab-case")]
        public void InvalidPluginContractsFailBeforeLoadingNativeContent(string field)
        {
            UIPluginCatalog source = ValidCatalog();
            switch (field)
            {
                case "id": source.pluginId = "../outside"; break;
                case "api": source.hostApiVersion++; break;
                case "definition": source.definitionAsset = null; break;
                case "definition-case": source.definitionAsset = "assets/Upper.asset"; break;
                case "prefab-case": source.prefabAsset = "assets/Upper.prefab"; break;
            }
            Assert.Throws<InvalidDataException>(() => source.Validate(source.target));
        }
    }
}
