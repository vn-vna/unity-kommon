using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Com.Scheherazade.Common.NoBuild.Editor
{
    internal sealed class BuildPreflightResult
    {
        public readonly List<string> Errors = new();
        public readonly List<string> Warnings = new();
        public string[] ScenePaths = Array.Empty<string>();
        public string[] DefinesToAdd = Array.Empty<string>();
        public string[] DefinesToRemove = Array.Empty<string>();
        public string OutputPath = "";
        public string Owner = "NoBuild";
        public string[] EffectiveDefines = Array.Empty<string>();
        public string Context(BuildProfile profile) => UnityEngine.JsonUtility.ToJson(profile) + "\n" + Owner
            + "\n" + string.Join("\n", ScenePaths) + "\n" + string.Join(";", EffectiveDefines)
            + "\n" + EditorUserBuildSettings.activeBuildTarget
            + "\n" + (UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile() is { } active
                ? EditorJsonUtility.ToJson(active) : "classic");
        public bool IsRefreshingGit;
        public bool CanBuild => Errors.Count == 0 && DefinesToRemove.Length == 0 && !IsRefreshingGit;
        public string Summary => Errors.FirstOrDefault()
            ?? (IsRefreshingGit ? "Refreshing Git metadata…" : DefinesToRemove.Length > 0
                ? "Apply defines and finish compilation before building." : "Ready to build.");
    }

    internal static class BuildPreflight
    {
        // Addressables evaluates target-dependent profile paths before BuildPlayer's
        // internal target switch. Never rely on that late switch for Android.
        internal static string GetAndroidTargetReadinessError(BuildTarget requestedTarget, BuildTarget activeTarget) =>
            requestedTarget == BuildTarget.Android && activeTarget != BuildTarget.Android
                ? "Activate the classic Android platform profile and finish compilation before building APK, AAB or an exported project. Addressables must resolve its paths for Android."
                : null;

        public static BuildPreflightResult Evaluate(BuildProfile profile, NoBuildSettings settings,
            bool checkEnvironment = true)
        {
            var result = new BuildPreflightResult();
            if (profile?.buildConfiguration == null || settings == null)
            {
                result.Errors.Add("Build profile or settings are missing.");
                return result;
            }
            BuildConfiguration config = profile.buildConfiguration;
            if (checkEnvironment)
            {
                string targetError = GetAndroidTargetReadinessError(config.platform, EditorUserBuildSettings.activeBuildTarget);
                if (targetError != null) result.Errors.Add(targetError);
            }
            if (!profile.HasExternalOwner
                && UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile() != null)
                result.Errors.Add("A native build profile is active. Link that profile or activate the classic platform profile before using legacy scenes and overrides.");
            if (config.platform == BuildTarget.NoTarget)
            {
                result.Errors.Add("Select a target platform.");
            }
            else if (checkEnvironment && !BuildPipeline.IsBuildTargetSupported(
                         BuildPipeline.GetBuildTargetGroup(config.platform), config.platform))
            {
                result.Errors.Add($"{config.platform} build support is not installed for this Editor.");
            }
            if (checkEnvironment && (EditorApplication.isPlayingOrWillChangePlaymode
                || EditorApplication.isCompiling || EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer))
            {
                result.Errors.Add("Wait until Unity is idle and outside Play Mode.");
            }
            if (config.platform == BuildTarget.Android && config.androidExportProject && config.androidBuildAppBundle)
            {
                result.Errors.Add("Export Project and Build App Bundle cannot both be enabled.");
            }
            if (config.platform == BuildTarget.Android && config.androidTargetArchitecture == 0)
            {
                result.Errors.Add("Select at least one Android architecture.");
            }
            if (config.platform == BuildTarget.Android && !string.IsNullOrWhiteSpace(config.bundleIdentifierOverride)
                && !AdbUtility.IsValidPackageName(config.bundleIdentifierOverride.Trim()))
                result.Errors.Add("Android package override is invalid. Use a package such as com.company.game.");
            if (!profile.HasExternalOwner && !profile.HasValidSceneSet(settings))
            {
                result.Errors.Add("Select a valid scene set.");
            }
            else if (!profile.HasExternalOwner)
            {
                SceneSet set = settings.sceneSets[profile.sceneSetIndex];
                bool hasOverride = set?.buildOrderOverride?.Count > 0;
                var slots = hasOverride ? set.buildOrderOverride : set?.scenes;
                result.ScenePaths = GetScenePaths(slots);
                if (hasOverride && result.ScenePaths.Length == 0)
                {
                    result.Warnings.Add("Build order override has no valid scenes; the scene set order will be used.");
                    result.ScenePaths = GetScenePaths(set.scenes);
                }
                if (result.ScenePaths.Length == 0) result.Errors.Add("Scene set has no valid, enabled scenes.");
                if (slots?.Any(slot => slot == null || (slot.enabled && !slot.IsValid)) == true)
                    result.Errors.Add("The scene list contains missing scene references. Repair or remove them.");
                if (result.ScenePaths.Distinct().Count() != result.ScenePaths.Length)
                    result.Errors.Add("The build scene list contains duplicate scenes.");
            }
            if (!profile.HasExternalOwner && profile.scriptDefinitionSetIndex != -1 && !profile.HasValidDefineSet(settings))
            {
                result.Errors.Add("Define set reference is missing. Select a valid set or explicitly choose None.");
            }
            else if (!profile.HasExternalOwner && profile.HasValidDefineSet(settings))
            {
                ScriptDefinitionSet set = settings.scriptDefinitionSets[profile.scriptDefinitionSetIndex];
                string error = ScriptDefinitionSwitcher.ValidateSet(set);
                if (error != null) result.Errors.Add(error);
                else if (checkEnvironment && config.platform != BuildTarget.NoTarget)
                {
                    var target = NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(config.platform));
                    var current = new HashSet<string>(PlayerSettings.GetScriptingDefineSymbols(target)
                        .Split(';').Select(value => value.Trim()), StringComparer.Ordinal);
                    result.DefinesToAdd = set.slots.Where(slot => slot.enabled && !current.Contains(slot.defineSymbol.Trim()))
                        .Select(slot => slot.defineSymbol.Trim()).Distinct().ToArray();
                    result.DefinesToRemove = set.slots.Where(slot => !slot.enabled && current.Contains(slot.defineSymbol.Trim()))
                        .Select(slot => slot.defineSymbol.Trim()).Distinct().ToArray();
                }
            }
            string[] unknown = BuildNameResolver.GetUnknownPlaceholders(
                (profile.buildFolder?.template ?? "") + "/" + (profile.buildNameTemplate?.template ?? ""), settings);
            if (unknown.Length > 0) result.Errors.Add("Unknown output tokens: " + string.Join(", ", unknown));
            string templates = (profile.buildFolder?.template ?? "") + (profile.buildNameTemplate?.template ?? "");
            foreach (var duplicate in settings.flagDefinitions.Where(flag => flag != null && !string.IsNullOrWhiteSpace(flag.id))
                         .GroupBy(flag => flag.id, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
            {
                if (templates.IndexOf("{flags}", StringComparison.OrdinalIgnoreCase) >= 0
                    || templates.IndexOf("{flag-" + duplicate.Key + "}", StringComparison.OrdinalIgnoreCase) >= 0)
                    result.Errors.Add("Duplicate flag ID: " + duplicate.Key + ". Give each flag a unique ID.");
            }
            try
            {
                if (!profile.HasExternalOwner && config.platform != BuildTarget.NoTarget)
                    result.EffectiveDefines = PlayerSettings.GetScriptingDefineSymbols(
                        NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(config.platform)))
                        .Split(';').Concat(result.DefinesToAdd).Distinct().OrderBy(value => value, StringComparer.Ordinal).ToArray();
                result.OutputPath = GetOutputPath(profile, settings);
                if (profile.HasExternalOwner)
                {
                    if (config.platform != BuildTarget.WebGL)
                        result.Errors.Add("Linked and project-owned builds require WebGL.");
                    if (!string.IsNullOrWhiteSpace(profile.projectBuilderId) && !string.IsNullOrWhiteSpace(profile.nativeProfileGuid))
                        result.Errors.Add("Choose either a native profile or a project builder, not both.");
                    if (!string.IsNullOrWhiteSpace(profile.projectBuilderId))
                    {
                        var preview = NoBuildProjectBuilders.Inspect(profile.projectBuilderId, result.OutputPath);
                        if (preview == null) throw new InvalidOperationException("Project builder returned no preview.");
                        result.Owner = preview.Owner;
                        result.ScenePaths = preview.Scenes;
                        result.EffectiveDefines = preview.Defines;
                        result.Errors.AddRange(preview.Errors);
                    }
                    else
                    {
                        var native = LoadNative(profile);
                        if (native == null) result.Errors.Add("Linked native build profile is missing.");
                        else
                        {
                            result.Owner = AssetDatabase.GetAssetPath(native);
                            if (native != UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile()
                                || EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
                                result.Errors.Add("Activate the exact linked WebGL profile and finish compilation first.");
                            result.ScenePaths = (native.overrideGlobalScenes ? native.scenes : EditorBuildSettings.globalScenes)
                                .Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
                            result.EffectiveDefines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.WebGL)
                                .Split(';').Concat(native.scriptingDefines).Distinct().OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        }
                    }
                    if (result.ScenePaths.Length == 0) result.Errors.Add("The build owner has no enabled scenes.");
                }
                if (checkEnvironment && config.platform == BuildTarget.WebGL
                    && EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
                    result.Errors.Add("Switch to WebGL and finish compilation before building.");
                if (templates.IndexOf("{git-", StringComparison.OrdinalIgnoreCase) >= 0 && GitUtility.IsRefreshing)
                    result.IsRefreshingGit = true;
                if (File.Exists(result.OutputPath) || Directory.Exists(result.OutputPath))
                {
                    if (profile.refuseExistingOutput || profile.HasExternalOwner)
                        result.Errors.Add("Refusing to overwrite existing output: " + result.OutputPath);
                    else result.Warnings.Add("The output already exists. This build may overwrite it.");
                }
                if (profile.confirmedContext != null && profile.confirmedContext != result.Context(profile))
                    result.Errors.Add("Build context changed. Close and confirm the build again.");
            }
            catch (Exception exception)
            {
                result.Errors.Add("Invalid output path: " + exception.Message);
            }
            return result;
        }

        private static string[] GetScenePaths(IEnumerable<SceneSlot> slots) => slots?
            .Where(slot => slot != null && slot.enabled && slot.IsValid)
            .Select(slot => slot.ScenePath).ToArray() ?? Array.Empty<string>();

        public static string GetOutputPath(BuildProfile profile, NoBuildSettings settings)
        {
            if (profile.confirmedOutputPath != null) return profile.confirmedOutputPath;
            profile.resolutionTime = DateTime.Now;
            try
            {
            string folder = BuildNameResolver.Resolve(profile.buildFolder?.template ?? "{project-root}/Builds", profile, settings);
            if (!Path.IsPathRooted(folder)) folder = Path.Combine(Path.GetDirectoryName(Application.dataPath), folder);
            string name = BuildNameResolver.ResolveFileName(profile.buildNameTemplate?.template ?? "{app-version}", profile, settings);
            return Path.GetFullPath(Path.Combine(folder, name + GetExtension(profile.buildConfiguration)));
            }
            finally { profile.resolutionTime = null; }
        }

        internal static UnityEditor.Build.Profile.BuildProfile LoadNative(BuildProfile profile) =>
            AssetDatabase.LoadAssetAtPath<UnityEditor.Build.Profile.BuildProfile>(
                AssetDatabase.GUIDToAssetPath(profile.nativeProfileGuid ?? ""));

        public static string GetExtension(BuildConfiguration config) => config.platform switch
        {
            BuildTarget.Android => config.androidExportProject ? "" : config.androidBuildAppBundle ? ".aab" : ".apk",
            BuildTarget.StandaloneWindows or BuildTarget.StandaloneWindows64 => ".exe",
            BuildTarget.StandaloneOSX => ".app",
            _ => ""
        };
    }
}
