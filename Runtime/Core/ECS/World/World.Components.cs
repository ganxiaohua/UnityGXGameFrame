using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace GameFrame.Runtime
{
    public unsafe partial class World
    {
        private static readonly byte[] bitPositions =
        {
            0, 1, 48, 2, 57, 49, 28, 3, 61, 58, 50, 42, 38, 29, 17, 4,
            62, 55, 59, 36, 53, 51, 43, 22, 45, 39, 33, 30, 24, 18, 12, 5,
            63, 47, 56, 27, 60, 41, 37, 16, 54, 35, 52, 21, 44, 32, 23, 11,
            46, 26, 40, 15, 34, 20, 31, 10, 25, 14, 19, 9, 13, 8, 7, 6,
        };

        internal static int PopRow(ref ulong mask)
        {
            ulong low = mask & unchecked(0UL - mask);
            mask &= mask - 1;
            return bitPositions[unchecked(low * 0x03f79d71b4cb0a89UL) >> 58];
        }

        private struct DefaultLayout { }

        internal struct ComponentInfo
        {
            public int Stride;
            public int Alignment;
            public bool CapabilityState;
        }

        private struct ComponentColumn
        {
            internal byte* Data;
            internal ulong Mask;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal T* At<T>(int row) where T : unmanaged, EffComponent => (T*)Data + row;
        }

        private ComponentInfo[] componentInfo;
        private readonly Dictionary<Type, StorageLayout> layoutsByType = new();
        private readonly List<StorageLayout> layouts = new();
        private StorageChunk[] chunksByIndex = Array.Empty<StorageChunk>();
        private int chunkCount;
        private bool layoutsBuilt;

        private void InitComponents()
        {
            if (MaxComponentCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(MaxComponentCount));
            componentInfo = new ComponentInfo[MaxComponentCount];
#if Tracked
            UnsafeUtility.SetLeakDetectionMode(NativeLeakDetectionMode.EnabledWithStackTrace);
#endif
        }

        private void RequireLayoutSetup()
        {
            RequireWorld();
            if (componentInfo == null)
                throw new InvalidOperationException("Initialize entity storage before registering components or layouts.");
            if (layoutsBuilt)
                throw new InvalidOperationException("The world's component layouts are already fixed.");
        }

        public void RegisterComp<T>() where T : unmanaged, EffComponent
        {
            RequireLayoutSetup();
            int cid = ComponentsID<T>.TID;
            if ((uint)cid >= (uint)componentInfo.Length)
                throw new IndexOutOfRangeException($"Component id {cid} exceeds the world's component capacity.");
            if (componentInfo[cid].Alignment != 0) return;

            componentInfo[cid] = new ComponentInfo
            {
                Stride = UnsafeUtility.SizeOf<T>(),
                Alignment = UnsafeUtility.AlignOf<T>(),
                CapabilityState = typeof(ICapabilityState).IsAssignableFrom(typeof(T))
            };
            ComponentDisposeAction.Register<T>(cid, MaxComponentCount);
        }

        public sealed class LayoutBuilder
        {
            private readonly StorageLayout layout;

            internal LayoutBuilder(StorageLayout layout) => this.layout = layout;

            public LayoutBuilder Include<T>() where T : unmanaged, EffComponent
            {
                layout.Include(ComponentsID<T>.TID);
                return this;
            }

            public LayoutBuilder BindCapability<T>() where T : CapabilitySystem
            {
                layout.Bind<T>();
                return this;
            }
        }

        public LayoutBuilder DefineLayout<TLayout>(int estimatedCount, int chunkCapacity)
        {
            RequireLayoutSetup();
            if (estimatedCount < 0) throw new ArgumentOutOfRangeException(nameof(estimatedCount));
            if (chunkCapacity < 1 || chunkCapacity > EffEntity.MaxChunkCapacity) throw new ArgumentOutOfRangeException(nameof(chunkCapacity));
            var type = typeof(TLayout);
            if (layoutsByType.ContainsKey(type)) throw new InvalidOperationException($"Duplicate layout {type}.");
            var layout = new StorageLayout(this, type, estimatedCount, chunkCapacity);
            layoutsByType.Add(type, layout);
            layouts.Add(layout);
            return new LayoutBuilder(layout);
        }

        public void BuildLayouts()
        {
            RequireLayoutSetup();
            if (layouts.Count == 0)
            {
                DefineLayout<DefaultLayout>(children.AllCount, Math.Min(EffEntity.MaxChunkCapacity, children.AllCount));
                for (int cid = 0; cid < componentInfo.Length; cid++)
                    if (componentInfo[cid].Alignment != 0 && !componentInfo[cid].CapabilityState)
                        layouts[0].Include(cid);
            }

            long initialChunks = 0;
            foreach (var layout in layouts) initialChunks += layout.InitialChunkCount;
            EnsureChunkCapacity(initialChunks);
            foreach (var layout in layouts) layout.Build();
            layoutsBuilt = true;
            OnLayoutsBuilt(layouts);
        }

        internal virtual void OnLayoutsBuilt(IReadOnlyList<StorageLayout> layouts) { }

        private void DestroyComp()
        {
            foreach (var layout in layouts) layout.Dispose();
            layoutsByType.Clear();
            layouts.Clear();
            chunksByIndex = Array.Empty<StorageChunk>();
            chunkCount = 0;
            layoutsBuilt = false;
            componentInfo = null;
        }

        private void EnsureChunkCapacity(long count)
        {
            if (count <= chunksByIndex.Length) return;
            if (count > EffEntity.MaxChunkCount)
                throw new InvalidOperationException("Entity chunk index capacity exceeded.");
            int capacity = Math.Max((int)count, Math.Min(EffEntity.MaxChunkCount, chunksByIndex.Length * 2));
            Array.Resize(ref chunksByIndex, capacity);
        }

        private StorageChunk CreateChunk(StorageLayout layout)
        {
            EnsureChunkCapacity(chunkCount + 1);
            var chunk = new StorageChunk(layout, chunkCount);
            chunksByIndex[chunkCount++] = chunk;
            return chunk;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal StorageChunk FindChunk(in EffEntity entity)
        {
            int index = entity.ChunkIndex;
            if (entity.Generation == 0 || index >= chunkCount) return null;
            var chunk = chunksByIndex[index];
            return chunk.OwnsRow(entity) ? chunk : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal StorageChunk RequireChunk(in EffEntity entity) => FindChunk(entity) ?? throw MissingEntity(entity);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static InvalidOperationException MissingEntity(EffEntity entity) =>
            new($"Entity {entity} is not alive in this world.");

        internal sealed class StorageLayout : IDisposable
        {
            private readonly int estimatedCount;
            private readonly World world;
            private readonly List<StorageChunk> chunks = new();
            private readonly Queue<StorageChunk> available = new();
            private readonly long[] offsets;
            private bool frozen;

            internal readonly Type Type;
            internal readonly int ChunkCapacity;
            internal IReadOnlyList<StorageChunk> Chunks => chunks;
            internal readonly List<int> ComponentIds = new();
            internal readonly List<CapabilitySystem> Systems = new();
            internal int ColumnCount => ComponentIds.Count;
            internal int ActiveMaskCount { get; private set; }
            internal int ReadyCount;
            internal int IdLimit { get; private set; }
            internal int InitialChunkCount => estimatedCount == 0 ? 0 : 1 + (estimatedCount - 1) / ChunkCapacity;
            internal int LiveCount { get; private set; }
            internal long ChunkBytes { get; private set; }
            internal int Alignment { get; private set; } = 16;

            internal StorageLayout(World world, Type type, int estimate, int capacity)
            {
                this.world = world;
                Type = type;
                estimatedCount = estimate;
                ChunkCapacity = capacity;
                offsets = new long[world.componentInfo.Length];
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
                var metadata = world.componentInfo;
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
                Alignment = Math.Max(Alignment, info.Alignment);
                long aligned = (ChunkBytes + info.Alignment - 1) & -(long)info.Alignment;
                offsets[cid] = aligned;
                ChunkBytes = aligned + (long)info.Stride * ChunkCapacity;
            }

            internal void Build()
            {
                if (world is ECCWorld && !Contains(ComponentsID<CapabilityComponent>.TID))
                    throw new InvalidOperationException($"Layout {Type} must include CapabilityComponent.");
                frozen = true;
                while (chunks.Count < InitialChunkCount) AppendChunk();
            }

            private void AppendChunk()
            {
                var chunk = world.CreateChunk(this);
                chunks.Add(chunk);
                available.Enqueue(chunk);
            }

            internal EffEntity Allocate(int id, ulong generation)
            {
                if (available.Count == 0) AppendChunk();
                var chunk = available.Peek();
                var entity = chunk.Allocate(id, generation);
                if (chunk.Full) available.Dequeue();
                LiveCount++;
                return entity;
            }

            internal void Release(StorageChunk chunk, int row)
            {
                if (chunk.Full) available.Enqueue(chunk);
                chunk.Release(row);
                LiveCount--;
            }

            public void Dispose()
            {
                frozen = true;
                foreach (var chunk in chunks) chunk.Dispose();
                chunks.Clear();
                available.Clear();
            }
        }

        internal sealed class StorageChunk : IDisposable
        {
            internal readonly StorageLayout Layout;
            internal readonly ulong[] Active;
            internal ulong ReadyMask { get; private set; }
            internal ulong InitializingMask;

            private byte* data;
            private readonly int index;
            private readonly EffEntity[] entities;
            private readonly ComponentColumn[] columns;
            private ulong freeRows;
            private ulong destroyingRows;

            internal bool Full => freeRows == 0;
            internal int Capacity => Layout.ChunkCapacity;

            internal StorageChunk(StorageLayout layout, int index)
            {
                Layout = layout;
                this.index = index;
                freeRows = ulong.MaxValue >> (64 - layout.ChunkCapacity);
                entities = new EffEntity[layout.ChunkCapacity];
                Active = layout.ActiveMaskCount == 0 ? Array.Empty<ulong>() : new ulong[layout.ActiveMaskCount];
                columns = new ComponentColumn[layout.IdLimit];
                if (layout.ChunkBytes == 0) return;
#if !Tracked
                data = (byte*)UnsafeUtility.Malloc(layout.ChunkBytes, layout.Alignment, Allocator.Persistent);
#else
                data = (byte*)UnsafeUtility.MallocTracked(layout.ChunkBytes, layout.Alignment, Allocator.Persistent, ConstTrackEdId.Components);
#endif
                UnsafeUtility.MemClear(data, layout.ChunkBytes);
                for (int cid = 0; cid < columns.Length; cid++)
                {
                    long offset = layout.ColumnOffset(cid);
                    if (offset >= 0) columns[cid].Data = data + offset;
                }
            }

            internal EffEntity Allocate(int id, ulong generation)
            {
                int row = PopRow(ref freeRows);
                ulong bit = 1UL << row;
                var systems = Layout.Systems;
                for (int i = 0; i < systems.Count; i++)
                    columns[systems[i].StateComponentId].Mask |= bit;
                return entities[row] = new EffEntity(id, generation, index, row);
            }

            internal bool IsDestroying(int row) => (destroyingRows & (1UL << row)) != 0;

            internal void BeginDestroy(int row) => destroyingRows |= 1UL << row;

            internal bool IsReady(int row) => (ReadyMask & (1UL << row)) != 0;

            internal void Publish(int row)
            {
                ReadyMask |= 1UL << row;
                Layout.ReadyCount++;
            }

            internal void Invalidate(int row)
            {
                if (IsReady(row))
                {
                    ReadyMask &= ~(1UL << row);
                    Layout.ReadyCount--;
                }
                entities[row] = default;
            }

            internal void Release(int row)
            {
                destroyingRows &= ~(1UL << row);
                freeRows |= 1UL << row;
            }

            internal EffEntity GetEntity(int row) => entities[row];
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
                if ((uint)cid >= (uint)columns.Length || columns[cid].Data == null)
                    throw new InvalidOperationException($"Layout {Layout.Type} does not include {typeof(T)}.");
                ref var column = ref columns[cid];
                ulong bit = 1UL << row;
                // Bound states are already enabled at allocation and cannot be removed.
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

            public void Dispose()
            {
                if (data == null) return;
                Array.Clear(columns, 0, columns.Length);
#if !Tracked
                UnsafeUtility.Free(data, Allocator.Persistent);
#else
                UnsafeUtility.FreeTracked(data, Allocator.Persistent);
#endif
                data = null;
            }
        }
    }
}
