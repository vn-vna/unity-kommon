using System;
using System.Collections.Generic;

namespace Com.Scheherazade.Common.Frameworks.ParallelCollectorQueue
{
    /// <summary>
        /// Single-threaded collector queues with shared-reserve or explicit fixed-column admission.
    /// Collection updates authoritative demand synchronously. Drain buffered events
    /// only after the caller has reconciled its own cargo/transport ownership.
    /// </summary>
    public sealed class ParallelCollectorQueue
    {
        #region Constants
        private const int NotListed = -1;
        private const int ReserveList = 0;
        #endregion

        #region Events & Delegates
        public event Action<CollectorQueueEvent> EventPublished;
        #endregion

        #region Properties
        public int QueueCount => _lists.Length - 1;
        public int TargetDepth { get; }
        public int CollectorCount => _records.Length;
        public int ReserveCount => _lists[ReserveList].Count;
        public int FilledCount { get; private set; }
        public int RemovedCount { get; private set; }
        public int RemainingCollectorCount => CollectorCount - RemovedCount;
        public long TotalRequiredUnits { get; }
        public long CollectedUnits { get; private set; }
        public bool IsCompleted => RemovedCount == CollectorCount;
        public int PendingEventCount => _eventCount;
        public int EventCapacity => _events.Length;
        public int MaximumEventsPerCollection { get; }
        #endregion

        #region Private Fields
        private readonly Record[] _records;
        private readonly IndexList[] _lists;
        private readonly Dictionary<int, int> _byId;
        private readonly bool[] _blocked;
        private readonly int[] _previousFronts;
        private readonly CollectorQueueEvent[] _events;
        private readonly int[][] _groups;
        private readonly int _maximumGroupSize;
        private readonly bool[] _admissionQueues;
        private int _eventHead;
        private int _eventCount;
        private long _eventSequence;
        private bool _mutating;
        private bool _dispatching;
        #endregion

        #region Construction
        /// <param name="definitions">Copied in authored reserve order; IDs must be unique.</param>
        /// <param name="queueCount">Positive parallel queue count; each linked group needs one queue per member.</param>
        /// <param name="targetDepth">Desired queue depth, not a hard cap for linked group admission.</param>
        /// <param name="eventCapacity">0 chooses automatic capacity. Explicit capacities must hold MaximumEventsPerCollection.</param>
        /// <param name="fixedColumns">Optional column per authored record. All records are queued in exact column order; no reserve/refill/reordering.</param>
        public ParallelCollectorQueue(IReadOnlyList<CollectorDefinition> definitions, int queueCount = 4,
            int targetDepth = 3, int eventCapacity = 0, IReadOnlyList<int> fixedColumns = null)
        {
            if (definitions == null) throw new ArgumentNullException(nameof(definitions));
            if (queueCount < 1 || queueCount > int.MaxValue - 9) throw new ArgumentOutOfRangeException(nameof(queueCount));
            if (targetDepth < 1) throw new ArgumentOutOfRangeException(nameof(targetDepth));
            if (eventCapacity < 0) throw new ArgumentOutOfRangeException(nameof(eventCapacity));

            TargetDepth = targetDepth;
            _records = new Record[definitions.Count];
            _lists = new IndexList[queueCount + 1];
            _byId = new Dictionary<int, int>(definitions.Count);
            _blocked = new bool[queueCount];
            _previousFronts = new int[queueCount];
            _admissionQueues = new bool[queueCount];
            for (int index = 0; index < _lists.Length; index++)
                _lists[index] = new IndexList { Head = NotListed, Tail = NotListed };

            long total = 0;
            for (int index = 0; index < _records.Length; index++)
            {
                CollectorDefinition definition = definitions[index];
                ValidateDefinition(definition);
                if (_byId.ContainsKey(definition.Id)) throw new ArgumentException("Collector IDs must be unique.", nameof(definitions));
                _byId.Add(definition.Id, index);
                _records[index] = new Record
                {
                    Definition = definition,
                    Remaining = definition.RequiredUnits,
                    List = NotListed,
                    Previous = NotListed,
                    Next = NotListed,
                    Group = NotListed
                };
                total += definition.RequiredUnits;
                Append(ReserveList, index);
            }
            TotalRequiredUnits = total;
            _groups = LinkGroups();
            _maximumGroupSize = 1;
            foreach (int[] group in _groups) _maximumGroupSize = Math.Max(_maximumGroupSize, group.Length);
            long maximumEvents = Math.Max((long)queueCount + 9, queueCount + 3L + 3L * _maximumGroupSize);
            if (maximumEvents > int.MaxValue || (eventCapacity != 0 && eventCapacity < maximumEvents))
                throw new ArgumentOutOfRangeException(nameof(eventCapacity), "Event capacity must hold a complete linked-group transaction.");
            MaximumEventsPerCollection = (int)maximumEvents;
            _events = new CollectorQueueEvent[eventCapacity == 0 ? Math.Max(64, MaximumEventsPerCollection) : eventCapacity];
            if (fixedColumns == null) FillInitialQueues();
            else
            {
                FixedCollectorColumns.Validate(definitions, fixedColumns, queueCount);
                for (int index = 0; index < _records.Length; index++) MoveToQueue(index, fixedColumns[index], false);
            }
        }
        #endregion

        #region Public Methods
        /// <summary>Detached validation model. Handles belong to the copy, and no callbacks are copied.</summary>
        public ParallelCollectorQueue CreateSimulationCopy()
        {
            RequireMutable();
            return new ParallelCollectorQueue(this);
        }

        private ParallelCollectorQueue(ParallelCollectorQueue source)
        {
            _records = (Record[])source._records.Clone();
            _lists = (IndexList[])source._lists.Clone();
            _byId = new Dictionary<int, int>(source._byId);
            _blocked = (bool[])source._blocked.Clone();
            _previousFronts = new int[source.QueueCount];
            _events = new CollectorQueueEvent[source.EventCapacity];
            _groups = source._groups;
            _maximumGroupSize = source._maximumGroupSize;
            _admissionQueues = new bool[source.QueueCount];
            TargetDepth = source.TargetDepth;
            TotalRequiredUnits = source.TotalRequiredUnits;
            CollectedUnits = source.CollectedUnits;
            FilledCount = source.FilledCount;
            RemovedCount = source.RemovedCount;
            MaximumEventsPerCollection = source.MaximumEventsPerCollection;
        }

        /// <summary>
        /// Explicit remote delivery to an admitted target. Linked targets retain front-only
        /// semantics; blocked queues and held targets never accept. Uses the normal credit/removal ledger.
        /// </summary>
        public CollectorCollectionStatus TryCollectQueued(int queueIndex, CollectorHandle expected, int typeId,
            int offeredUnits, out int acceptedUnits)
        {
            RequireMutable();
            acceptedUnits = 0;
            if (queueIndex < 0 || queueIndex >= QueueCount) return CollectorCollectionStatus.InvalidQueue;
            if (!expected.BelongsTo(this) || !_byId.TryGetValue(expected.Id, out int index)
                || _records[index].List != queueIndex + 1) return CollectorCollectionStatus.StaleCollector;
            if (_lists[queueIndex + 1].Head == index)
                return TryCollect(queueIndex, expected, typeId, offeredUnits, out acceptedUnits);
            if (_blocked[queueIndex] || _records[index].Group != NotListed) return CollectorCollectionStatus.Blocked;
            if (offeredUnits < 1) return CollectorCollectionStatus.InvalidQuantity;
            if (_records[index].Remaining == 0) return CollectorCollectionStatus.FilledHeld;
            if (_records[index].Definition.TypeId != typeId) return CollectorCollectionStatus.TypeMismatch;
            int units = Math.Min(offeredUnits, _records[index].Remaining);
            if (_events.Length - _eventCount < RequiredEventBudget(index, units))
                return CollectorCollectionStatus.EventBufferFull;
            _mutating = true;
            try
            {
                for (int queue = 0; queue < QueueCount; queue++) _previousFronts[queue] = _lists[queue + 1].Head;
                _records[index].Remaining -= units;
                CollectedUnits += units;
                Enqueue(CollectorQueueEventKind.CargoCollected, queueIndex, index, units: units);
                if (_records[index].Remaining == 0) CompleteCollector(index, queueIndex);
                PublishFrontChanges();
                if (IsCompleted) Enqueue(CollectorQueueEventKind.Completed, NotListed, NotListed);
                acceptedUnits = units;
                return CollectorCollectionStatus.Accepted;
            }
            finally { _mutating = false; }
        }

        /// <summary>Permutes only a contiguous, uncredited, unlinked segment; IDs and columns are preserved.</summary>
        public bool TryReorderUncreditedSegment(int queueIndex, int start, IReadOnlyList<int> orderedIds)
        {
            RequireMutable();
            ValidateQueue(queueIndex);
            if (orderedIds == null || orderedIds.Count < 2 || start < 0
                || start > GetQueueCount(queueIndex) - orderedIds.Count || _blocked[queueIndex]
                || _events.Length - _eventCount < 1) return false;
            var order = new int[GetQueueCount(queueIndex)];
            for (int row = 0; row < order.Length; row++) order[row] = GetListItem(queueIndex + 1, row);
            var members = new HashSet<int>();
            for (int row = start; row < start + orderedIds.Count; row++)
            {
                Record record = _records[order[row]];
                if (record.Group != NotListed || record.Remaining != record.Definition.RequiredUnits) return false;
                members.Add(record.Definition.Id);
            }
            bool changed = false;
            for (int offset = 0; offset < orderedIds.Count; offset++)
            {
                int id = orderedIds[offset];
                if (!members.Remove(id)) return false;
                changed |= _records[order[start + offset]].Definition.Id != id;
                order[start + offset] = _byId[id];
            }
            if (!changed) return false;
            int previous = _lists[queueIndex + 1].Head;
            foreach (int index in order) Unlink(index);
            foreach (int index in order) Append(queueIndex + 1, index);
            int current = _lists[queueIndex + 1].Head;
            if (current != previous)
                Enqueue(CollectorQueueEventKind.FrontChanged, queueIndex, current, Handle(previous));
            return true;
        }

        public int GetQueueCount(int queueIndex)
        {
            ValidateQueue(queueIndex);
            return _lists[queueIndex + 1].Count;
        }

        public bool IsQueueBlocked(int queueIndex)
        {
            ValidateQueue(queueIndex);
            return _blocked[queueIndex];
        }

        /// <summary>An explicit caller-owned intake gate. Does not reorder queues or emit lifecycle events.</summary>
        public void SetQueueBlocked(int queueIndex, bool blocked)
        {
            RequireMutable();
            ValidateQueue(queueIndex);
            _blocked[queueIndex] = blocked;
        }

        public bool TryGetFront(int queueIndex, out CollectorSnapshot collector)
        {
            ValidateQueue(queueIndex);
            int index = _lists[queueIndex + 1].Head;
            collector = Snapshot(index);
            return index != NotListed;
        }

        public bool TryGetCollector(int collectorId, out CollectorSnapshot collector)
        {
            if (_byId.TryGetValue(collectorId, out int index))
            {
                collector = Snapshot(index);
                return true;
            }
            collector = default;
            return false;
        }

        public CollectorSnapshot GetCollectorAt(int authoredIndex)
        {
            if (authoredIndex < 0 || authoredIndex >= _records.Length) throw new ArgumentOutOfRangeException(nameof(authoredIndex));
            return Snapshot(authoredIndex);
        }

        public CollectorSnapshot GetQueuedCollector(int queueIndex, int position)
        {
            ValidateQueue(queueIndex);
            return Snapshot(GetListItem(queueIndex + 1, position));
        }

        public CollectorSnapshot GetReserveCollector(int position) => Snapshot(GetListItem(ReserveList, position));

        /// <summary>
        /// Accepts at most the named current front's remaining demand, never spills into
        /// its successor. The caller retains offeredUnits - acceptedUnits. Rejections
        /// change neither model nor buffered events. This is not an idempotent cargo-ID API.
        /// </summary>
        public CollectorCollectionStatus TryCollect(int queueIndex, CollectorHandle expectedFront, int typeId,
            int offeredUnits, out int acceptedUnits)
        {
            RequireMutable();
            acceptedUnits = 0;
            if (queueIndex < 0 || queueIndex >= QueueCount) return CollectorCollectionStatus.InvalidQueue;
            if (offeredUnits < 1) return CollectorCollectionStatus.InvalidQuantity;
            int index = _lists[queueIndex + 1].Head;
            if (index == NotListed) return CollectorCollectionStatus.Empty;
            if (!expectedFront.BelongsTo(this) || expectedFront.Id != _records[index].Definition.Id)
                return CollectorCollectionStatus.StaleCollector;
            if (_blocked[queueIndex]) return CollectorCollectionStatus.Blocked;
            if (_records[index].Remaining == 0) return CollectorCollectionStatus.FilledHeld;
            if (_records[index].Definition.TypeId != typeId) return CollectorCollectionStatus.TypeMismatch;

            int units = Math.Min(offeredUnits, _records[index].Remaining);
            if (_events.Length - _eventCount < RequiredEventBudget(index, units))
                return CollectorCollectionStatus.EventBufferFull;

            _mutating = true;
            try
            {
                for (int queue = 0; queue < QueueCount; queue++) _previousFronts[queue] = _lists[queue + 1].Head;
                _records[index].Remaining -= units;
                CollectedUnits += units;
                Enqueue(CollectorQueueEventKind.CargoCollected, queueIndex, index, units: units);
                if (_records[index].Remaining == 0) CompleteCollector(index, queueIndex);
                PublishFrontChanges();
                if (IsCompleted) Enqueue(CollectorQueueEventKind.Completed, NotListed, NotListed);
                acceptedUnits = units;
                return CollectorCollectionStatus.Accepted;
            }
            finally { _mutating = false; }
        }

        public bool TryDequeueEvent(out CollectorQueueEvent result)
        {
            RequireMutable();
            if (_eventCount == 0) { result = default; return false; }
            result = _events[_eventHead];
            RemoveFirstEvent();
            return true;
        }

        /// <summary>
        /// Publishes committed facts. Mutation/dequeuing/reentrant dispatch are forbidden
        /// in callbacks. If a subscriber throws, the current event remains for retry;
        /// earlier subscribers may see that event again and must reconcile by Sequence.
        /// No subscribers means events remain available for explicit polling.
        /// </summary>
        public int DispatchEvents()
        {
            RequireMutable();
            Action<CollectorQueueEvent> handler = EventPublished;
            if (handler == null) return 0;
            _dispatching = true;
            int dispatched = 0;
            try
            {
                while (_eventCount > 0)
                {
                    handler(_events[_eventHead]);
                    RemoveFirstEvent();
                    dispatched++;
                }
                return dispatched;
            }
            finally { _dispatching = false; }
        }
        #endregion

        #region Private Methods
        private static void ValidateDefinition(CollectorDefinition definition)
        {
            // Also reject default(CollectorDefinition), which bypasses its constructor.
            if (definition.Id < 0 || definition.TypeId < 0 || definition.RequiredUnits < 1 ||
                definition.LinkedGroupId < CollectorDefinition.NoLinkedGroup)
                throw new ArgumentException("Every collector needs nonnegative IDs and positive required units.", "definitions");
        }

        private int[][] LinkGroups()
        {
            var byGroup = new Dictionary<int, List<int>>();
            var groups = new List<List<int>>();
            for (int index = 0; index < _records.Length; index++)
            {
                int group = _records[index].Definition.LinkedGroupId;
                if (group == CollectorDefinition.NoLinkedGroup) continue;
                if (!byGroup.TryGetValue(group, out var members))
                {
                    members = new List<int>();
                    byGroup.Add(group, members);
                    groups.Add(members);
                }
                members.Add(index);
            }
            var result = new int[groups.Count][];
            for (int group = 0; group < result.Length; group++)
            {
                if (groups[group].Count < 2 || groups[group].Count > QueueCount)
                    throw new ArgumentException("A linked group needs at least two collectors and at most one member per queue.", "definitions");
                result[group] = groups[group].ToArray();
                foreach (int index in result[group]) _records[index].Group = group;
            }
            return result;
        }

        private void FillInitialQueues()
        {
            for (int row = 0; row < TargetDepth && ReserveCount > 0; row++)
            {
                for (int queue = 0; queue < QueueCount && ReserveCount > 0; queue++)
                {
                    if (_lists[queue + 1].Count <= row) AdmitNext(queue, false);
                }
            }
        }

        private void AdmitNext(int queueIndex, bool notify)
        {
            int index = _lists[ReserveList].Head;
            int group = _records[index].Group;
            MoveToQueue(index, queueIndex, notify);
            if (group == NotListed) return;
            Array.Clear(_admissionQueues, 0, _admissionQueues.Length);
            _admissionQueues[queueIndex] = true;
            // Co-admit all members, in authored order, to distinct queue tails. A later
            // group cannot cross an earlier group's order and create a linked hold cycle.
            foreach (int member in _groups[group])
            {
                if (member == index) continue;
                int destination = ShortestUnusedQueue();
                _admissionQueues[destination] = true;
                MoveToQueue(member, destination, notify);
            }
        }

        private int ShortestUnusedQueue()
        {
            int selected = NotListed;
            for (int queue = 0; queue < QueueCount; queue++)
            {
                if (_admissionQueues[queue]) continue;
                if (selected == NotListed || _lists[queue + 1].Count < _lists[selected + 1].Count) selected = queue;
            }
            return selected;
        }

        private void MoveToQueue(int index, int queueIndex, bool notify)
        {
            Unlink(index);
            Append(queueIndex + 1, index);
            if (notify) Enqueue(CollectorQueueEventKind.CollectorQueued, queueIndex, index);
        }

        private int RequiredEventBudget(int index, int units)
        {
            if (units < _records[index].Remaining) return 1;
            int group = _records[index].Group;
            if (group != NotListed)
            {
                foreach (int member in _groups[group])
                    if (member != index && _records[member].Remaining > 0) return 2;
            }
            // k removals open at most k refill slots; the last co-admission can overshoot
            // by at most maximumGroupSize - 1. Include fill/cargo/completion and all fronts.
            int removals = group == NotListed ? 1 : _groups[group].Length;
            return 3 + 2 * removals + _maximumGroupSize + QueueCount;
        }

        private void CompleteCollector(int index, int queueIndex)
        {
            FilledCount++;
            Enqueue(CollectorQueueEventKind.CollectorFilled, queueIndex, index);
            int group = _records[index].Group;
            if (group == NotListed) RemoveCollector(index);
            else
            {
                foreach (int member in _groups[group]) if (_records[member].Remaining > 0) return;
                // Stable authored order, independent of which member received the last unit.
                foreach (int member in _groups[group]) RemoveCollector(member);
            }
            RefillQueues();
        }

        private void RemoveCollector(int index)
        {
            int queueIndex = _records[index].List - 1;
            Unlink(index);
            RemovedCount++;
            Enqueue(CollectorQueueEventKind.CollectorRemoved, queueIndex, index);
        }

        private void RefillQueues()
        {
            for (int queue = QueueCount - 1; queue >= 0; queue--)
            {
                while (_lists[queue + 1].Count < TargetDepth && ReserveCount > 0) AdmitNext(queue, true);
            }
        }

        private void PublishFrontChanges()
        {
            for (int queue = 0; queue < QueueCount; queue++)
            {
                int current = _lists[queue + 1].Head;
                int previous = _previousFronts[queue];
                if (current == previous) continue;
                CollectorHandle previousHandle = previous == NotListed ? default : Handle(previous);
                Enqueue(CollectorQueueEventKind.FrontChanged, queue, current, previousHandle);
            }
        }

        private CollectorHandle Handle(int index) => new CollectorHandle(this, _records[index].Definition.Id);

        private CollectorSnapshot Snapshot(int index)
        {
            if (index == NotListed) return default;
            Record record = _records[index];
            CollectorLocation location = record.List == NotListed ? CollectorLocation.Removed :
                record.List == ReserveList ? CollectorLocation.Reserve : CollectorLocation.Queue;
            return new CollectorSnapshot(Handle(index), record.Definition, record.Remaining, location,
                location == CollectorLocation.Queue ? record.List - 1 : NotListed);
        }

        private int GetListItem(int list, int position)
        {
            if (position < 0 || position >= _lists[list].Count) throw new ArgumentOutOfRangeException(nameof(position));
            int index = _lists[list].Head;
            for (int offset = 0; offset < position; offset++) index = _records[index].Next;
            return index;
        }

        private void Append(int list, int index)
        {
            int tail = _lists[list].Tail;
            _records[index].List = list;
            _records[index].Previous = tail;
            _records[index].Next = NotListed;
            if (tail == NotListed) _lists[list].Head = index;
            else _records[tail].Next = index;
            _lists[list].Tail = index;
            _lists[list].Count++;
        }

        private void Unlink(int index)
        {
            Record record = _records[index];
            if (record.Previous == NotListed) _lists[record.List].Head = record.Next;
            else _records[record.Previous].Next = record.Next;
            if (record.Next == NotListed) _lists[record.List].Tail = record.Previous;
            else _records[record.Next].Previous = record.Previous;
            _lists[record.List].Count--;
            _records[index].List = NotListed;
            _records[index].Previous = NotListed;
            _records[index].Next = NotListed;
        }

        private void Enqueue(CollectorQueueEventKind kind, int queueIndex, int index,
            CollectorHandle previousFront = default, int units = 0)
        {
            int slot = (int)(((long)_eventHead + _eventCount) % _events.Length);
            _events[slot] = new CollectorQueueEvent(++_eventSequence, kind, queueIndex, Snapshot(index), previousFront, units);
            _eventCount++;
        }

        private void RemoveFirstEvent()
        {
            _events[_eventHead] = default;
            _eventHead = (_eventHead + 1) % _events.Length;
            _eventCount--;
        }

        private void RequireMutable()
        {
            if (_mutating || _dispatching) throw new InvalidOperationException("Queue mutation, event polling and dispatch cannot reenter an active command or notification.");
        }

        private void ValidateQueue(int queueIndex)
        {
            if (queueIndex < 0 || queueIndex >= QueueCount) throw new ArgumentOutOfRangeException(nameof(queueIndex));
        }
        #endregion

        #region Nested Types
        private struct Record
        {
            public CollectorDefinition Definition;
            public int Remaining;
            public int List;
            public int Previous;
            public int Next;
            public int Group;
        }

        private struct IndexList
        {
            public int Head;
            public int Tail;
            public int Count;
        }
        #endregion
    }
}
