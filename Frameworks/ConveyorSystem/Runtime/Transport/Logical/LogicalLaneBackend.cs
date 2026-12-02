using System;
using System.Collections.Generic;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem
{
    [Serializable]
    public struct LogicalPayloadProfile
    {
        public int id;
        public int footprintSlots;

        public LogicalPayloadProfile(int id, int footprintSlots)
        {
            this.id = id;
            this.footprintSlots = footprintSlots;
        }
    }

    /// <summary>Immutable plain-object factory; the asset-backed factory delegates to this same backend.</summary>
    public sealed class LogicalLaneTransportProvider : IConveyorTransportProvider
    {
        private readonly double _speed;
        private readonly double _slotSpacing;
        private readonly LogicalPayloadProfile[] _profiles;
        private readonly bool _indexedAdmission;

        public LogicalLaneTransportProvider(double speed = 1, double slotSpacing = 0.5,
            IReadOnlyList<LogicalPayloadProfile> profiles = null, bool indexedAdmission = false)
        {
            if (!ConveyorValidation.IsFinite(speed) || speed < 0) throw new ArgumentOutOfRangeException(nameof(speed));
            ConveyorValidation.Positive(slotSpacing, nameof(slotSpacing));
            _speed = speed;
            _slotSpacing = slotSpacing;
            _indexedAdmission = indexedAdmission;
            _profiles = profiles == null ? new[] { new LogicalPayloadProfile(0, 1) } : new LogicalPayloadProfile[profiles.Count];
            if (profiles != null)
            {
                for (int index = 0; index < profiles.Count; index++) _profiles[index] = profiles[index];
            }
            for (int index = 0; index < _profiles.Length; index++)
            {
                if (_profiles[index].footprintSlots < 1) throw new ArgumentException("Footprints must be positive.");
                for (int other = 0; other < index; other++)
                {
                    if (_profiles[other].id == _profiles[index].id) throw new ArgumentException("Profile IDs must be unique.");
                }
            }
        }

        public IConveyorTransportBackend Create(in ConveyorTransportContext context)
            => new LogicalLaneBackend(context, _speed, _slotSpacing, _profiles, _indexedAdmission);
    }

    /// <summary>
    /// Slot-sized circular interval footprints with shared per-lane phase. Admission scans live records;
    /// logical advancement is per lane, while gate detection and publication still scan payload records.
    /// </summary>
    public sealed class LogicalLaneBackend : IConveyorTransportBackend, IConveyorGateBackend, IConveyorLaneControl,
        IConveyorSelfTransferValidation, IConveyorSelfTransferReservation, IConveyorSpacingEqualization
    {
        #region Constants
        private const double Epsilon = 0.000001;
        private const int MaximumGatesPerChannel = 64;
        #endregion

        #region Properties
        public ConveyorTransportCapabilities Capabilities => ConveyorTransportCapabilities.PosePublication
            | ConveyorTransportCapabilities.AdmissionReservations | ConveyorTransportCapabilities.Gates
            | ConveyorTransportCapabilities.LaneHolding;
        public ConveyorStepDriver StepDriver => ConveyorStepDriver.Synchronous;
        public int Count { get; private set; }
        public int SlotsPerLane { get; }
        public double SlotSpacing { get; }
        public bool UsesIndexedAdmission => _indexed != null;
        /// <summary>Only the indexed lattice equalizes: portal (continuous) lanes keep exact authored route positions.</summary>
        public bool SupportsSpacingEqualization => _indexed != null;
        public double SpacingEqualizationSpeed { get; private set; }
        public double SpacingEqualizationMaximum { get; private set; } = double.PositiveInfinity;
        #endregion

        #region Private Fields
        private readonly ConveyorTransportContext _context;
        private readonly LogicalPayloadProfile[] _profiles;
        private readonly Record[] _records;
        private readonly Reservation[] _reservations;
        private readonly int[] _freeReservations;
        private readonly double[] _offsets;
        private readonly double[] _movement;
        private readonly bool[] _holds;
        private readonly ConveyorPayloadHandle[] _arrivals;
        private readonly int[] _arrivalGates;
        private readonly List<Gate> _gates = new List<Gate>();
        private readonly IndexedLaneOccupancy _indexed;
        /// <summary>Indexed mode: committed record slot per lattice cell, -1 when empty. Reservations are not owners.</summary>
        private readonly int[] _cellOwners;
        private readonly int[] _laneOwners;
        private double _stepSeconds;
        private int _freeReservationCount;
        private int _pendingReservations;
        private uint _serial;
        private double _speed;
        private long _poseStamp = 1;
        private bool _prepared;
        private bool _suspended;
        private bool _disposed;
        #endregion

        #region Construction
        internal LogicalLaneBackend(ConveyorTransportContext context, double speed, double spacing, LogicalPayloadProfile[] profiles, bool indexedAdmission)
        {
            _context = context;
            _speed = speed;
            _profiles = profiles;
            double slots = Math.Floor(context.Path.Length / spacing);
            if (slots < 1 || slots > int.MaxValue) throw new ArgumentException("Slot spacing is incompatible with path length.");
            SlotsPerLane = (int)slots;
            SlotSpacing = context.Path.Length / SlotsPerLane;
            if (indexedAdmission)
            {
                _indexed = new IndexedLaneOccupancy(context, SlotsPerLane, SlotSpacing);
                _cellOwners = new int[SlotsPerLane * context.Channels];
                Array.Fill(_cellOwners, -1);
                _laneOwners = new int[SlotsPerLane];
            }
            _records = new Record[context.PayloadCapacity];
            _reservations = new Reservation[context.PayloadCapacity];
            _freeReservations = new int[context.PayloadCapacity];
            _freeReservationCount = context.PayloadCapacity;
            for (int index = 0; index < context.PayloadCapacity; index++) _freeReservations[index] = index;
            _offsets = new double[context.Channels];
            _movement = new double[context.Channels];
            _holds = new bool[context.Channels];
            _arrivals = new ConveyorPayloadHandle[context.Channels];
            _arrivalGates = new int[context.Channels];
        }
        #endregion

        #region Public Methods
        public ConveyorAdmissionStatus TryReserve(in ConveyorAdmissionRequest request, out ConveyorBackendReservation reservation)
            => TryReserveCore(request, default, out reservation);

        public ConveyorAdmissionStatus TryReserveSelfTransfer(ConveyorPayloadHandle source,
            in ConveyorAdmissionRequest destination, out ConveyorBackendReservation reservation)
        {
            RequireMutable();
            reservation = default;
            if (!IsDestinationSupported(source, destination)) return ConveyorAdmissionStatus.Unsupported;
            if (_records[source.Slot].TransferReservation != 0) return ConveyorAdmissionStatus.Full;
            return TryReserveCore(destination, source, out reservation);
        }

        private ConveyorAdmissionStatus TryReserveCore(in ConveyorAdmissionRequest request,
            ConveyorPayloadHandle source, out ConveyorBackendReservation reservation)
        {
            RequireMutable();
            reservation = default;
            if (_suspended) return ConveyorAdmissionStatus.Unavailable;
            if ((uint)request.Channel >= (uint)_context.Channels || !ConveyorValidation.IsFinite(request.Pose.position))
                return ConveyorAdmissionStatus.Unsupported;
            int slots = GetFootprint(request.Payload.ProfileId);
            if (slots < 1 || slots > SlotsPerLane || (_indexed != null && slots != 1)) return ConveyorAdmissionStatus.Unsupported;
            double position = request.RouteDistance ?? _context.Path.FindNearestDistance(request.Pose.position);
            if (!ConveyorValidation.IsFinite(position)) return ConveyorAdmissionStatus.Unsupported;
            position = ConveyorValidation.Wrap(position, _context.Path.Length);
            double length = slots * SlotSpacing;
            if (_freeReservationCount == 0 || (!source.IsValid && Count + _pendingReservations >= _records.Length))
                return ConveyorAdmissionStatus.Full;
            int cell = -1;
            if (_indexed != null)
            {
                cell = _indexed.FindCell(request.Channel, position, _offsets[request.Channel]);
                if (!_indexed.TryReserve(cell)) return ConveyorAdmissionStatus.Full;
                position = ConveyorValidation.Wrap(_indexed.LogicalDistance(cell) + _offsets[request.Channel], _context.Path.Length);
            }
            else if (Overlaps(request.Channel, position, length)) return ConveyorAdmissionStatus.Full;
            int index = _freeReservations[--_freeReservationCount];
            if (++_serial == 0) ++_serial;
            long token = ((long)_serial << 32) | (uint)(index + 1);
            _reservations[index] = new Reservation
            {
                Token = token, Channel = request.Channel, Position = position, Length = length, Cell = cell,
                TransferSource = source
            };
            if (source.IsValid) _records[source.Slot].TransferReservation = token;
            _pendingReservations++;
            reservation = new ConveyorBackendReservation(this, token);
            return ConveyorAdmissionStatus.Accepted;
        }

        public bool IsReservationValid(in ConveyorBackendReservation reservation)
        {
            int index = unchecked((int)(uint)reservation.Token) - 1;
            return !_disposed && ReferenceEquals(reservation.Owner, this) && (uint)index < (uint)_reservations.Length
                && reservation.Token != 0 && _reservations[index].Token == reservation.Token;
        }

        public void CancelReservation(in ConveyorBackendReservation reservation)
        {
            RequireMutable();
            if (!IsReservationValid(reservation)) throw new InvalidOperationException("Stale or foreign admission reservation.");
            ReleaseReservation(unchecked((int)(uint)reservation.Token) - 1);
        }

        public void CommitAdmission(in ConveyorBackendReservation reservation, ConveyorPayloadHandle handle)
        {
            RequireMutable();
            if (!IsReservationValid(reservation) || !handle.IsValid || (uint)handle.Slot >= (uint)_records.Length
                || _records[handle.Slot].Active) throw new InvalidOperationException("Invalid admission commit.");
            int index = unchecked((int)(uint)reservation.Token) - 1;
            Reservation pending = _reservations[index];
            if (pending.TransferSource.IsValid && pending.TransferSource != handle)
                throw new InvalidOperationException("A self-transfer reservation belongs to its original full handle.");
            _records[handle.Slot] = new Record
            {
                Active = true, Handle = handle, Channel = pending.Channel, Length = pending.Length,
                LogicalDistance = ConveyorValidation.Wrap(pending.Position - _offsets[pending.Channel], _context.Path.Length),
                WaitingGate = -1, IgnoreInitialGate = true, Cell = pending.Cell
            };
            if (_cellOwners != null) _cellOwners[pending.Cell] = handle.Slot;
            ReleaseReservation(index, false);
            Count++;
        }

        public void Remove(ConveyorPayloadHandle handle)
        {
            RequireMutable();
            if (!Contains(handle)) throw new InvalidOperationException("Payload is not owned by this backend.");
            if (_indexed != null)
            {
                _indexed.Release(_records[handle.Slot].Cell);
                _cellOwners[_records[handle.Slot].Cell] = -1;
            }
            _records[handle.Slot] = default;
            Count--;
        }

        public bool TryGetState(ConveyorPayloadHandle handle, out ConveyorTransportState state)
        {
            RequireAlive();
            if (!Contains(handle)) { state = default; return false; }
            state = CreateState(handle.Slot);
            return true;
        }

        public int CopyStates(ConveyorTransportState[] destination)
        {
            RequireAlive();
            if (_prepared) throw new InvalidOperationException("Complete the step before reading published states.");
            if (destination == null || destination.Length < Count) throw new ArgumentException("State buffer is too small.");
            int count = 0;
            for (int index = 0; index < _records.Length; index++)
            {
                if (!_records[index].Active) continue;
                destination[count++] = CreateState(index);
            }
            return count;
        }

        public void PrepareStep(double deltaTime)
        {
            RequireMutable();
            if (_pendingReservations != 0) throw new InvalidOperationException("Commit or cancel admissions before stepping.");
            if (!ConveyorValidation.IsFinite(deltaTime) || deltaTime < 0 || !ConveyorValidation.IsFinite(deltaTime * _speed))
                throw new ArgumentOutOfRangeException(nameof(deltaTime));
            for (int channel = 0; channel < _context.Channels; channel++)
            {
                _movement[channel] = _suspended || _holds[channel] ? 0 : deltaTime * _speed;
                _arrivals[channel] = default;
                _arrivalGates[channel] = -1;
            }
            FindGateEncounters();
            _stepSeconds = deltaTime;
            _prepared = true;
        }

        public void CompleteStep()
        {
            RequireAlive();
            if (!_prepared) throw new InvalidOperationException("No prepared step exists.");
            for (int channel = 0; channel < _context.Channels; channel++)
                _offsets[channel] = ConveyorValidation.Wrap(_offsets[channel] + _movement[channel], _context.Path.Length);
            _poseStamp++; // Lane phases changed; every cached pose is stale.
            for (int index = 0; index < _records.Length; index++)
            {
                if (_records[index].Active && _movement[_records[index].Channel] > Epsilon)
                    _records[index].IgnoreInitialGate = false;
            }
            for (int channel = 0; channel < _context.Channels; channel++)
            {
                if (_arrivals[channel].IsValid)
                    _records[_arrivals[channel].Slot].WaitingGate = _arrivalGates[channel];
            }
            if (SpacingEqualizationSpeed > 0 && _indexed != null && !_suspended && _stepSeconds > 0 && !HasActiveGate())
                EqualizeSpacing(SpacingEqualizationSpeed * _stepSeconds);
            _prepared = false;
        }

        public int AddGate(int channel, double distance)
        {
            RequireMutable();
            if ((uint)channel >= (uint)_context.Channels || !ConveyorValidation.IsFinite(distance))
                throw new ArgumentOutOfRangeException(nameof(channel));
            distance = ConveyorValidation.Wrap(distance, _context.Path.Length);
            int reusable = -1;
            int channelGates = 0;
            for (int index = 0; index < _gates.Count; index++)
            {
                Gate gate = _gates[index];
                if (!gate.Active) { reusable = index; continue; }
                if (gate.Channel == channel) channelGates++;
                if (gate.Active && gate.Channel == channel && CircularGap(gate.Distance, distance) < Epsilon)
                    throw new ArgumentException("Two entrance gates cannot occupy the same lane position.");
            }
            if (channelGates == MaximumGatesPerChannel) throw new InvalidOperationException("Logical transport supports at most 64 entrances per lane.");
            if (reusable >= 0)
            {
                _gates[reusable] = new Gate { Active = true, Channel = channel, Distance = distance };
                return reusable;
            }
            _gates.Add(new Gate { Active = true, Channel = channel, Distance = distance });
            return _gates.Count - 1;
        }

        public void RemoveGate(int gateId)
        {
            RequireMutable();
            if ((uint)gateId >= (uint)_gates.Count || !_gates[gateId].Active) return;
            Gate gate = _gates[gateId];
            gate.Active = false;
            _gates[gateId] = gate;
            for (int index = 0; index < _records.Length; index++)
            {
                if (_records[index].Active && _records[index].WaitingGate == gateId) _records[index].WaitingGate = -1;
            }
        }

        public bool TryGetWaiting(int gateId, out ConveyorPayloadHandle handle)
        {
            RequireAlive();
            for (int index = 0; index < _records.Length; index++)
            {
                if (!_records[index].Active || _records[index].WaitingGate != gateId) continue;
                handle = _records[index].Handle;
                return true;
            }
            handle = default;
            return false;
        }

        public void SetLaneHeld(int channel, bool held)
        {
            RequireMutable();
            if ((uint)channel >= (uint)_holds.Length) throw new ArgumentOutOfRangeException(nameof(channel));
            _holds[channel] = held;
        }

        public bool IsLaneHeld(int channel)
        {
            RequireAlive();
            if ((uint)channel >= (uint)_holds.Length) throw new ArgumentOutOfRangeException(nameof(channel));
            if (_holds[channel] || _suspended) return true;
            for (int index = 0; index < _records.Length; index++)
            {
                if (_records[index].Active && _records[index].Channel == channel && _records[index].WaitingGate >= 0) return true;
            }
            return false;
        }

        public void SetSpeed(double speed)
        {
            RequireMutable();
            if (!ConveyorValidation.IsFinite(speed) || speed < 0) throw new ArgumentOutOfRangeException(nameof(speed));
            _speed = speed;
        }

        public bool IsDestinationSupported(ConveyorPayloadHandle source, in ConveyorAdmissionRequest destination)
        {
            RequireAlive();
            if (!Contains(source) || (uint)destination.Channel >= (uint)_context.Channels) return false;
            Record record = _records[source.Slot];
            if (record.Channel != destination.Channel) return true;
            int slots = GetFootprint(destination.Payload.ProfileId);
            if (slots < 1 || slots > SlotsPerLane) return false;
            double position = destination.RouteDistance ?? _context.Path.FindNearestDistance(destination.Pose.position);
            if (!ConveyorValidation.IsFinite(position)) return false;
            position = ConveyorValidation.Wrap(position, _context.Path.Length);
            if (_indexed != null)
                return slots == 1 && _indexed.FindCell(destination.Channel, position, _offsets[destination.Channel]) != record.Cell;
            return CircularGap(position, Distance(record)) >= (record.Length + slots * SlotSpacing) * 0.5 - Epsilon;
        }

        public void SetSpacingEqualization(double speed, double maximumSpacing)
        {
            RequireMutable();
            if (!ConveyorValidation.IsFinite(speed) || speed < 0) throw new ArgumentOutOfRangeException(nameof(speed));
            if (double.IsNaN(maximumSpacing) || maximumSpacing < SlotSpacing - Epsilon)
                throw new ArgumentOutOfRangeException(nameof(maximumSpacing), "Spacing cannot be tighter than one slot.");
            if (_indexed == null && speed > 0) throw new NotSupportedException("Only indexed lanes equalize spacing.");
            SpacingEqualizationSpeed = speed;
            SpacingEqualizationMaximum = maximumSpacing;
        }

        public bool TryGetSpacingDrift(ConveyorPayloadHandle handle, out double drift)
        {
            if (_disposed || !Contains(handle)) { drift = 0; return false; }
            drift = _records[handle.Slot].Drift;
            return true;
        }

        public void SetSuspended(bool suspended) { RequireMutable(); _suspended = suspended; }
        public void Dispose() { if (_disposed) return; _disposed = true; Count = 0; }
        #endregion

        #region Private Methods
        /// <summary>
        /// Sand falls behind: in each lane the head (the grain ahead of the widest empty stretch) stays, and the grains
        /// behind it drift back until consecutive grains are <c>min(loop / n, maximum)</c> apart. Grains never move forward,
        /// so sparse sand is left alone, and the maximum stops a small amount of sand from thinning over the whole loop.
        /// A grain claims one free cell behind it at a time, then glides its pose there by at most <paramref name="travel"/>
        /// path units per step; it never shares a cell or overtakes and is only re-targeted after it arrives. The signed
        /// glide accumulates in <see cref="Record.Drift"/> for presentation (rolling). Held lanes do not drift.
        /// </summary>
        private void EqualizeSpacing(double travel)
        {
            double length = _context.Path.Length;
            for (int index = 0; index < _records.Length; index++)
            {
                ref Record record = ref _records[index];
                if (!record.Active || _holds[record.Channel]) continue;
                double home = _indexed.LogicalDistance(record.Cell);
                double delta = SignedGap(home, record.LogicalDistance);
                if (Math.Abs(delta) < Epsilon) continue;
                double step = Math.Abs(delta) <= travel ? delta : Math.Sign(delta) * travel;
                record.LogicalDistance = Math.Abs(delta) <= travel ? home
                    : ConveyorValidation.Wrap(record.LogicalDistance + step, length);
                record.Drift += step;
                record.PoseStamp = 0;
            }
            int channels = _context.Channels, slots = SlotsPerLane;
            for (int channel = 0; channel < channels; channel++)
            {
                if (_holds[channel]) continue;
                int count = 0;
                for (int slot = 0; slot < slots; slot++)
                {
                    int owner = _cellOwners[slot * channels + channel];
                    if (owner >= 0) _laneOwners[count++] = owner;
                }
                if (count < 2 || count == slots) continue;
                double spacing = Math.Min((double)slots / count, SpacingEqualizationMaximum / SlotSpacing);
                // Head: the grain with the widest gap ahead of it (slots increase in travel direction).
                int head = 0, widest = -1;
                for (int k = 0; k < count; k++)
                {
                    int here = _records[_laneOwners[k]].Cell / channels;
                    int ahead = k + 1 < count ? _records[_laneOwners[k + 1]].Cell / channels : _records[_laneOwners[0]].Cell / channels + slots;
                    if (ahead - here > widest) { widest = ahead - here; head = k; }
                }
                int headSlot = _records[_laneOwners[head]].Cell / channels;
                // Tail first, so a packed run can all step back in the same tick.
                for (int rank = count - 1; rank >= 1; rank--)
                {
                    int k = ((head - rank) % count + count) % count;
                    ref Record record = ref _records[_laneOwners[k]];
                    if (record.WaitingGate >= 0 || record.TransferReservation != 0
                        || Math.Abs(SignedGap(_indexed.LogicalDistance(record.Cell), record.LogicalDistance)) >= Epsilon) continue;
                    int slot = record.Cell / channels;
                    int behind = ((headSlot - slot) % slots + slots) % slots;
                    if (rank * spacing - behind < 1) continue;
                    int target = (slot - 1 + slots) % slots;
                    int cell = target * channels + channel;
                    if (_cellOwners[cell] >= 0 || !_indexed.TryReserve(cell)) continue;
                    _indexed.Release(record.Cell);
                    _cellOwners[record.Cell] = -1;
                    _cellOwners[cell] = _laneOwners[k];
                    record.Cell = cell;
                }
            }
        }

        private bool HasActiveGate()
        {
            for (int index = 0; index < _gates.Count; index++)
                if (_gates[index].Active) return true;
            return false;
        }

        /// <summary>Shortest signed route offset from <paramref name="from"/> to <paramref name="to"/>.</summary>
        private double SignedGap(double to, double from)
        {
            double length = _context.Path.Length;
            return ConveyorValidation.Wrap(to - from + length * 0.5, length) - length * 0.5;
        }

        private void FindGateEncounters()
        {
            if (_gates.Count == 0) return;
            for (int index = 0; index < _records.Length; index++)
            {
                Record record = _records[index];
                if (!record.Active) continue;
                int channel = record.Channel;
                if (record.WaitingGate >= 0) { _movement[channel] = 0; _arrivals[channel] = default; continue; }
                FindRecordEncounter(record);
            }
        }

        private void FindRecordEncounter(Record record)
        {
            int channel = record.Channel;
            double position = Distance(record);
            for (int index = 0; index < _gates.Count; index++)
            {
                Gate gate = _gates[index];
                if (!gate.Active || gate.Channel != channel) continue;
                double ahead = ConveyorValidation.Wrap(gate.Distance - position, _context.Path.Length);
                if (ahead < Epsilon) ahead = record.IgnoreInitialGate ? _context.Path.Length : 0;
                if (ahead > _movement[channel] + Epsilon) continue;
                _movement[channel] = Math.Min(_movement[channel], ahead);
                _arrivals[channel] = record.Handle;
                _arrivalGates[channel] = index;
            }
        }

        private bool Overlaps(int channel, double position, double length)
        {
            for (int index = 0; index < _records.Length; index++)
            {
                Record record = _records[index];
                if (record.Active && record.Channel == channel
                    && CircularGap(position, Distance(record)) < (length + record.Length) * 0.5 - Epsilon) return true;
                Reservation reservation = _reservations[index];
                if (reservation.Token != 0 && reservation.Channel == channel
                    && CircularGap(position, reservation.Position) < (length + reservation.Length) * 0.5 - Epsilon) return true;
            }
            return false;
        }

        private int GetFootprint(int id)
        {
            for (int index = 0; index < _profiles.Length; index++)
            {
                if (_profiles[index].id == id) return _profiles[index].footprintSlots;
            }
            return 0;
        }

        private void ReleaseReservation(int index, bool releaseCell = true)
        {
            Reservation pending = _reservations[index];
            if (Contains(pending.TransferSource) && _records[pending.TransferSource.Slot].TransferReservation == pending.Token)
                _records[pending.TransferSource.Slot].TransferReservation = 0;
            if (releaseCell && _indexed != null) _indexed.Release(_reservations[index].Cell);
            _reservations[index] = default;
            _freeReservations[_freeReservationCount++] = index;
            _pendingReservations--;
        }

        private double CircularGap(double a, double b) { double delta = Math.Abs(a - b); return Math.Min(delta, _context.Path.Length - delta); }
        /// <summary>
        /// Pose is a pure function of distance and channel. Both are fixed for a record until lane phases advance or the
        /// slot is rewritten (a new record starts at stamp 0), so publications between steps reuse the same evaluation.
        /// </summary>
        private ConveyorTransportState CreateState(int slot)
        {
            ref Record record = ref _records[slot];
            double distance = Distance(record);
            if (record.PoseStamp != _poseStamp)
            {
                record.Pose = _indexed == null ? _context.Path.EvaluateLane(distance, record.Channel, _context.Channels, _context.Width)
                    : _indexed.EvaluateLane(distance, record.Channel);
                record.PoseStamp = _poseStamp;
            }
            return new ConveyorTransportState(record.Handle, record.Pose, record.Channel, distance, record.WaitingGate);
        }

        private double Distance(Record record) =>ConveyorValidation.Wrap(record.LogicalDistance + _offsets[record.Channel], _context.Path.Length);
        private bool Contains(ConveyorPayloadHandle handle) => (uint)handle.Slot < (uint)_records.Length
            && _records[handle.Slot].Active && _records[handle.Slot].Handle == handle;
        private void RequireAlive() { if (_disposed) throw new ObjectDisposedException(nameof(LogicalLaneBackend)); }
        private void RequireMutable() { RequireAlive(); if (_prepared) throw new InvalidOperationException("Complete the prepared step first."); }
        #endregion

        #region Nested Types
        private struct Record
        {
            internal bool Active;
            internal ConveyorPayloadHandle Handle;
            internal int Channel;
            internal double LogicalDistance;
            internal double Length;
            internal int WaitingGate;
            internal bool IgnoreInitialGate;
            internal int Cell;
            internal Pose Pose;
            internal long PoseStamp;
            internal long TransferReservation;
            /// <summary>Signed spacing glide accumulated since admission, in path units (negative = fell behind).</summary>
            internal double Drift;
        }

        private struct Reservation
        {
            internal long Token;
            internal int Channel;
            internal double Position;
            internal double Length;
            internal int Cell;
            internal ConveyorPayloadHandle TransferSource;
        }
        private struct Gate { internal bool Active; internal int Channel; internal double Distance; }
        #endregion
    }
}
