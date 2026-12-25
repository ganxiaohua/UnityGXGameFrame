using System;
using System.Collections.Generic;
using Unity.Collections.LowLevel.Unsafe;

namespace GameFrame.Runtime
{
    internal sealed class StorageLayout : IDisposable
    {
        private readonly int estimatedCount;
        private readonly World world;
        private readonly List<int> chunkIndices = new();
        private readonly Queue<int> availableIndices = new();
        private readonly long[] offsets;
        private bool frozen;

        internal readonly int LayoutIndex;
        internal readonly Type Type;
        internal readonly int ChunkCapacity;
        internal int ChunkCount => chunkIndices.Count;
        internal int ChunkIndexAt(int position) => chunkIndices[position];
        internal readonly List<int> ComponentIds = new();
        internal readonly List<CapabilitySystem> Systems = new();
        internal int ColumnCount => ComponentIds.Count;
        internal int ActiveMaskCount { get; private set; }
        internal int ReadyCount;
        internal int IdLimit { get; private set; }
        internal int InitialChunkCount => estimatedCount == 0 ? 0 : 1 + (estimatedCount - 1) / ChunkCapacity;
        internal int LiveCount { get; private set; }
        internal long EntitiesOffset { get; private set; }
        internal long ColumnsOffset { get; private set; }
        internal long ActiveOffset { get; private set; }
        internal long ChunkBytes { get; private set; }
        internal int Alignment { get; private set; } = 16;

        internal StorageLayout(World world, int layoutIndex, Type type, int estimate, int capacity)
        {
            this.world = world;
            LayoutIndex = layoutIndex;
            Type = type;
            estimatedCount = estimate;
            ChunkCapacity = capacity;
            offsets = new long[world.ComponentMetadata.Length];
            Array.Fill(offsets, -1L);
        }

        internal bool Contains(int cid) => (uint)cid < (uint)IdLimit && offsets[cid] >= 0;
        internal long ColumnOffset(int cid) => offsets[cid];

        internal void Bind<T>() where T : CapabilitySystem
        {
            if (world is not ECCWorld ecc)
                throw new InvalidOperationException("Capability systems require an ECCWorld.");
            var system = ecc.RequireCapability<T>();
            Include(system.StateComponentId, system);
        }

        internal void Include(int cid, CapabilitySystem system = null)
        {
            if (frozen) throw new InvalidOperationException($"Layout {Type} is already fixed.");
            var metadata = world.ComponentMetadata;
            if ((uint)cid >= (uint)metadata.Length || metadata[cid].Alignment == 0)
                throw new InvalidOperationException($"Register component {cid} before including it in {Type}.");
            if (metadata[cid].CapabilityState && system == null)
                throw new InvalidOperationException("Declare the system with BindCapability<T>() instead of its state.");
            if (Contains(cid)) return;

            ComponentIds.Add(cid);
            if (system != null)
            {
                Systems.Add(system);
                ActiveMaskCount = Math.Max(ActiveMaskCount, system.ID + 1);
            }
            IdLimit = Math.Max(IdLimit, cid + 1);

            var info = metadata[cid];
            offsets[cid] = Reserve(info.Stride, info.Alignment, ChunkCapacity);
        }

        private long Reserve<T>(int count) where T : unmanaged =>
            Reserve(UnsafeUtility.SizeOf<T>(), UnsafeUtility.AlignOf<T>(), count);

        private long Reserve(int stride, int alignment, int count)
        {
            Alignment = Math.Max(Alignment, alignment);
            long offset = checked(ChunkBytes + (alignment - 1)) & -(long)alignment;
            ChunkBytes = checked(offset + (long)stride * count);
            return offset;
        }

        internal void Build()
        {
            if (world is ECCWorld && !Contains(ComponentsID<CapabilityComponent>.TID))
                throw new InvalidOperationException($"Layout {Type} must include CapabilityComponent.");
            if (!frozen)
            {
                // 组件列在 Include 时排好，三个索引区的长度在布局冻结时才确定。
                EntitiesOffset = Reserve<EffEntity>(ChunkCapacity);
                ColumnsOffset = Reserve<ComponentColumn>(IdLimit);
                ActiveOffset = Reserve<ulong>(ActiveMaskCount);
                frozen = true;
            }
            while (ChunkCount < InitialChunkCount) AppendChunk();
        }

        private void AppendChunk()
        {
            int index = world.CreateChunk(this);
            chunkIndices.Add(index);
            availableIndices.Enqueue(index);
        }

        internal EffEntity Allocate(int id, ulong generation)
        {
            if (availableIndices.Count == 0) AppendChunk();
            int index = availableIndices.Peek();
            ref var chunk = ref world.GetChunk(index);
            var entity = chunk.Allocate(id, generation, index, Systems);
            if (chunk.Full) availableIndices.Dequeue();
            LiveCount++;
            return entity;
        }

        internal void Release(int chunkIndex, int row)
        {
            ref var chunk = ref world.GetChunk(chunkIndex);
            if (chunk.Full) availableIndices.Enqueue(chunkIndex);
            chunk.Release(row);
            LiveCount--;
        }

        public void Dispose()
        {
            frozen = true;
            chunkIndices.Clear();
            availableIndices.Clear();
        }
    }
}
