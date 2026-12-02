using System;
using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Editor
{
    /// <summary>Explicit asset registration; stock Addressables owns catalog, dependencies and content builds.</summary>
    public static class UIAddressableRegistration
    {
        public static AddressableAssetEntry Register(UIPluginDefinition definition, string address, string groupName)
        {
            RequireIdle();
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            definition.Validate();
            UIAddressablePackage.ValidateAddress(address);
            if (string.IsNullOrWhiteSpace(groupName)) throw new ArgumentException("A UI group name is required.", nameof(groupName));
            string path = AssetDatabase.GetAssetPath(definition);
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException("Save the UIPluginDefinition before registering it.");
            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
            return Register(settings, definition, address, groupName);
        }

        public static AddressableAssetEntry Register(AddressableAssetSettings settings, UIPluginDefinition definition, string address, string groupName)
        {
            RequireIdle();
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            definition.Validate();
            UIAddressablePackage.ValidateAddress(address);
            if (string.IsNullOrWhiteSpace(groupName)) throw new ArgumentException("A UI group name is required.", nameof(groupName));
            string path = AssetDatabase.GetAssetPath(definition);
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException("Save the UIPluginDefinition before registering it.");
            // Check before creating or moving anything: never repurpose another owner's key or entry.
            foreach (AddressableAssetGroup existingGroup in settings.groups)
            {
                if (existingGroup == null) continue;
                foreach (AddressableAssetEntry candidate in existingGroup.entries)
                {
                    if (candidate.address == address && candidate.guid != guid)
                        throw new InvalidOperationException("UI Addressable key already belongs to another asset: " + address);
                }
            }
            AddressableAssetEntry existing = settings.FindAssetEntry(guid);
            if (existing != null)
            {
                if (existing.address != address || existing.parentGroup.Name != groupName)
                    throw new InvalidOperationException("UI definition already has a different address/group. Change it explicitly in Addressables Groups: " + path);
                RequireAddressedGroup(existing.parentGroup);
                SaveRegistration(settings, existing.parentGroup);
                return existing;
            }
            AddressableAssetGroup group = settings.FindGroup(groupName);
            if (group == null)
            {
                group = settings.CreateGroup(
                    groupName, false, false, false, null,
                    typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema)
                );
                BundledAssetGroupSchema schema = group.GetSchema<BundledAssetGroupSchema>();
                schema.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kLocalBuildPath);
                schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kLocalLoadPath);
                schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
                schema.IncludeAddressInCatalog = true;
                group.GetSchema<ContentUpdateGroupSchema>().StaticContent = false;
            }
            else RequireAddressedGroup(group);
            AddressableAssetEntry entry = settings.CreateOrMoveEntry(guid, group, false, true);
            entry.SetAddress(address);
            SaveRegistration(settings, group);
            return entry;
        }

        public static void EnableStandardPlayerBuild()
        {
            RequireIdle();
            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
            settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.BuildWithPlayer;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
        }

        public static AddressablesPlayerBuildResult BuildContent()
        {
            RequireIdle();
            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null) throw new InvalidOperationException("Register the UI definitions before building Addressables content.");
            AddressablesPlayerBuildResult result;
            AddressableAssetSettings.BuildPlayerContent(out result);
            if (result == null || !string.IsNullOrEmpty(result.Error))
                throw new InvalidDataException("Addressables content build failed: " + (result == null ? "No build result." : result.Error));
            return result;
        }

        private static void RequireIdle()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling
                || EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer)
                throw new InvalidOperationException("Addressables UI registration/build requires an idle, stopped Editor.");
        }

        private static void RequireAddressedGroup(AddressableAssetGroup group)
        {
            BundledAssetGroupSchema schema = group.GetSchema<BundledAssetGroupSchema>();
            if (schema == null || !schema.IncludeAddressInCatalog)
                throw new InvalidOperationException("Existing group must include a bundled schema and addresses in its catalog: " + group.Name);
        }

        private static void SaveRegistration(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            // Entries and schemas are separate serialized assets, not children of the settings file.
            foreach (AddressableAssetGroupSchema schema in group.Schemas) AssetDatabase.SaveAssetIfDirty(schema);
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(settings);
        }
    }
}
