using System;
using System.IO;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    /// <summary>One Addressables definition lease, including its complete presentation dependencies.</summary>
    public sealed class UIAddressablePackage : IUIPluginPackage
    {
        public UIPluginDefinition Definition { get; private set; }
        public GameObject Prefab => Definition != null ? Definition.Prefab : null;
        public static int PendingLoadCount { get; private set; }
        public static int LiveLeaseCount { get; private set; }

        private AsyncOperationHandle<UIPluginDefinition> _handle;
        private bool _disposed;

        private UIAddressablePackage(AsyncOperationHandle<UIPluginDefinition> handle)
        {
            _handle = handle;
            Definition = handle.Result;
            LiveLeaseCount++;
        }

        public static async Awaitable<UIAddressablePackage> LoadAsync(string address, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateAddress(address);
            AsyncOperationHandle<UIPluginDefinition> handle = default;
            bool transferred = false;
            PendingLoadCount++;
            try
            {
                handle = Addressables.LoadAssetAsync<UIPluginDefinition>(address);
                // Addressables cannot cancel this operation. Drain it, then discard a cancelled result.
                while (!handle.IsDone)
                {
                    await Awaitable.NextFrameAsync();
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result == null)
                {
                    throw new InvalidDataException(
                        "Cannot load UI Addressable '" + address + "'. Register the UIPluginDefinition and build Addressables content for this target.",
                        handle.OperationException
                    );
                }
                handle.Result.Validate();
                var package = new UIAddressablePackage(handle);
                transferred = true;
                return package;
            }
            finally
            {
                if (!transferred && handle.IsValid()) Addressables.Release(handle);
                PendingLoadCount--;
            }
        }

        public static void ValidateAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address) || address.Length > 256 || address != address.Trim())
                throw new ArgumentException("Use a nonempty Addressables asset key of at most 256 characters.", nameof(address));
            foreach (char character in address)
            {
                if (char.IsControl(character))
                    throw new ArgumentException("Addressables UI keys cannot contain control characters.", nameof(address));
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Definition = null;
            try
            {
                if (_handle.IsValid()) Addressables.Release(_handle);
            }
            finally
            {
                _handle = default;
                LiveLeaseCount--;
            }
        }
    }
}
