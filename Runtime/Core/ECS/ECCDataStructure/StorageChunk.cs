using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace GameFrame.Runtime
{
    internal unsafe struct StorageChunk
    {
        internal readonly int LayoutIndex;
        private readonly int activeMaskCount;
        internal readonly ChunkRows Rows;
        private readonly ulong* active;
        internal ulong ReadyMask { readonly get; private set; }
        internal ulong InitializingMask;

        private readonly byte* data;
        private ulong freeRows;
        private ulong destroyingRows;

        internal readonly bool Full => freeRows == 0;
        internal readonly ulong AllocatedMask => Rows.CapacityMask & ~freeRows;

        internal StorageChunk(StorageLayout layout) : this()
        {
            LayoutIndex = layout.LayoutIndex;
            activeMaskCount = layout.ActiveMaskCount;
#if !Tracked
            data = (byte*)UnsafeUtility.Malloc(layout.ChunkBytes, layout.Alignment, Allocator.Persistent);
#else
            data = (byte*)UnsafeUtility.MallocTracked(layout.ChunkBytes, layout.Alignment, Allocator.Persistent, ConstTrackEdId.Components);
#endif
            UnsafeUtility.MemClear(data, layout.ChunkBytes);
            Rows = new ChunkRows(layout, data);
            freeRows = Rows.CapacityMask;
            active = (ulong*)(data + layout.ActiveOffset);
        }

        internal readonly ref ulong ActiveMask(int systemId)
        {
            if ((uint)systemId >= (uint)activeMaskCount) throw new IndexOutOfRangeException();
            return ref active[systemId];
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

        internal void EndDestroy(int row) => destroyingRows &= ~(1UL << row);

        internal readonly bool IsReady(int row) => (ReadyMask & (1UL << row)) != 0;

        internal void Publish(int row) => ReadyMask |= 1UL << row;

        internal void Invalidate(int row)
        {
            ReadyMask &= ~(1UL << row);
            Rows.Invalidate(row);
        }

        internal void Release(int row) => freeRows |= 1UL << row;

        internal void Dispose()
        {
            if (data == null) return;
#if !Tracked
            UnsafeUtility.Free(data, Allocator.Persistent);
#else
            UnsafeUtility.FreeTracked(data, Allocator.Persistent);
#endif
            this = default;
        }
    }
}
