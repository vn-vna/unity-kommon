using System;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem
{
    public readonly struct ConveyorTransportContext
    {
        public ConveyorPath Path { get; }
        public int PayloadCapacity { get; }
        public int Channels { get; }
        public float Width { get; }

        public ConveyorTransportContext(ConveyorPath path, int payloadCapacity, int channels, float width)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
            if (payloadCapacity < 1 || channels < 1) throw new ArgumentOutOfRangeException(nameof(payloadCapacity));
            ConveyorValidation.Positive(width, nameof(width));
            PayloadCapacity = payloadCapacity;
            Channels = channels;
            Width = width;
        }
    }

    public interface IConveyorTransportProvider
    {
        IConveyorTransportBackend Create(in ConveyorTransportContext context);
    }

    /// <summary>
    /// Trusted, instance-owned simulation product. Mutations are called exclusively by its world.
    /// A successful reservation guarantees CommitAdmission cannot fail until cancelled or consumed.
    /// Read queries cannot mutate, reenter the world, or retain caller scratch arrays.
    /// </summary>
    public interface IConveyorTransportBackend : IDisposable
    {
        ConveyorTransportCapabilities Capabilities { get; }
        ConveyorStepDriver StepDriver { get; }
        int Count { get; }
        ConveyorAdmissionStatus TryReserve(in ConveyorAdmissionRequest request, out ConveyorBackendReservation reservation);
        bool IsReservationValid(in ConveyorBackendReservation reservation);
        void CancelReservation(in ConveyorBackendReservation reservation);
        void CommitAdmission(in ConveyorBackendReservation reservation, ConveyorPayloadHandle handle);
        void Remove(ConveyorPayloadHandle handle);
        bool TryGetState(ConveyorPayloadHandle handle, out ConveyorTransportState state);
        int CopyStates(ConveyorTransportState[] destination);
        void PrepareStep(double deltaTime);
        void CompleteStep();
        void SetSuspended(bool suspended);
    }

    public interface IConveyorGateBackend
    {
        int AddGate(int channel, double distance);
        void RemoveGate(int gateId);
        bool TryGetWaiting(int gateId, out ConveyorPayloadHandle handle);
    }

    /// <summary>
    /// Optional bulk publication: a backend that records each owned payload descriptor at admission fills complete frame
    /// items itself (ascending, dense), in place of <see cref="IConveyorTransportBackend.CopyStates"/> plus a per-item
    /// world lookup. The runtime still requires exactly the world's owned count and verifies a rotating window of items
    /// (handle, owner, payload) against world records on every publication, so a persistent divergence is reported
    /// within count / window publications.
    /// </summary>
    public interface IConveyorFramePublisher
    {
        int CopyFrame(ConveyorFrameItem[] destination);
    }

    public interface IConveyorLaneControl
    {
        void SetLaneHeld(int channel, bool held);
        bool IsLaneHeld(int channel);
        void SetSpeed(double speed);
    }

    /// <summary>
    /// Optional in-lane spacing equalization: during each step, packed cargo falls behind along its own lane until
    /// consecutive items are evenly spaced, never wider than a maximum spacing. Order within a lane, lane membership,
    /// handles and ownership never change; drift is continuous and bounded by the configured speed. Backends that
    /// cannot honour it report it unsupported.
    /// </summary>
    public interface IConveyorSpacingEqualization
    {
        bool SupportsSpacingEqualization { get; }
        /// <summary>Maximum drift along the lane, in path units per second, relative to the moving lane. 0 disables.</summary>
        double SpacingEqualizationSpeed { get; }
        /// <summary>Widest spacing (path units) spreading may create between consecutive items in a lane.</summary>
        double SpacingEqualizationMaximum { get; }
        void SetSpacingEqualization(double speed, double maximumSpacing);
        /// <summary>Signed drift accumulated relative to the lane since admission (path units). Presentation only.</summary>
        bool TryGetSpacingDrift(ConveyorPayloadHandle handle, out double drift);
    }

    public interface IConveyorSelfTransferValidation
    {
        bool IsDestinationSupported(ConveyorPayloadHandle source, in ConveyorAdmissionRequest destination);
    }

    /// <summary>
    /// Optional capacity-neutral relocation of an already-owned full handle. Destination space is reserved
    /// while the source remains active; commit requires that same handle to have been removed first.
    /// Cancellation must release both the spatial reservation and its exclusive source claim.
    /// </summary>
    public interface IConveyorSelfTransferReservation
    {
        ConveyorAdmissionStatus TryReserveSelfTransfer(ConveyorPayloadHandle source,
            in ConveyorAdmissionRequest destination, out ConveyorBackendReservation reservation);
    }
}
