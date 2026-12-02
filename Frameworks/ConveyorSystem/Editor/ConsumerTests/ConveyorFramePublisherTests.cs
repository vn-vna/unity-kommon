using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem.ConsumerTests
{
    // Public contracts only: a backend that publishes complete frame items itself (IConveyorFramePublisher).
    public sealed class ConveyorFramePublisherTests
    {
        private ConveyorWorld _world;

        [TearDown]
        public void Cleanup()
        {
            if (_world == null) return;
            ConveyorRuntimeTests.Drain(_world);
            _world.Shutdown(ConveyorShutdownDisposition.Discard);
            _world = null;
        }

        [Test]
        public void PublishedFrameCarriesBackendItemsThatMatchWorldPayloadsAndOwnership()
        {
            ConveyorRuntime runtime = Create(out PublishingProvider provider, 8);
            var handles = new List<ConveyorPayloadHandle>();
            for (int index = 0; index < 5; index++) handles.Add(ConveyorRuntimeTests.Insert(_world, runtime, 100 + index, 0, index));
            int copies = provider.Created.FrameCopies;
            _world.Tick(0.1);
            ConveyorTransportFrame frame = runtime.Frame;
            Assert.That(provider.Created.FrameCopies, Is.EqualTo(copies + 1), "Each publication uses the backend frame path.");
            Assert.That(frame.Count, Is.EqualTo(5));
            for (int index = 0; index < frame.Count; index++)
            {
                ConveyorFrameItem item = frame[index];
                Assert.That(_world.TryGetPayload(item.Handle, out ConveyorPayloadDescriptor payload, out ConveyorRuntime owner), Is.True);
                Assert.That(owner, Is.SameAs(runtime));
                Assert.That(item.Payload.ConsumerKey, Is.EqualTo(payload.ConsumerKey));
                Assert.That(_world.TryGetState(item.Handle, out ConveyorTransportState state), Is.True);
                Assert.That(item.Pose, Is.EqualTo(state.Pose));
            }
            Assert.That(_world.TryRemove(handles[2]), Is.True);
            _world.Publish();
            Assert.That(runtime.Frame.Count, Is.EqualTo(4));
        }

        [Test]
        public void MissingOrExtraItemsAreRejectedOnEveryPublication()
        {
            ConveyorRuntime runtime = Create(out PublishingProvider provider, 8);
            for (int index = 0; index < 3; index++) ConveyorRuntimeTests.Insert(_world, runtime, index, 0, index);
            _world.Publish();
            provider.Created.DropLast = true;
            Assert.That(() => _world.Publish(), Throws.InvalidOperationException.With.Message.Contains("violated world ownership"));
            provider.Created.DropLast = false;
            _world.Publish();
            Assert.That(runtime.Frame.Count, Is.EqualTo(3));
        }

        [Test]
        public void MismatchedPayloadIsReportedWithinTheRotatingVerificationWindow()
        {
            const int count = 300; // More than one 256-item window: the second publication reaches the tail.
            ConveyorRuntime runtime = Create(out PublishingProvider provider, count);
            for (int index = 0; index < count; index++) ConveyorRuntimeTests.Insert(_world, runtime, index, 0, index * 0.05);
            provider.Created.CorruptIndex = count - 10;
            Assert.DoesNotThrow(() => _world.Publish());
            Assert.That(() => _world.Publish(), Throws.InvalidOperationException.With.Message.Contains("violated world ownership"));
            provider.Created.CorruptIndex = -1;
            _world.Publish();
            Assert.That(runtime.Frame.Count, Is.EqualTo(count));
        }

        private ConveyorRuntime Create(out PublishingProvider provider, int capacity)
        {
            _world = new ConveyorWorld(capacity, capacity * 2 + 16);
            provider = new PublishingProvider();
            return _world.CreateConveyor("published", ConveyorRuntimeTests.Square(), provider);
        }

        private sealed class PublishingProvider : IConveyorTransportProvider
        {
            internal PublishingBackend Created;
            public IConveyorTransportBackend Create(in ConveyorTransportContext context)
            {
                Created = new PublishingBackend(new LogicalLaneTransportProvider(1, 0.05).Create(context), context.PayloadCapacity);
                return Created;
            }
        }

        /// <summary>Records each admitted payload (as a native backend would) and builds frame items from its own states.</summary>
        private sealed class PublishingBackend : IConveyorTransportBackend, IConveyorFramePublisher
        {
            private readonly IConveyorTransportBackend _inner;
            private readonly Dictionary<long, ConveyorPayloadDescriptor> _reserved = new Dictionary<long, ConveyorPayloadDescriptor>();
            private readonly ConveyorPayloadDescriptor[] _payloads;
            private readonly ConveyorTransportState[] _states;
            internal int FrameCopies;
            internal bool DropLast;
            internal int CorruptIndex = -1;

            internal PublishingBackend(IConveyorTransportBackend inner, int capacity)
            {
                _inner = inner;
                _payloads = new ConveyorPayloadDescriptor[capacity];
                _states = new ConveyorTransportState[capacity];
            }

            public ConveyorTransportCapabilities Capabilities => _inner.Capabilities;
            public ConveyorStepDriver StepDriver => _inner.StepDriver;
            public int Count => _inner.Count;

            public ConveyorAdmissionStatus TryReserve(in ConveyorAdmissionRequest request, out ConveyorBackendReservation reservation)
            {
                ConveyorAdmissionStatus status = _inner.TryReserve(request, out reservation);
                if (status == ConveyorAdmissionStatus.Accepted) _reserved[reservation.Token] = request.Payload;
                return status;
            }

            public bool IsReservationValid(in ConveyorBackendReservation reservation) => _inner.IsReservationValid(reservation);

            public void CancelReservation(in ConveyorBackendReservation reservation)
            {
                _reserved.Remove(reservation.Token);
                _inner.CancelReservation(reservation);
            }

            public void CommitAdmission(in ConveyorBackendReservation reservation, ConveyorPayloadHandle handle)
            {
                _payloads[handle.Slot] = _reserved[reservation.Token];
                _reserved.Remove(reservation.Token);
                _inner.CommitAdmission(reservation, handle);
            }

            public void Remove(ConveyorPayloadHandle handle) => _inner.Remove(handle);
            public bool TryGetState(ConveyorPayloadHandle handle, out ConveyorTransportState state) => _inner.TryGetState(handle, out state);
            public int CopyStates(ConveyorTransportState[] destination) => _inner.CopyStates(destination);

            public int CopyFrame(ConveyorFrameItem[] destination)
            {
                FrameCopies++;
                int count = _inner.CopyStates(_states);
                for (int index = 0; index < count; index++)
                {
                    ConveyorPayloadDescriptor payload = _payloads[_states[index].Handle.Slot];
                    if (index == CorruptIndex) payload = new ConveyorPayloadDescriptor(payload.ConsumerKey + 1, payload.ProfileId);
                    destination[index] = new ConveyorFrameItem(_states[index], payload);
                }
                return DropLast ? Math.Max(0, count - 1) : count;
            }

            public void PrepareStep(double deltaTime) => _inner.PrepareStep(deltaTime);
            public void CompleteStep() => _inner.CompleteStep();
            public void SetSuspended(bool suspended) => _inner.SetSuspended(suspended);
            public void Dispose() => _inner.Dispose();
        }
    }
}
