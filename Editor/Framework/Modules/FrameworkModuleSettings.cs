using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;

namespace Com.Scheherazade.Common.Frameworks.Editor
{
    public sealed class FrameworkModuleDefinition
    {
        public string Id { get; }
        public string DisplayName { get; }
        public string DisableSymbol => "SCHEHERAZADE_DISABLE_" + Id;
        public string RuntimeAssembly { get; }
        public string SettingsPath => "Project/Framework/" + DisplayName;
        public bool HasSettingsProvider { get; }
        public IReadOnlyList<string> Dependencies { get; }

        internal FrameworkModuleDefinition(
            string id, string displayName, string assemblySuffix,
            bool hasSettingsProvider = false, params string[] dependencies
        )
        {
            Id = id;
            DisplayName = displayName;
            RuntimeAssembly = "Com.Scheherazade." + assemblySuffix;
            HasSettingsProvider = hasSettingsProvider;
            Dependencies = Array.AsReadOnly(dependencies);
        }
    }

    /// <summary>Editor-only compile policy. PlayerSettings remains the sole saved state.</summary>
    public static class FrameworkModuleSettings
    {
        public static IReadOnlyList<FrameworkModuleDefinition> Modules { get; }
            = Array.AsReadOnly(new[]
            {
                new FrameworkModuleDefinition("ACHIEVEMENT", "Achievements", "Achievement", true),
                new FrameworkModuleDefinition("CONVEYOR_SYSTEM", "Conveyor System", "ConveyorSystem"),
                new FrameworkModuleDefinition("DEBUG_CALLER", "Debug Caller", "DebugCaller"),
                new FrameworkModuleDefinition("DIRECT_COMMAND", "Direct Command", "DirectCommand", true),
                new FrameworkModuleDefinition("ECONOMY", "Economy", "Economy", false, "ITEM_DATABASE"),
                new FrameworkModuleDefinition("GRID_SYSTEM", "Grid System", "GridSystem"),
                new FrameworkModuleDefinition("HAPTICS", "Haptics", "Haptics", true),
                new FrameworkModuleDefinition("ITEM_DATABASE", "Item Database", "ItemDatabase", true),
                new FrameworkModuleDefinition("LEADERBOARD", "Leaderboards", "Leaderboard", true),
                new FrameworkModuleDefinition("PARALLEL_COLLECTOR_QUEUE", "Parallel Collector Queue", "ParallelCollectorQueue"),
                new FrameworkModuleDefinition("PUZZLE_LEVELS", "Puzzle Levels", "PuzzleLevels", true),
                new FrameworkModuleDefinition("SAND_ENGINE", "Sand Engine", "SandEngine", false, "GRID_SYSTEM"),
                new FrameworkModuleDefinition("SCREEN_SPLASH", "Screen Splash", "ScreenSplash"),
                new FrameworkModuleDefinition("SOUND", "Sounds", "Sound", true),
                new FrameworkModuleDefinition("USER_IDENTITY", "User Identity", "UserIdentity", true),
                new FrameworkModuleDefinition("USER_INTERFACE", "User Interface", "UserInterface", false, "HAPTICS")
            });

        public static NamedBuildTarget ActiveTarget
        {
            get
            {
                BuildTargetGroup group = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget);
                return group == BuildTargetGroup.Standalone
                    && EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server
                    ? NamedBuildTarget.Server
                    : NamedBuildTarget.FromBuildTargetGroup(group);
            }
        }

        public static FrameworkModuleDefinition Find(string id)
        {
            foreach (FrameworkModuleDefinition module in Modules)
            {
                if (module.Id == id) return module;
            }

            throw new ArgumentException("Unknown framework module: " + id, nameof(id));
        }

        public static HashSet<string> ParseDefines(string value)
        {
            return new HashSet<string>(
                (value ?? string.Empty).Split(';').Select(part => part.Trim()).Where(part => part.Length != 0),
                StringComparer.Ordinal
            );
        }

        public static bool IsEnabled(FrameworkModuleDefinition module, ISet<string> defines)
        {
            if (defines.Contains(module.DisableSymbol)) return false;
            foreach (string dependency in module.Dependencies)
            {
                if (!IsEnabled(Find(dependency), defines)) return false;
            }

            return true;
        }

        public static string ChangeDefines(string current, string moduleId, bool enabled)
        {
            HashSet<string> original = ParseDefines(current);
            HashSet<string> updated = new HashSet<string>(original, StringComparer.Ordinal);
            FrameworkModuleDefinition module = Find(moduleId);
            if (enabled)
            {
                EnableWithDependencies(module, updated);
            }
            else
            {
                updated.Add(module.DisableSymbol);
            }

            return updated.SetEquals(original)
                ? current ?? string.Empty
                : string.Join(";", updated.OrderBy(symbol => symbol, StringComparer.Ordinal));
        }

        public static IReadOnlyList<FrameworkModuleDefinition> GetAffected(string before, string after)
        {
            HashSet<string> previous = ParseDefines(before);
            HashSet<string> next = ParseDefines(after);
            return Modules.Where(module => IsEnabled(module, previous) != IsEnabled(module, next)).ToArray();
        }

        public static bool ApplyChange(
            string moduleId, bool enabled, NamedBuildTarget target, string expectedDefines
        )
        {
            return ApplyChanges(ChangeDefines(expectedDefines, moduleId, enabled), target, expectedDefines);
        }

        public static bool ApplyChanges(string proposedDefines, NamedBuildTarget target, string expectedDefines)
        {
            if (!target.Equals(ActiveTarget))
            {
                throw new InvalidOperationException("The active build target changed. Review the framework settings again.");
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                throw new InvalidOperationException("Wait for Unity to finish compiling/importing and exit Play Mode before changing frameworks.");
            }

            string current = PlayerSettings.GetScriptingDefineSymbols(target);
            if (!ParseDefines(current).SetEquals(ParseDefines(expectedDefines)))
            {
                throw new InvalidOperationException("Scripting definitions changed. Review the framework settings again.");
            }

            HashSet<string> updated = ParseDefines(proposedDefines);
            HashSet<string> unrelatedBefore = ParseDefines(current);
            HashSet<string> unrelatedAfter = new HashSet<string>(updated, StringComparer.Ordinal);
            foreach (FrameworkModuleDefinition module in Modules)
            {
                unrelatedBefore.Remove(module.DisableSymbol);
                unrelatedAfter.Remove(module.DisableSymbol);
            }

            if (!unrelatedBefore.SetEquals(unrelatedAfter))
            {
                throw new InvalidOperationException("Framework changes cannot modify unrelated scripting definitions.");
            }

            if (ParseDefines(current).SetEquals(updated)) return false;
            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", updated.OrderBy(symbol => symbol, StringComparer.Ordinal)));
            return true;
        }

        private static void EnableWithDependencies(FrameworkModuleDefinition module, ISet<string> defines)
        {
            defines.Remove(module.DisableSymbol);
            foreach (string dependency in module.Dependencies)
            {
                EnableWithDependencies(Find(dependency), defines);
            }
        }
    }
}
