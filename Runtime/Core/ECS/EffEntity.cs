using System;

namespace GameFrame.Runtime
{
    public partial interface EffComponent : IDisposable { }

    public readonly struct EffEntity : IEquatable<EffEntity>, IContinuousID
    {
        private const int RowBits = 6;
        internal const int MaxChunkCapacity = 1 << RowBits;
        internal const int MaxChunkCount = 1 << (32 - RowBits);

        // The address is stable for the lifetime of the entity. Identity stays Id + Generation.
        public int Id { get; }
        private readonly uint location;
        public ulong Generation { get; }
        internal int ChunkIndex => (int)(location >> RowBits);
        internal int RowIndex => (int)(location & (MaxChunkCapacity - 1));
        public bool IsValid => Generation != 0;
        int IContinuousID.ID => Id;

        internal EffEntity(int id, ulong generation, int chunkIndex, int rowIndex)
        {
            Id = id;
            location = ((uint)chunkIndex << RowBits) | (uint)rowIndex;
            Generation = generation;
        }

        public bool Equals(EffEntity other) => Id == other.Id && Generation == other.Generation;
        public override bool Equals(object obj) => obj is EffEntity other && Equals(other);
        public override int GetHashCode() => unchecked((Id * 397) ^ Generation.GetHashCode());
        public static bool operator ==(EffEntity left, EffEntity right) => left.Equals(right);
        public static bool operator !=(EffEntity left, EffEntity right) => !left.Equals(right);
        public override string ToString() => $"Entity({Id}:{Generation})";
    }
}
