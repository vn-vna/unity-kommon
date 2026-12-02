using System;

namespace Com.Scheherazade.Common.AsyncResourceLoader
{
    public static class AsyncResourceProviderGraph
    {
        private const int MaximumWrapperDepth = 64;

        public static void Validate<ResourceType>(
            IAsyncResourceProvider<ResourceType> provider
        ) where ResourceType : UnityEngine.Object
        {
            ValidateChain(provider, false);
            ValidateChain(provider, true);
        }

        private static void ValidateChain<ResourceType>(
            IAsyncResourceProvider<ResourceType> provider,
            bool active
        ) where ResourceType : UnityEngine.Object
        {
            IAsyncResourceProvider<ResourceType> slow = provider;
            IAsyncResourceProvider<ResourceType> current = provider;

            for (int depth = 0; depth <= MaximumWrapperDepth; depth++)
            {
                if (current is not IAsyncResourceProviderWrapper)
                {
                    return;
                }

                if (depth == MaximumWrapperDepth)
                {
                    break;
                }

                current = GetWrappedProvider(current, active);
                if ((depth & 1) != 0)
                {
                    slow = GetWrappedProvider(slow, active);
                }

                if (ReferenceEquals(slow, current))
                {
                    throw new InvalidOperationException(
                        "Resource provider graph contains a wrapper cycle.");
                }
            }

            throw new InvalidOperationException(
                $"Resource provider graph exceeds {MaximumWrapperDepth} wrapper steps.");
        }

        private static IAsyncResourceProvider<ResourceType> GetWrappedProvider<ResourceType>(
            IAsyncResourceProvider<ResourceType> provider,
            bool active
        ) where ResourceType : UnityEngine.Object
        {
            if (provider is not IAsyncResourceProviderWrapper wrapper)
            {
                return null;
            }

            object candidate = active
                ? wrapper.ActiveWrappedProvider
                : wrapper.WrappedProviderAsset;
            if (candidate is IAsyncResourceProvider<ResourceType> wrappedProvider
                && (candidate is not UnityEngine.Object unityObject || unityObject != null))
            {
                return wrappedProvider;
            }

            throw new InvalidOperationException(
                $"Provider '{provider.GetType().Name}' requires a wrapped "
                + $"provider for {typeof(ResourceType).Name}.");
        }
    }
}
