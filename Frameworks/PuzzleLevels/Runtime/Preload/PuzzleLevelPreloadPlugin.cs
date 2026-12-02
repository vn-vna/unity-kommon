using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels
{
    [Flags]
    public enum PuzzleLevelPreloadTrigger
    {
        LevelRequested = 1,
        LevelLoaded = 2
    }

    public enum PuzzleLevelPreloadAnchor
    {
        TriggeringLevel,
        LastRequestedLevel,
        LastLoadedLevel
    }

    public readonly struct PuzzleLevelPreloadContext
    {
        private static readonly IReadOnlyDictionary<string, string> EmptyTags
            = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

        public PuzzleLevelPreloadTrigger Trigger { get; }
        public string TriggeringLevelId { get; }
        public string LastRequestedLevelId { get; }
        public string LastLoadedLevelId { get; }
        public string AnchorLevelId { get; }
        public IReadOnlyDictionary<string, string> CustomTags { get; }

        public PuzzleLevelPreloadContext(
            PuzzleLevelPreloadTrigger trigger, string triggeringLevelId,
            string lastRequestedLevelId, string lastLoadedLevelId,
            IReadOnlyDictionary<string, string> customTags = null
        ) : this(trigger, triggeringLevelId, lastRequestedLevelId, lastLoadedLevelId,
            triggeringLevelId, customTags ?? EmptyTags)
        {
        }

        private PuzzleLevelPreloadContext(
            PuzzleLevelPreloadTrigger trigger, string triggeringLevelId,
            string lastRequestedLevelId, string lastLoadedLevelId,
            string anchorLevelId, IReadOnlyDictionary<string, string> customTags
        )
        {
            Trigger = trigger;
            TriggeringLevelId = triggeringLevelId;
            LastRequestedLevelId = lastRequestedLevelId;
            LastLoadedLevelId = lastLoadedLevelId;
            AnchorLevelId = anchorLevelId;
            CustomTags = customTags;
        }

        internal PuzzleLevelPreloadContext WithAnchor(string id)
            => new PuzzleLevelPreloadContext(Trigger, TriggeringLevelId,
                LastRequestedLevelId, LastLoadedLevelId, id, CustomTags);
    }

    /// <summary>Prediction only: implementations must be stateless, synchronous, bounded and side-effect free.</summary>
    public abstract class PuzzleLevelPreloadPlugin : ScriptableObject
    {
        public abstract void CollectCandidates(
            PuzzleLevelPreloadContext context, PuzzleLevelPreloadCandidates candidates);
    }

    public sealed class PuzzleLevelPreloadCandidates
    {
        public const int MaximumIdLength = 512;
        private readonly List<string> _ids = new List<string>();
        private readonly HashSet<string> _unique = new HashSet<string>(StringComparer.Ordinal);
        private readonly string _triggeringId;
        internal string AnchorId { get; set; }
        public int Capacity { get; }
        public int Count => _ids.Count;
        public bool IsFull => Count >= Capacity;

        internal PuzzleLevelPreloadCandidates(int capacity, string triggeringId)
        {
            Capacity = capacity;
            _triggeringId = triggeringId;
        }

        public bool TryAdd(string levelId)
        {
            if (IsFull || string.IsNullOrWhiteSpace(levelId) || levelId.Length > MaximumIdLength
                || string.Equals(levelId, _triggeringId, StringComparison.Ordinal)
                || string.Equals(levelId, AnchorId, StringComparison.Ordinal)
                || !_unique.Add(levelId)) return false;
            _ids.Add(levelId);
            return true;
        }

        internal void Rollback(int count)
        {
            for (int i = _ids.Count - 1; i >= count; i--)
            {
                _unique.Remove(_ids[i]);
                _ids.RemoveAt(i);
            }
        }

        internal string[] Snapshot() => _ids.ToArray();
    }

    public sealed class PuzzleLevelPreloadPlan
    {
        public static PuzzleLevelPreloadPlan Empty { get; } = new PuzzleLevelPreloadPlan(
            Array.Empty<string>(), Array.Empty<string>());
        public IReadOnlyList<string> CandidateIds { get; }
        public IReadOnlyList<string> Diagnostics { get; }

        internal PuzzleLevelPreloadPlan(string[] ids, string[] diagnostics)
        {
            CandidateIds = Array.AsReadOnly(ids);
            Diagnostics = Array.AsReadOnly(diagnostics);
        }
    }
}
