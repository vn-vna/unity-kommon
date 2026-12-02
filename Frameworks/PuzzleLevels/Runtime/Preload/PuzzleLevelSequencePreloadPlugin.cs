using System;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels
{
    [CreateAssetMenu(fileName = "SequencePreloadPlugin",
        menuName = "Scheherazade/Puzzle Levels/Preload Plugins/Authored Sequence")]
    public sealed class PuzzleLevelSequencePreloadPlugin : PuzzleLevelPreloadPlugin
    {
        #region Serialized Fields

        [SerializeField, Tooltip("Explicit play order, not filename order. At most 4096 entries. Repeated anchor IDs are ambiguous and require a custom progression-aware plugin.")]
        private string[] levelIds = Array.Empty<string>();
        [SerializeField, Range(1, 32)] private int count = 2;

        #endregion

        #region Public Methods

        public override void CollectCandidates(PuzzleLevelPreloadContext context, PuzzleLevelPreloadCandidates candidates)
        {
            if (levelIds == null) return;
            if (levelIds.Length > 4096 || count < 1 || count > 32)
                throw new InvalidOperationException("Sequence preload supports at most 4096 entries and lookahead 1–32.");
            int anchor = -1;
            for (int i = 0; i < levelIds.Length; i++)
            {
                if (!string.Equals(levelIds[i], context.AnchorLevelId, StringComparison.Ordinal)) continue;
                if (anchor >= 0) throw new InvalidOperationException(
                    $"Sequence anchor '{context.AnchorLevelId}' occurs more than once. Use a progression-aware custom plugin.");
                anchor = i;
            }
            if (anchor < 0) return;
            for (int i = anchor + 1; i < levelIds.Length && i <= anchor + count && !candidates.IsFull; i++)
                candidates.TryAdd(levelIds[i]);
        }

        #endregion
    }
}
