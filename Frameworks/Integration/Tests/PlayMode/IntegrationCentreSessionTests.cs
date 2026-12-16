using System;
using System.Reflection;
using Com.Scheherazade.Common.Singleton;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.Integration.PlayMode.Tests
{
    public sealed class IntegrationCentreSessionTests
    {
        [Test]
        public void CentreReplacement_SharesBorrowedReadinessAndRejectsInactiveAccess()
        {
            var instanceField = typeof(SingletonScriptableObject<IntegrationCentre>)
                .GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            var onDisable = typeof(IntegrationCentre)
                .GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic);
            var sessionOwner = typeof(IntegrationCentre)
                .GetField("thirdPartyManager", BindingFlags.Static | BindingFlags.NonPublic);
            var handleOwner = typeof(ThirdPartyReadiness)
                .GetField("_owner", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(instanceField, Is.Not.Null);
            Assert.That(onDisable, Is.Not.Null);
            Assert.That(sessionOwner, Is.Not.Null);
            Assert.That(handleOwner, Is.Not.Null);
            Assert.That(sessionOwner.GetValue(null), Is.Null, "Do not replace an existing session owner.");

            // Read the backing field so that an empty slot does not load a project asset.
            var previous = (IntegrationCentre)instanceField.GetValue(null);
            IntegrationCentre first = null;
            IntegrationCentre replacement = null;
            IntegrationCentre inactive = null;
            try
            {
                first = ScriptableObject.CreateInstance<IntegrationCentre>();
                replacement = ScriptableObject.CreateInstance<IntegrationCentre>();
                inactive = ScriptableObject.CreateInstance<IntegrationCentre>();

                // A ScriptableObject has no enabled toggle. Invoke its disable callback
                // before destroying it so both states can be checked on the managed wrapper.
                IntegrationCentre.Instance = first;
                onDisable.Invoke(inactive, null);
                IntegrationCentre.Instance = inactive;
                Assert.Throws<InvalidOperationException>(() => _ = inactive.ThirdPartyManager);
                IntegrationCentre.Instance = first;
                Object.DestroyImmediate(inactive);
                IntegrationCentre.Instance = inactive;
                Assert.Throws<InvalidOperationException>(() => _ = inactive.ThirdPartyManager);

                IntegrationCentre.Instance = first;
                object owner = IntegrationCentre.Instance.ThirdPartyManager;
                Assert.That(owner, Is.Not.Null);
                Assert.That(owner is IDisposable, Is.False, "Centres borrow readiness, not session ownership.");
                var attachedOwner = handleOwner.GetValue(owner);
                Assert.That(attachedOwner, Is.Not.Null);

                IntegrationCentre.Instance = replacement;
                Assert.That(IntegrationCentre.Instance.ThirdPartyManager, Is.SameAs(owner));
                Object.DestroyImmediate(first);
                Assert.That(IntegrationCentre.Instance, Is.SameAs(replacement));
                Assert.That(replacement.ThirdPartyManager, Is.SameAs(owner));
                Assert.That(handleOwner.GetValue(owner), Is.SameAs(attachedOwner));

                Object.DestroyImmediate(replacement);
                Assert.Throws<InvalidOperationException>(() => _ = replacement.ThirdPartyManager);
                Assert.That(handleOwner.GetValue(owner), Is.Null, "The cached handle must lose SDK authority.");
            }
            finally
            {
                try
                {
                    if (inactive != null) Object.DestroyImmediate(inactive);
                    if (first != null) Object.DestroyImmediate(first);
                    if (replacement != null) Object.DestroyImmediate(replacement);
                }
                finally
                {
                    IntegrationCentre.Instance = previous;
                }
            }
        }
    }
}
