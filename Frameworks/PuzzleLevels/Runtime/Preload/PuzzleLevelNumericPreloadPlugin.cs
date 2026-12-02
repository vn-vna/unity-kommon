using System;
using System.Globalization;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels
{
    [CreateAssetMenu(fileName = "NumericPreloadPlugin",
        menuName = "Scheherazade/Puzzle Levels/Preload Plugins/Numeric Pattern")]
    public sealed class PuzzleLevelNumericPreloadPlugin : PuzzleLevelPreloadPlugin
    {
        #region Serialized Fields

        [SerializeField, Tooltip("Exactly one {index} or zero-padded token such as {index:000}. Example: chapter1_level_{index:000}. No other braces.")]
        private string idPattern = "level_{index}";
        [SerializeField, Tooltip("Offset from the anchor index for the first candidate. Negative offsets are allowed.")]
        private int offset = 1;
        [SerializeField, Min(1)] private int step = 1;
        [SerializeField, Range(1, 32)] private int count = 2;
        [SerializeField] private long minimumIndex;
        [SerializeField] private long maximumIndex = int.MaxValue;

        #endregion

        #region Public Methods

        public override void CollectCandidates(PuzzleLevelPreloadContext context, PuzzleLevelPreloadCandidates candidates)
        {
            ParsePattern(out string prefix, out string suffix, out string format);
            if (step < 1 || count < 1 || count > 32 || minimumIndex < 0 || maximumIndex < minimumIndex)
                throw new InvalidOperationException("Numeric preload needs a positive step, count 1–32 and a valid nonnegative index range.");
            string anchor = context.AnchorLevelId;
            if (anchor == null || !anchor.StartsWith(prefix, StringComparison.Ordinal)
                || !anchor.EndsWith(suffix, StringComparison.Ordinal)) return;
            int length = anchor.Length - prefix.Length - suffix.Length;
            if (length < 1 || length > 19) return;
            string digits = anchor.Substring(prefix.Length, length);
            if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long index)) return;
            if (!string.Equals(prefix + index.ToString(format, CultureInfo.InvariantCulture) + suffix, anchor, StringComparison.Ordinal)) return;

            for (int i = 0; i < count && !candidates.IsFull; i++)
            {
                long next;
                try { next = checked(index + offset + (long)i * step); }
                catch (OverflowException) { break; }
                if (next < minimumIndex || next > maximumIndex) continue;
                candidates.TryAdd(prefix + next.ToString(format, CultureInfo.InvariantCulture) + suffix);
            }
        }

        #endregion

        #region Private Methods

        private void ParsePattern(out string prefix, out string suffix, out string format)
        {
            string pattern = idPattern ?? string.Empty;
            int start = pattern.IndexOf("{index", StringComparison.Ordinal);
            int end = start < 0 ? -1 : pattern.IndexOf('}', start);
            if (start < 0 || end < 0 || pattern.Length > PuzzleLevelPreloadCandidates.MaximumIdLength)
                throw new FormatException("ID pattern requires one {index} or {index:000} token and at most 512 characters.");
            prefix = pattern.Substring(0, start);
            suffix = pattern.Substring(end + 1);
            string token = pattern.Substring(start + 1, end - start - 1);
            if (prefix.IndexOf('{') >= 0 || prefix.IndexOf('}') >= 0
                || suffix.IndexOf('{') >= 0 || suffix.IndexOf('}') >= 0)
                throw new FormatException("ID pattern must contain exactly one index token and no other braces.");
            format = "0";
            if (token == "index") return;
            if (!token.StartsWith("index:", StringComparison.Ordinal)) throw new FormatException("Invalid index token.");
            format = token.Substring(6);
            if (format.Length < 1 || format.Length > 19) throw new FormatException("Index padding must contain 1–19 zeros.");
            for (int i = 0; i < format.Length; i++)
                if (format[i] != '0') throw new FormatException("Only zero padding is supported, for example {index:000}.");
        }

        #endregion
    }
}
