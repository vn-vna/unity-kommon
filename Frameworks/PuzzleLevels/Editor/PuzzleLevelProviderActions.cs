using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor
{
    internal static class PuzzleLevelProviderActions
    {
        internal static bool Attach(ScriptableObject manager, ScriptableObject provider)
        {
            if (manager == null || provider is not Com.Scheherazade.Common.AsyncResourceLoader.IAsyncResourceProvider<TextAsset>)
            {
                return false;
            }

            var references = new List<ScriptableObject>(GetReferences(manager));
            if (references.Contains(provider)) return false;
            references.Add(provider);
            WriteReferences(manager, references);
            return true;
        }

        internal static ScriptableObject[] GetReferences(ScriptableObject manager)
        {
            using SerializedObject serialized = new SerializedObject(manager);
            SerializedProperty providers = serialized.FindProperty("initialProviders");
            ScriptableObject[] result = new ScriptableObject[providers?.arraySize ?? 0];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = providers.GetArrayElementAtIndex(i).objectReferenceValue
                    as ScriptableObject;
            }

            return result;
        }

        internal static bool Detach(ScriptableObject manager, ScriptableObject provider)
        {
            if (manager == null || provider == null)
            {
                return false;
            }

            ScriptableObject[] original = GetReferences(manager);
            List<ScriptableObject> remaining = new List<ScriptableObject>(original.Length);
            foreach (ScriptableObject reference in original)
            {
                if (reference != provider)
                {
                    remaining.Add(reference);
                }
            }

            if (remaining.Count == original.Length)
            {
                return false;
            }

            WriteReferences(manager, remaining);
            return true;
        }

        internal static List<string> FindDependents(
            ScriptableObject provider,
            ScriptableObject detachingManager)
        {
            string providerPath = AssetDatabase.GetAssetPath(provider);
            string managerPath = AssetDatabase.GetAssetPath(detachingManager);
            List<string> dependents = new List<string>();
            HashSet<string> inspected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string guid in AssetDatabase.FindAssets("t:ScriptableObject"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path == providerPath || path == managerPath || !inspected.Add(path))
                {
                    continue;
                }

                foreach (string dependency in AssetDatabase.GetDependencies(path, false))
                {
                    if (dependency == providerPath)
                    {
                        dependents.Add(path);
                        break;
                    }
                }
            }

            dependents.Sort(StringComparer.Ordinal);
            return dependents;
        }

        internal static bool TryDelete(
            ScriptableObject manager,
            ScriptableObject provider,
            Func<string, bool> moveToTrash,
            out string error)
        {
            error = null;
            if (manager == null || provider == null || moveToTrash == null)
            {
                error = "The provider or manager is no longer available.";
                return false;
            }

            ScriptableObject[] original = GetReferences(manager);
            if (Array.IndexOf(original, provider) < 0)
            {
                error = "The selected provider is no longer attached to this manager.";
                return false;
            }

            string path = AssetDatabase.GetAssetPath(provider);
            if (string.IsNullOrEmpty(path) || AssetDatabase.LoadMainAssetAtPath(path) != provider)
            {
                error = "Only a standalone provider asset can be moved to the trash.";
                return false;
            }

            List<string> dependents = FindDependents(provider, manager);
            if (dependents.Count > 0)
            {
                error = "Remove the provider's remaining references before deleting it:\n"
                    + string.Join("\n", dependents);
                return false;
            }

            List<ScriptableObject> remaining = new List<ScriptableObject>(original.Length);
            foreach (ScriptableObject reference in original)
            {
                if (reference != provider)
                {
                    remaining.Add(reference);
                }
            }

            try
            {
                if (!moveToTrash(path))
                {
                    error = "The provider could not be moved to the trash.";
                    return false;
                }
            }
            catch (Exception exception)
            {
                error = "The provider could not be moved to the trash: " + exception.Message;
                return false;
            }

            try
            {
                // OS trash is not a Unity Undo operation. Commit references only
                // after success, so a failed trash operation has no Undo side effects.
                WriteReferences(manager, remaining, false);
                return true;
            }
            catch (Exception exception)
            {
                error = "The provider was moved to the trash, but its manager "
                    + "references could not be saved. Review the configuration: "
                    + exception.Message;
                return false;
            }
        }

        private static void WriteReferences(
            ScriptableObject manager,
            IReadOnlyList<ScriptableObject> references,
            bool recordUndo = true)
        {
            if (recordUndo)
            {
                Undo.RecordObject(manager, "Change Puzzle Level Provider References");
            }

            using SerializedObject serialized = new SerializedObject(manager);
            SerializedProperty providers = serialized.FindProperty("initialProviders");
            providers.arraySize = references.Count;
            for (int i = 0; i < references.Count; i++)
            {
                providers.GetArrayElementAtIndex(i).objectReferenceValue = references[i];
            }

            if (recordUndo)
            {
                serialized.ApplyModifiedProperties();
            }
            else
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(manager);
            if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(manager)))
            {
                AssetDatabase.SaveAssetIfDirty(manager);
            }
        }
    }
}
