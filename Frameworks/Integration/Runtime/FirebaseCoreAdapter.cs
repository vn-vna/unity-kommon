using System;
using System.Threading.Tasks;

#if FIREBASE_APP && !CREATIVE_SIMULATOR_BUILD && !CREATIVE_CORE_GAME && !PLA_CREATIVE_BUILD && !CREATIVE_WEBGL && !UNITY_LUNA && (UNITY_EDITOR || UNITY_ANDROID || UNITY_IOS)
using Firebase;
using UnityEngine;
#endif

namespace Com.Scheherazade.Common.Integration
{
    internal static class FirebaseCoreAdapter
    {
#if FIREBASE_APP && !CREATIVE_SIMULATOR_BUILD && !CREATIVE_CORE_GAME && !PLA_CREATIVE_BUILD && !CREATIVE_WEBGL && !UNITY_LUNA && (UNITY_EDITOR || UNITY_ANDROID || UNITY_IOS)
        // A dependency check cannot be cancelled. Retain only its in-flight
        // barrier across reload-disabled sessions; never adopt its readiness.
        // Read and assign this field only on Unity's main thread.
        private static Task<DependencyStatus> _dependencyCheck;

        internal static async Task InitializeAsync(Func<bool> isAlive)
        {
            try
            {
                await Awaitable.MainThreadAsync();
                while (isAlive() && _dependencyCheck != null && !_dependencyCheck.IsCompleted)
                {
                    var previousCheck = _dependencyCheck;
                    // Only wait for settlement; the originating attempt owns the result.
                    await Task.WhenAny(previousCheck).ConfigureAwait(false);
                    await Awaitable.MainThreadAsync();
                }
                if (!isAlive()) return;
                var check = FirebaseApp.CheckAndFixDependenciesAsync();
                _dependencyCheck = check;
                var status = await check.ConfigureAwait(false);

                await Awaitable.MainThreadAsync();
                if (!isAlive()) return;
                if (status == DependencyStatus.UnavailableUpdating || status == DependencyStatus.UnavailableOther)
                    throw new InvalidOperationException($"Firebase Core dependencies are unavailable: {status}.");
                if (status != DependencyStatus.Available)
                    throw new NotSupportedException($"Firebase Core dependencies are unavailable: {status}.");
                if (FirebaseApp.DefaultInstance == null)
                    throw new NotSupportedException("Firebase Core did not provide a default app instance.");
            }
            catch (Exception exception) when (IsNativeSdkUnavailable(exception))
            {
                throw new NotSupportedException("Firebase Core native SDK could not be loaded.", exception);
            }
        }

        private static bool IsNativeSdkUnavailable(Exception exception)
        {
            for (; exception != null; exception = exception.InnerException)
            {
                if (exception is DllNotFoundException || exception is EntryPointNotFoundException
                    || exception is BadImageFormatException)
                    return true;
            }
            return false;
        }
#else
        internal static Task InitializeAsync(Func<bool> isAlive)
        {
#if CREATIVE_SIMULATOR_BUILD || CREATIVE_CORE_GAME || PLA_CREATIVE_BUILD || CREATIVE_WEBGL || UNITY_LUNA
            const string reason = "Firebase Core is disabled in Creative builds.";
#elif !FIREBASE_APP
            const string reason = "Firebase Core SDK package (com.google.firebase.app) is not installed.";
#else
            const string reason = "Firebase Core startup is supported only in the Unity Editor and Android/iOS players.";
#endif
            return Task.FromException(new NotSupportedException(reason));
        }
#endif
    }
}
