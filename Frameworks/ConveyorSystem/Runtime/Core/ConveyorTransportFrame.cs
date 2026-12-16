using System;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem
{
    /// <summary>Borrowed until the next publication/disposal unless created by <see cref="OwnedSnapshot"/>.</summary>
    public readonly struct ConveyorTransportFrame
    {
        private readonly ConveyorFrameBuffer _owner;
        private readonly long _version;
        public int Count { get { Validate(); return _owner.Count; } }
        public long Version => _version;
        public ConveyorFrameItem this[int index]
        {
            get
            {
                Validate();
                if ((uint)index >= (uint)_owner.Count) throw new ArgumentOutOfRangeException(nameof(index));
                return _owner.Items[index];
            }
        }

        internal ConveyorTransportFrame(ConveyorFrameBuffer owner)
        {
            _owner = owner;
            _version = owner.Version;
        }

        public void CopyTo(ConveyorFrameItem[] destination, int offset = 0)
        {
            Validate();
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (offset < 0 || destination.Length - offset < _owner.Count) throw new ArgumentOutOfRangeException(nameof(offset));
            Array.Copy(_owner.Items, 0, destination, offset, _owner.Count);
        }

        /// <summary>Copies the current publication into a frame independent of the conveyor lifetime.</summary>
        public ConveyorTransportFrame OwnedSnapshot()
        {
            int count = Count;
            var snapshot = new ConveyorFrameBuffer(count) { Count = count, Version = _version };
            CopyTo(snapshot.Items);
            return new ConveyorTransportFrame(snapshot);
        }

        /// <summary>Validated backing store for same-assembly bulk readers; valid until the next publication.</summary>
        internal ConveyorFrameItem[] GetItems(out int count)
        {
            Validate();
            count = _owner.Count;
            return _owner.Items;
        }

        private void Validate()
        {
            if (_owner == null || _owner.Disposed || _owner.Version != _version)
                throw new InvalidOperationException("The borrowed conveyor frame has expired. Copy data before the next publication.");
        }
    }

    internal sealed class ConveyorFrameBuffer
    {
        internal readonly ConveyorFrameItem[] Items;
        internal long Version;
        internal int Count;
        internal bool Disposed;
        internal ConveyorFrameBuffer(int capacity) { Items = new ConveyorFrameItem[capacity]; }
    }
}
