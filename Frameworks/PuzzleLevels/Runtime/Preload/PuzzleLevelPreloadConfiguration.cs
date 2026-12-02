using System;
using System.Collections.Generic;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels
{
    [Serializable]
    public sealed class PuzzleLevelPreloadHook
    {
        public bool enabled = true;
        public PuzzleLevelPreloadTrigger triggers = PuzzleLevelPreloadTrigger.LevelLoaded;
        public PuzzleLevelPreloadAnchor anchor = PuzzleLevelPreloadAnchor.TriggeringLevel;
        public PuzzleLevelPreloadPlugin plugin;
    }

    [CreateAssetMenu(fileName = "PuzzleLevelPreloadConfiguration",
        menuName = "Scheherazade/Puzzle Levels/Preload Configuration")]
    public sealed class PuzzleLevelPreloadConfiguration : ScriptableObject
    {
        #region Properties

        public bool IsEnabled => enabled;
        public int MaxCandidatesPerEvent => Mathf.Clamp(maxCandidatesPerEvent, 1, 32);
        public IReadOnlyList<PuzzleLevelPreloadHook> Hooks
            => hooks ?? (IReadOnlyList<PuzzleLevelPreloadHook>)Array.Empty<PuzzleLevelPreloadHook>();

        #endregion

        #region Serialized Fields

        [SerializeField, Tooltip("Stops new hook evaluations when off. Already admitted preloads remain until completed or canceled.")]
        private bool enabled = true;

        [SerializeField, Range(1, 32), Tooltip("Maximum unique proposals per foreground event. Queue capacity independently limits admission.")]
        private int maxCandidatesPerEvent = 2;

        [SerializeField, Tooltip("Evaluated in order. Only the first 32 hooks are inspected. Background preloads never trigger hooks.")]
        private List<PuzzleLevelPreloadHook> hooks = new List<PuzzleLevelPreloadHook>();

        #endregion
    }
}
