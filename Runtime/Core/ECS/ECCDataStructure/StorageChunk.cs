using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace GameFrame.Runtime
{
    internal unsafe struct StorageChunk
    {
        internal readonly int LayoutIndex;
        internal readonly ChunkRows Rows;
        internal readonly ulong[] Active;
        internal ulong ReadyMask { readonly get; private set; }
        internal ulong InitializingMask;

        private byte* data;
        private ulong freeRows;
        private ulong destroyingRows;

        internal readonly bool Full => freeRows == 0;

        internal StorageChunk(StorageLayout layout) : this()
        {
            LayoutIndex = layout.LayoutIndex;
            freeRows = ulong.MaxValue >> (64 - layout.ChunkCapacity);
            Rows = new ChunkRows(layout);
            Active = layout.ActiveMaskCount == 0 ? Array.Empty<ulong>() : new ulong[layout.ActiveMaskCount];
            if (layout.ChunkBytes == 0) return;
#if !Tracked
            data = (byte*)UnsafeUtility.Malloc(layout.ChunkBytes, layout.Alignment, Allocator.Persistent);
#else
            data = (byte*)UnsafeUtility.MallocTracked(layout.ChunkBytes, layout.Alignment, Allocator.Persistent, ConstTrackEdId.Components);
#endif
            UnsafeUtility.MemClear(data, layout.ChunkBytes);
            Rows.BindColumns(layout, data);
        }

        internal EffEntity Allocate(int id, ulong generation, int chunkIndex, List<CapabilitySystem> systems)
        {
            int row = World.PopRow(ref freeRows);
            var entity = new EffEntity(id, generation, chunkIndex, row);
            Rows.Initialize(entity, systems);
            return entity;
        }

        internal readonly bool IsDestroying(int row) => (destroyingRows & (1UL << row)) != 0;

        internal void BeginDestroy(int row) => destroyingRows |= 1UL << row;

        internal readonly bool IsReady(int row) => (ReadyMask & (1UL << row)) != 0;

        internal void Publish(int row) => ReadyMask |= 1UL << row;

        internal void Invalidate(int row)
        {
            ReadyMask &= ~(1UL << row);
            Rows.Invalidate(row);
        }

        internal void Release(int row)
        {
            destroyingRows &= ~(1UL << row);
            freeRows |= 1UL << row;
        }

        internal void Dispose()
        {
            if (data == null) return;
            Rows.ClearColumns();
#if !Tracked
            UnsafeUtility.Free(data, Allocator.Persistent);
#else
            UnsafeUtility.FreeTracked(data, Allocator.Persistent);
#endif
            data = null;
        }
    }
}
