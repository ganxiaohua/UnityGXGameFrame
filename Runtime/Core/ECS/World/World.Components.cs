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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int PopLastRow(ref ulong mask)
        {
            int row = 63 - new BitField64(mask).CountLeadingZeros();
            mask &= ~(1UL << row);
            return row;
        }

        private struct DefaultLayout { }

        private ComponentInfo[] componentInfo;
        internal ReadOnlySpan<ComponentInfo> ComponentMetadata => componentInfo;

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
            var layout = new StorageLayout(this, layouts.Count, type, estimatedCount, chunkCapacity);
            layoutsByType.Add(type, layout);
            layouts.Add(layout);
            return new LayoutBuilder(layout);
        }

        public void BuildLayouts()
        {
            RequireLayoutSetup();
            if (layouts.Count == 0)
            {
                int capacity = entityNames.Length;
                DefineLayout<DefaultLayout>(capacity, Math.Min(EffEntity.MaxChunkCapacity, capacity));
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
            for (int i = 0; i < chunkCount; i++) chunksByIndex[i].Dispose();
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

        internal int CreateChunk(StorageLayout layout)
        {
            EnsureChunkCapacity(chunkCount + 1);
            chunksByIndex[chunkCount] = new StorageChunk(layout);
            return chunkCount++;
        }

        // 全局块索引在本世界内固定。扩容会复制块元数据，跨业务回调后须按索引重新取引用。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref StorageChunk GetChunk(int index) => ref chunksByIndex[index];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal StorageLayout GetLayout(int index) => layouts[index];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int FindChunkIndex(in EffEntity entity)
        {
            int index = entity.ChunkIndex;
            if (entity.Generation == 0 || index >= chunkCount) return -1;
            return chunksByIndex[index].Rows.OwnsRow(entity) ? index : -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref StorageChunk RequireChunk(in EffEntity entity)
        {
            int index = entity.ChunkIndex;
            if (entity.Generation == 0 || index >= chunkCount) throw MissingEntity(entity);
            ref var chunk = ref chunksByIndex[index];
            if (!chunk.Rows.OwnsRow(entity)) throw MissingEntity(entity);
            return ref chunk;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static InvalidOperationException MissingEntity(EffEntity entity) =>
            new($"Entity {entity} is not alive in this world.");
    }
}
