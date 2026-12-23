using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    public partial class World
    {
        private JumpIndexArray<EffEntity> children;
        private string[] entityNames;
        private readonly Stack<int> freeIds = new();
        private int componentDisposalDepth;
        private bool disposing;
        private bool initialized;
        // Shared across worlds; retained when entering Play Mode without domain reload.
        private static ulong nextEntityGeneration;
        internal static ulong LastEntityGeneration => nextEntityGeneration;
        public EntityEnumerable Children => new EntityEnumerable(children);
        public EntityEnumerable Entities => Children;
        public int ChildsCount => children.Count;

        public readonly struct EntityEnumerable
        {
            private readonly JumpIndexArray<EffEntity> items;
            internal EntityEnumerable(JumpIndexArray<EffEntity> items) { this.items = items; }
            public JumpIndexArray<EffEntity>.Enumerator GetEnumerator() => items.GetEnumerator();
        }

        private void InitializeChilds()
        {
            children = new JumpIndexArray<EffEntity>();
            entityNames = Array.Empty<string>();
            disposing = false;
            initialized = true;
        }

        public void EstimateChildsCount(int count)
        {
            RequireWorld();
            if (children.isInit) throw new InvalidOperationException("Entity storage has already been initialized.");
            EnsureEntityCapacity(Math.Max(1, count));
            InitComponents();
        }

        private void EnsureEntityCapacity(int count)
        {
            if (count <= entityNames.Length) return;
            count = Math.Max(count, entityNames.Length * 2);
            if (children.isInit) children.EnsureCapacity(count);
            else children.Init(count);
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
            // With no holes left, live IDs span [0, Count).
            bool recycled = freeIds.TryPeek(out int id);
            if (!recycled) id = children.Count;
            EnsureEntityCapacity(id + 1);
            var entity = layout.Allocate(id, checked(++nextEntityGeneration));
            if (recycled) freeIds.Pop();
            children.Set(id, entity);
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
                else if (FindChunk(entity) is { } chunk) PublishEntity(entity, chunk);
                return entity;
            }
            catch
            {
                DestroyEntity(entity);
                throw;
            }
        }

        internal void PublishEntity(EffEntity entity, StorageChunk chunk)
        {
            chunk.Publish(entity.RowIndex);
            if (groups.Count != 0)
                foreach (var entry in groups.Values) UpdateGroup(entry, entity);
        }

        protected virtual void OnEntityCreated(EffEntity entity) { }
        protected virtual void OnEntityDestroying(EffEntity entity) { }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsAlive(EffEntity entity) => FindChunk(entity) != null;

        public bool DestroyEntity(EffEntity entity)
        {
            var chunk = FindChunk(entity);
            int row = entity.RowIndex;
            if (chunk == null || chunk.IsDestroying(row)) return false;
            if ((chunk.InitializingMask & (1UL << row)) != 0)
                throw new InvalidOperationException("Cannot destroy an entity inside its own initialization callback.");
            chunk.BeginDestroy(row);
            // Capability callbacks must still be able to read/remove Owner components.
            OnEntityDestroying(entity);
            chunk.Invalidate(row);
            foreach (var entry in groups.Values) entry.group.EntitiesMap.Remove(entity);
            var ids = chunk.Layout.ComponentIds;
            for (int i = ids.Count - 1; i >= 0; i--)
                if (chunk.Has(ids[i], row)) ReleaseEntityComp(chunk, row, ids[i]);
            chunk.Layout.Release(chunk, row);
            entityNames[entity.Id] = null;
            children.Remove(entity.Id);
            freeIds.Push(entity.Id);
            return true;
        }

        public string GetName(EffEntity entity) { RequireChunk(entity); return entityNames[entity.Id]; }
        public void SetName(EffEntity entity, string name) { RequireChunk(entity); entityNames[entity.Id] = name; }

        /// <summary>Enabled components in layout declaration order.</summary>
        public IReadOnlyList<int> GetComponentIds(EffEntity entity)
        {
            var chunk = RequireChunk(entity);
            var ids = new List<int>(chunk.Layout.ColumnCount);
            foreach (int cid in chunk.Layout.ComponentIds)
                if (chunk.Has(cid, entity.RowIndex)) ids.Add(cid);
            return ids;
        }

        public IEntity.EntityState GetState(EffEntity entity) => IsAlive(entity) ? IEntity.EntityState.IsRunning : IEntity.EntityState.IsClear;

        private void DisposeChilds()
        {
            if (children.isInit)
            {
                // A destruction callback can also destroy another child.
                for (int i = children.Count - 1; i >= 0; i--)
                    if (i < children.Count) DestroyEntity(children[children.IndexList[i]]);
                children.Dispose();
            }
            freeIds.Clear();
            entityNames = Array.Empty<string>();
        }
    }
}
