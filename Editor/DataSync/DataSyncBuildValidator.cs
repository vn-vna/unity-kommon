using System.Collections.Generic;
using System.Linq;
using Com.Scheherazade.Common.DataSync;
using Com.Scheherazade.Common.Logging;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Compilation;
using UnityEngine;

namespace Com.Scheherazade.Common.Editor.DataSync
{
    /// <summary>
    /// Blocks player builds whose DataSync configuration references adapters or translators that cannot exist in the
    /// player: missing scripts, empty slots, or scripts compiled only into Editor/test assemblies (e.g. a test fixture
    /// left in the canonical configuration). Without this the player starts with no load adapter.
    /// </summary>
    public sealed class DataSyncBuildValidator : IPreprocessBuildWithReport
    {
        public const string ConfigAssetPath = "Assets/Resources/Integration/Managers/DataSyncConfiguration.asset";

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var config = AssetDatabase.LoadAssetAtPath<DataSyncConfiguration>(ConfigAssetPath);
            List<string> errors = Validate(config);
            if (errors.Count == 0) return;
            throw new BuildFailedException(
                $"DataSync configuration '{ConfigAssetPath}' has {errors.Count} blocking error(s):\n"
                + string.Join("\n", errors));
        }

        [MenuItem("Tools/Scheherazade/DataSync/Validate Configuration For Player Build")]
        private static void ValidateFromMenu()
        {
            List<string> errors = Validate(AssetDatabase.LoadAssetAtPath<DataSyncConfiguration>(ConfigAssetPath));
            if (errors.Count == 0) QuickLog.Info<DataSyncBuildValidator>("DataSync configuration is valid for player builds.");
            else QuickLog.Error<DataSyncBuildValidator>("DataSync configuration is not buildable:\n{0}", string.Join("\n", errors));
        }

        /// <summary>Returns blocking problems; empty when DataSync is disabled (no configuration) or buildable.</summary>
        public static List<string> Validate(DataSyncConfiguration config)
        {
            var errors = new List<string>();
            if (config == null) return errors;

            var playerAssemblies = new HashSet<string>(CompilationPipeline
                .GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies).Select(assembly => assembly.name));
            var projectAssemblies = new HashSet<string>(CompilationPipeline
                .GetAssemblies(AssembliesType.Editor).Select(assembly => assembly.name));

            var serialized = new SerializedObject(config);
            int loadAdapters = CheckList(serialized.FindProperty("_adapters"), "Adapters", errors, playerAssemblies, projectAssemblies);
            CheckGroups(serialized.FindProperty("_saveOrder"), "Save order", errors, playerAssemblies, projectAssemblies);
            int ordered = CheckGroups(serialized.FindProperty("_loadOrder"), "Load order", errors, playerAssemblies, projectAssemblies);
            CheckList(serialized.FindProperty("_translators"), "Translators", errors, playerAssemblies, projectAssemblies);

            // DataSyncDirector falls back to the flat adapter list only when no load-order groups exist.
            bool hasGroups = serialized.FindProperty("_loadOrder") is { isArray: true, arraySize: > 0 };
            if ((hasGroups ? ordered : loadAdapters) == 0)
                errors.Add("No load adapter is configured; the player cannot load or verify saves.");
            return errors;
        }

        private static int CheckGroups(SerializedProperty groups, string label, List<string> errors,
            HashSet<string> playerAssemblies, HashSet<string> projectAssemblies)
        {
            if (groups == null || !groups.isArray) return 0;
            int valid = 0;
            for (int index = 0; index < groups.arraySize; index++)
                valid += CheckList(groups.GetArrayElementAtIndex(index).FindPropertyRelative("_adapters"),
                    $"{label} group {index}", errors, playerAssemblies, projectAssemblies);
            return valid;
        }

        private static int CheckList(SerializedProperty list, string label, List<string> errors,
            HashSet<string> playerAssemblies, HashSet<string> projectAssemblies)
        {
            if (list == null || !list.isArray) return 0;
            int valid = 0;
            for (int index = 0; index < list.arraySize; index++)
            {
                SerializedProperty element = list.GetArrayElementAtIndex(index);
                string slot = $"{label}[{index}]";
                Object value = element.objectReferenceValue;
                if (value == null)
                {
                    errors.Add(element.objectReferenceInstanceIDValue != 0
                        ? $"{slot}: reference is missing or its script cannot be loaded."
                        : $"{slot}: slot is empty.");
                    continue;
                }

                System.Type type = value is ScriptableObject scriptable
                    ? MonoScript.FromScriptableObject(scriptable)?.GetClass()
                    : null;
                if (type == null)
                {
                    errors.Add($"{slot}: '{value.name}' has no loadable script.");
                    continue;
                }

                string assembly = type.Assembly.GetName().Name;
                if (projectAssemblies.Contains(assembly) && !playerAssemblies.Contains(assembly))
                {
                    errors.Add($"{slot}: '{value.name}' ({type.FullName}) is compiled into '{assembly}', which is not part "
                        + $"of player builds (Editor/test-only). Asset: {AssetDatabase.GetAssetPath(value)}");
                    continue;
                }
                valid++;
            }
            return valid;
        }
    }
}
