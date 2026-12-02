#if PLA_CREATIVE_BUILD
using Awaitable = System.Threading.Tasks.Task;
using AwaitableBool = System.Threading.Tasks.Task<bool>;
using FrameAwaitable = Com.Scheherazade.Common.Threading.CreativeFrameTiming;
#else
using AwaitableBool = UnityEngine.Awaitable<bool>;
using FrameAwaitable = UnityEngine.Awaitable;
#endif
using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Logging;
using UnityEngine;

namespace Com.Scheherazade.Common.Haptics
{
    /// <summary>
    /// Static facade over <see cref="HapticManager"/>. All methods are null-safe
    /// and log via QuickLog. This is the fire-and-forget surface game code calls.
    ///
    /// Deliberately NOT a static class: QuickLog.Warning&lt;T&gt; requires a
    /// non-static generic type argument (CS0718); a private ctor keeps the
    /// surface purely static.
    /// </summary>
    public class Haptics
    {
        private static bool _enabled = true;
        private static float _intensityScale = 1f;
        /// <summary>Device-local user multiplier. Changes cancel old timelines immediately.</summary>
        public static float IntensityScale
        {
            get => _intensityScale;
            set
            {
                float next = float.IsNaN(value) || float.IsInfinity(value) ? 1f : Mathf.Clamp01(value);
                if (_intensityScale == next) return;
                _intensityScale = next;
                StopAll();
            }
        }

        private Haptics() { }

        public static bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value)
                {
                    return;
                }

                _enabled = value;
                if (!_enabled)
                {
                    StopAll();
                }
            }
        }

        public static bool IsReady => HapticManager.Instance != null;

        public static bool Initialize()
        {
            return HapticManager.TryCreateIfConfigured();
        }

        public static async AwaitableBool InitializeAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool initialized = Initialize();
            await FrameAwaitable.NextFrameAsync();

            cancellationToken.ThrowIfCancellationRequested();
            return initialized && IsReady;
        }

        public static Task<bool> InitializeTaskAsync(
            CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
#if PLA_CREATIVE_BUILD && UNITY_LUNA
                return Com.Scheherazade.Common.Compatibility.CreativeTasks.FromCanceled<bool>(cancellationToken);
#else
                return Task.FromCanceled<bool>(cancellationToken);
#endif
            }

            return Task.FromResult(Initialize() && IsReady);
        }

        public static IEnumerator InitializeCoroutine(
            Action<bool> onInitialized = null)
        {
            bool initialized = Initialize();
            yield return null;
            onInitialized?.Invoke(initialized && IsReady);
        }

        public static HapticHandle PlayRhythm(string rhythmId, float intensityScale = 1f)
        {
            if (!Enabled || !EnsureReady("PlayRhythm"))
            {
                return HapticHandle.Invalid;
            }

            return HapticManager.Instance.PlayRhythm(rhythmId, intensityScale);
        }

        public static HapticHandle PlayRhythm(HapticRhythm rhythm, float intensityScale = 1f)
        {
            if (!Enabled || !EnsureReady("PlayRhythm"))
            {
                return HapticHandle.Invalid;
            }

            return HapticManager.Instance.PlayRhythm(rhythm, intensityScale);
        }

        public static void Stop(HapticHandle handle)
        {
            if (HapticManager.Instance != null)
            {
                HapticManager.Instance.Stop(handle);
            }
        }

        public static void Pause(HapticHandle handle)
        {
            if (HapticManager.Instance != null)
            {
                HapticManager.Instance.Pause(handle);
            }
        }

        public static void Resume(HapticHandle handle)
        {
            if (HapticManager.Instance != null)
            {
                HapticManager.Instance.Resume(handle);
            }
        }

        public static void StopAll()
        {
            if (HapticManager.Instance != null)
            {
                HapticManager.Instance.StopAll();
            }
        }

        public static void Cue(
            HapticWaveformType type,
            float intensity = 1f,
            float durationSeconds = 0.05f)
        {
            if (Enabled && HapticManager.Instance != null)
            {
                HapticManager.Instance.Cue(type, intensity, durationSeconds);
            }
        }

        public static bool Supports(HapticWaveformType type)
        {
            return IsReady && HapticManager.Instance.Supports(type);
        }

        #region Private Methods

        private static bool EnsureReady(string operation)
        {
            if (HapticManager.Instance != null)
            {
                return true;
            }

            if (Initialize())
            {
                return true;
            }

            if (HapticManager.Instance == null)
            {
                QuickLog.Warning<Haptics>(
                    "{0} ignored: no HapticConfiguration was found.", operation);
                return false;
            }

            return true;
        }

        #endregion
    }
}
