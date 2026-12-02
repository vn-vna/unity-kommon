using System;
using System.Collections.Generic;
using UnityEditor.Build.Reporting;

namespace Com.Scheherazade.Common.NoBuild.Editor
{
    public sealed class NoBuildProjectBuildPreview
    {
        public readonly string Owner;
        public readonly string[] Scenes, Defines, Errors;
        public NoBuildProjectBuildPreview(string owner, string[] scenes, string[] defines, string[] errors)
        {
            Owner = owner;
            Scenes = (string[])(scenes ?? Array.Empty<string>()).Clone();
            Defines = (string[])(defines ?? Array.Empty<string>()).Clone();
            Errors = (string[])(errors ?? Array.Empty<string>()).Clone();
        }
    }

    public static class NoBuildProjectBuilders
    {
        private sealed class Entry
        {
            internal Func<string, NoBuildProjectBuildPreview> Inspect;
            internal Func<string, BuildReport> Build;
        }
        private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
        public static void Register(string id, Func<string, NoBuildProjectBuildPreview> inspect, Func<string, BuildReport> build)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Builder ID is required.", nameof(id));
            if (inspect == null || build == null) throw new ArgumentNullException();
            if (Entries.ContainsKey(id)) throw new InvalidOperationException("Builder already registered: " + id);
            Entries.Add(id, new Entry { Inspect = inspect, Build = build });
        }
        internal static NoBuildProjectBuildPreview Inspect(string id, string path) =>
            Entries.TryGetValue(id, out var entry) ? entry.Inspect(path)
                : new NoBuildProjectBuildPreview(id, null, null, new[] { "Project builder is not registered: " + id });
        internal static BuildReport Build(string id, string path) =>
            Entries.TryGetValue(id, out var entry) ? entry.Build(path)
                : throw new InvalidOperationException("Project builder is not registered: " + id);
    }
}
