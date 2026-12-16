using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

[assembly: InternalsVisibleTo("Com.Scheherazade.Integration.ThirdParty.EditorTests")]

namespace Com.Scheherazade.Common.Integration
{
    // Pin the actual owner, not the borrowed handle, which can be reactivated
    // after a centre replacement. Old provider callbacks must not follow it.
    internal sealed class FirebaseProviderSession
    {
        private readonly ThirdPartyManager _owner;

        internal FirebaseProviderSession(ThirdPartyManager owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        internal static FirebaseProviderSession Capture()
        {
            var centre = IntegrationCentre.Instance;
            if (centre == null)
                throw new InvalidOperationException("Firebase startup requires an IntegrationCentre.");

            var owner = centre.ThirdPartyManager.CurrentOwner;
            if (owner == null || !owner.IsAlive())
                throw new InvalidOperationException("The integration play session is no longer active.");
            return new FirebaseProviderSession(owner);
        }

        internal bool IsCurrent => _owner.IsAlive();
        internal Task EnsureAsync() => _owner.EnsureFirebaseCoreAsync();
    }
}
