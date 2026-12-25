using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    // 两个数组在块的生命周期内不替换。按值传递这两个引用可跨回调访问最新的行和列，
    // 无需在每次读写组件时重新定位块，也不会复制掩码或持有旧的块数组。
    internal readonly unsafe struct ChunkRows
    {
        private readonly EffEntity[] entities;
        private readonly ComponentColumn[] columns;

        internal ChunkRows(StorageLayout layout)
        {
            entities = new EffEntity[layout.ChunkCapacity];
            columns = new ComponentColumn[layout.IdLimit];
        }

        internal void BindColumns(StorageLayout layout, byte* data)
        {
            for (int cid = 0; cid < columns.Length; cid++)
            {
                long offset = layout.ColumnOffset(cid);
                if (offset >= 0) columns[cid].Data = data + offset;
            }
        }

        internal void ClearColumns() => Array.Clear(columns, 0, columns.Length);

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
        internal ulong GenerationAt(int row) => entities[row].Generation;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool OwnsRow(in EffEntity entity)
        {
            int row = entity.RowIndex;
            if (row >= entities.Length) return false;
            ref readonly var current = ref entities[row];
            return current.Generation == entity.Generation && current.Id == entity.Id;
        }

        internal ulong GetMask(int cid) => (uint)cid < (uint)columns.Length ? columns[cid].Mask : 0;
        internal bool Has(int cid, int row) => (GetMask(cid) & (1UL << row)) != 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T* Find<T>(int row) where T : unmanaged, EffComponent
        {
            int cid = ComponentsID<T>.TID;
            if ((uint)cid >= (uint)columns.Length) return null;
            ref var column = ref columns[cid];
            return (column.Mask & (1UL << row)) == 0 ? null : column.At<T>(row);
        }

        internal ref T GetState<T>(int cid, int row) where T : unmanaged, EffComponent =>
            ref *columns[cid].At<T>(row);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T* Add<T>(int row, int cid) where T : unmanaged, EffComponent
        {
            if ((uint)cid >= (uint)columns.Length || columns[cid].Data == null) return null;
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
