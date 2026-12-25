using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    public partial class World
    {
        private int nextId;
        private string[] entityNames;
        private readonly Stack<int> freeIds = new();
        private int componentDisposalDepth;
        private bool disposing;
        private bool initialized;
        // Shared across worlds; retained when entering Play Mode without domain reload.
        private static ulong nextEntityGeneration;
        internal static ulong LastEntityGeneration => nextEntityGeneration;

        /// <summary>按布局、块、行倒序遍历存活实体，包含尚未发布的实体。</summary>
        public EntityEnumerable Children => new EntityEnumerable(this);
        public EntityEnumerable Entities => Children;
        public int ChildsCount => nextId - freeIds.Count;

        private void InitializeChilds()
        {
            entityNames = Array.Empty<string>();
            disposing = false;
            initialized = true;
        }

        public void EstimateChildsCount(int count)
        {
            RequireWorld();
            if (entityNames.Length != 0) throw new InvalidOperationException("Entity storage has already been initialized.");
            EnsureEntityCapacity(Math.Max(1, count));
            InitComponents();
        }

        private void EnsureEntityCapacity(int count)
        {
            if (count <= entityNames.Length) return;
            count = Math.Max(count, entityNames.Length * 2);
            Array.Resize(ref entityNames, count);
        }

        public EffEntity CreateEntity()
        {
            RequireWorld();
            if (layouts.Count == 0) BuildLayouts();
            if (layouts.Count != 1)
                throw new InvalidOperationException("Use CreateEntity<TLayout>() to select an entity layout.");
            return CreateEntity(layouts[0]);
        }

        public EffEntity CreateEntity<TLayout>() => CreateEntity<TLayout>(null);

        /// <summary>Populate the owner before publishing it. Return false to cancel creation.</summary>
        public EffEntity CreateEntity<TLayout>(Func<EffEntity, bool> initialize)
        {
            RequireWorld();
            if (!layoutsByType.TryGetValue(typeof(TLayout), out var layout))
                throw new InvalidOperationException($"Unknown entity layout {typeof(TLayout)}.");
            return CreateEntity(layout, initialize);
        }

        private EffEntity CreateEntity(StorageLayout layout, Func<EffEntity, bool> initialize = null)
        {
            if (disposing || componentDisposalDepth != 0)
                throw new InvalidOperationException("Entities cannot be created during world or component disposal.");
            if (!layoutsBuilt) throw new InvalidOperationException("Call BuildLayouts before creating entities.");
            bool recycled = freeIds.TryPeek(out int id);
            if (!recycled) id = nextId;
            EnsureEntityCapacity(id + 1);
            var entity = layout.Allocate(id, checked(++nextEntityGeneration));
            if (recycled) freeIds.Pop();
            else nextId++;
            using var callbacks = new ChunkCallbackScope(this);
            try
            {
                OnEntityCreated(entity);
                if (initialize != null && !initialize(entity))
                {
                    DestroyEntity(entity);
                    return default;
                }

                if (this is ECCWorld ecc)
                {
                    // Without a callback the caller still owns the two-phase creation process.
                    if (initialize != null) ecc.FinishEntityCreation(entity);
                }
                else if (IsAlive(entity)) PublishEntity(entity);
                return entity;
            }
            catch
            {
                DestroyEntity(entity);
                throw;
            }
        }

        internal void PublishEntity(EffEntity entity)
        {
            ref var chunk = ref GetChunk(entity.ChunkIndex);
            chunk.Publish(entity.RowIndex);
            GetLayout(chunk.LayoutIndex).ReadyCount++;
            if (groups.Count == 0) return;
            ulong rowBit = 1UL << entity.RowIndex;
            foreach (var entry in groups.Values) UpdateGroup(entry, entity, in chunk.Rows, rowBit);
        }

        protected virtual void OnEntityCreated(EffEntity entity) { }
        protected virtual void OnEntityDestroying(EffEntity entity) { }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsAlive(EffEntity entity) => FindChunkIndex(entity) >= 0;

        public bool DestroyEntity(EffEntity entity)
        {
            int index = FindChunkIndex(entity);
            if (index < 0) return false;
            ref var chunk = ref GetChunk(index);
            int row = entity.RowIndex;
            if (chunk.IsDestroying(row)) return false;
            if ((chunk.InitializingMask & (1UL << row)) != 0)
                throw new InvalidOperationException("Cannot destroy an entity inside its own initialization callback.");
            chunk.BeginDestroy(row);
            try
            {
                using var callbacks = new ChunkCallbackScope(this);
                OnEntityDestroying(entity);
            }
            finally
            {
                // 回调可能扩容块数组。若回调抛出，仍要允许后续重新销毁这一行。
                chunk = ref GetChunk(index);
                chunk.EndDestroy(row);
            }
            var layout = GetLayout(chunk.LayoutIndex);
            if (chunk.IsReady(row)) layout.ReadyCount--;
            chunk.Invalidate(row);
            foreach (var entry in groups.Values) entry.group.Remove(entity);
            var ids = layout.ComponentIds;
            for (int i = ids.Count - 1; i >= 0; i--)
                if (chunk.Rows.Has(ids[i], row)) ReleaseEntityComp(ref chunk, row, ids[i]);
            layout.Release(index, row);
            entityNames[entity.Id] = null;
            freeIds.Push(entity.Id);
            return true;
        }

        public string GetName(EffEntity entity) { RequireChunk(entity); return entityNames[entity.Id]; }
        public void SetName(EffEntity entity, string name) { RequireChunk(entity); entityNames[entity.Id] = name; }

        /// <summary>Enabled components in layout declaration order.</summary>
        public IReadOnlyList<int> GetComponentIds(EffEntity entity)
        {
            ref var chunk = ref RequireChunk(entity);
            var layout = GetLayout(chunk.LayoutIndex);
            var ids = new List<int>(layout.ColumnCount);
            foreach (int cid in layout.ComponentIds)
                if (chunk.Rows.Has(cid, entity.RowIndex)) ids.Add(cid);
            return ids;
        }

        public IEntity.EntityState GetState(EffEntity entity) => IsAlive(entity) ? IEntity.EntityState.IsRunning : IEntity.EntityState.IsClear;

        private void DisposeChilds()
        {
            foreach (var entity in Children) DestroyEntity(entity);
            freeIds.Clear();
            nextId = 0;
            entityNames = Array.Empty<string>();
        }
    }
}
