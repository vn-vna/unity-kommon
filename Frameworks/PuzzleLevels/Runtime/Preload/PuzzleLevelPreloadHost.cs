using System;
using System.Collections.Generic;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels
{
    /// <summary>Shared runtime/preview planner. Does not load resources or retain level history.</summary>
    public sealed class PuzzleLevelPreloadHost
    {
        public const int MaximumHooks = 32;
        private bool _evaluating;

        public PuzzleLevelPreloadPlan BuildPlan(
            PuzzleLevelPreloadConfiguration configuration, PuzzleLevelPreloadContext context)
        {
            if (configuration == null || !configuration.IsEnabled) return PuzzleLevelPreloadPlan.Empty;
            if (_evaluating) return Failure("Recursive preload plugin evaluation is not allowed.");
            if (context.Trigger != PuzzleLevelPreloadTrigger.LevelRequested
                && context.Trigger != PuzzleLevelPreloadTrigger.LevelLoaded)
                return Failure("A preview/runtime event must be Requested or Loaded, not a combined/unknown trigger.");
            if (string.IsNullOrWhiteSpace(context.TriggeringLevelId)
                || context.TriggeringLevelId.Length > PuzzleLevelPreloadCandidates.MaximumIdLength)
                return Failure("The triggering level ID is empty or exceeds 512 characters.");

            _evaluating = true;
            try
            {
                var candidates = new PuzzleLevelPreloadCandidates(configuration.MaxCandidatesPerEvent, context.TriggeringLevelId);
                var diagnostics = new List<string>();
                IReadOnlyList<PuzzleLevelPreloadHook> hooks = configuration.Hooks;
                if (hooks.Count > MaximumHooks) diagnostics.Add("Only the first 32 preload hooks are evaluated.");
                for (int i = 0; i < Math.Min(hooks.Count, MaximumHooks) && !candidates.IsFull; i++)
                {
                    PuzzleLevelPreloadHook hook = hooks[i];
                    if (hook == null || !hook.enabled) continue;
                    if ((hook.triggers & ~(PuzzleLevelPreloadTrigger.LevelRequested | PuzzleLevelPreloadTrigger.LevelLoaded)) != 0)
                    {
                        diagnostics.Add($"Hook {i}: unknown preload trigger flags.");
                        continue;
                    }
                    if ((hook.triggers & context.Trigger) == 0) continue;
                    if (hook.plugin == null)
                    {
                        diagnostics.Add($"Hook {i}: no preload plugin assigned.");
                        continue;
                    }

                    string anchor = ResolveAnchor(hook.anchor, context);
                    if (string.IsNullOrWhiteSpace(anchor) || anchor.Length > PuzzleLevelPreloadCandidates.MaximumIdLength)
                    {
                        diagnostics.Add($"Hook {i}: anchor '{hook.anchor}' is unavailable or invalid.");
                        continue;
                    }

                    int checkpoint = candidates.Count;
                    candidates.AnchorId = anchor;
                    try { hook.plugin.CollectCandidates(context.WithAnchor(anchor), candidates); }
                    catch (Exception exception)
                    {
                        candidates.Rollback(checkpoint);
                        diagnostics.Add($"Hook {i} ({hook.plugin.GetType().Name}): {exception.Message}");
                    }
                }
                return new PuzzleLevelPreloadPlan(candidates.Snapshot(), diagnostics.ToArray());
            }
            finally { _evaluating = false; }
        }

        private static string ResolveAnchor(PuzzleLevelPreloadAnchor anchor, PuzzleLevelPreloadContext context)
        {
            switch (anchor)
            {
                case PuzzleLevelPreloadAnchor.TriggeringLevel: return context.TriggeringLevelId;
                case PuzzleLevelPreloadAnchor.LastRequestedLevel: return context.LastRequestedLevelId;
                case PuzzleLevelPreloadAnchor.LastLoadedLevel: return context.LastLoadedLevelId;
                default: return null;
            }
        }

        private static PuzzleLevelPreloadPlan Failure(string diagnostic)
            => new PuzzleLevelPreloadPlan(Array.Empty<string>(), new[] { diagnostic });
    }
}
