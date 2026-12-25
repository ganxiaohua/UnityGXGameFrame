using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    // 借用 StorageChunk 的内存。全局块数组扩容不影响这些地址，释放块后所有副本失效。
    internal readonly unsafe struct ChunkRows
    {
        private readonly EffEntity* entities;
        private readonly ComponentColumn* columns;
        private readonly int capacity;
        private readonly int idLimit;

        internal ulong CapacityMask => ulong.MaxValue >> (64 - capacity);

        internal ChunkRows(StorageLayout layout, byte* data)
        {
            entities = (EffEntity*)(data + layout.EntitiesOffset);
            columns = (ComponentColumn*)(data + layout.ColumnsOffset);
            capacity = layout.ChunkCapacity;
            idLimit = layout.IdLimit;
            foreach (int cid in layout.ComponentIds)
                columns[cid].Data = data + layout.ColumnOffset(cid);
        }

        internal void Initialize(EffEntity entity, List<CapabilitySystem> systems)
        {
            int row = entity.RowIndex;
            ulong bit = 1UL << row;
            for (int i = 0; i < systems.Count; i++)
                columns[systems[i].StateComponentId].Mask |= bit;
            entities[row] = entity;
        }

        internal void Invalidate(int row) => entities[row] = default;
        internal ref readonly EffEntity GetEntity(int row) => ref entities[row];
        internal EffEntity* EntityAt(int row) => entities + row;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool OwnsRow(in EffEntity entity)
        {
            int row = entity.RowIndex;
            if (row >= capacity) return false;
            ref readonly var current = ref entities[row];
            return current.Generation == entity.Generation && current.Id == entity.Id;
        }

        internal ulong GetMask(int cid) => (uint)cid < (uint)idLimit ? columns[cid].Mask : 0;
        internal bool Has(int cid, int row) => (GetMask(cid) & (1UL << row)) != 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T* Find<T>(int row) where T : unmanaged, EffComponent => Find<T>(row, 1UL << row);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T* Find<T>(int row, ulong bit) where T : unmanaged, EffComponent
        {
            int cid = ComponentsID<T>.TID;
            if ((uint)cid >= (uint)idLimit) return null;
            ref var column = ref columns[cid];
            return (column.Mask & bit) == 0 ? null : column.At<T>(row);
        }

        internal ref T GetState<T>(int cid, int row) where T : unmanaged, EffComponent =>
            ref *columns[cid].At<T>(row);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T* Add<T>(int row, int cid) where T : unmanaged, EffComponent
        {
            if ((uint)cid >= (uint)idLimit || columns[cid].Data == null) return null;
            ref var column = ref columns[cid];
            ulong bit = 1UL << row;
            if ((column.Mask & bit) != 0)
                throw new InvalidOperationException($"Entity already has component: {typeof(T).FullName}");
            column.Mask |= bit;
            return column.At<T>(row);
        }

        internal byte* Remove(int row, int cid, int stride)
        {
            ref var column = ref columns[cid];
            column.Mask &= ~(1UL << row);
            return column.Data + (long)row * stride;
        }
    }
}
