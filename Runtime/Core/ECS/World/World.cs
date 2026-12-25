using System;
using System.Collections.Generic;
using GameFrame.Runtime.WorldData;

namespace GameFrame.Runtime
{
    /// <summary>
    /// Main-thread entity/component access. Growing a layout does not move existing rows.
    /// Component refs and pointers expire on removal, entity destruction or world disposal.
    /// Async callers must verify Versions and entity lifetime before reacquiring components.
    /// </summary>
    public abstract partial class World : IEntity, IVersions, IInitializeSystem<int>, IUpdateSystem, IFixedUpdateSystem, ILateUpdateSystem
    {
        public IEntity Parent { get; private set; }

        public int ID { get; private set; }

        public string Name { get; set; }

        public int Versions { get; private set; }

        public IEntity.EntityState State { get; private set; }

        public bool IsAction => State == IEntity.EntityState.IsRunning;

        public int MaxComponentCount { get; private set; }

        public float DeltaTime { get; private set; }

        public float FixedDeltaTime { get; private set; }

        public float LateDeltaTime { get; private set; }

        public float Multiple { get; private set; }

        public float WorldTime { get; private set; }

        private Dictionary<Matcher, (Matcher matcher, Group group)> groups;

        private List<(Matcher matcher, Group group)>[] groupsByComponent;

        public void OnDirty(IEntity parent, int id)
        {
            State = IEntity.EntityState.IsRunning;
            Parent = parent;
            ID = id;
            Versions++;
        }

        public virtual void OnInitialize(int maxComponentCount)
        {
            if (initialized) throw new InvalidOperationException("World has already been initialized.");
            MaxComponentCount = maxComponentCount;
            WorldTime = 0;
            groupsByComponent = new List<(Matcher, Group)>[MaxComponentCount];
            groups = new();
            InitializeChilds();
            SetMultiple(1);
            InitializeWorld();
        }

        private void RequireWorld()
        {
            if (!initialized) throw new InvalidOperationException("World is not initialized or has been disposed.");
        }

        protected virtual void SetMultiple(float mul)
        {
            Multiple = mul;
        }

        public Group GetGroup(Matcher matcher)
        {
            RequireWorld();
            if (groups.TryGetValue(matcher, out var cached))
            {
                if (!ReferenceEquals(cached.matcher, matcher)) Matcher.ClearMatcher(matcher);
                return cached.group;
            }

            var group = new Group(ChildsCount);
            PopulateGroup(group, matcher);

            var entry = (matcher, group);
            groups.Add(matcher, entry);
            foreach (var cid in matcher.Indices)
                (groupsByComponent[cid] ??= new()).Add(entry);

            return group;
        }

        private void PopulateGroup(Group group, Matcher matcher)
        {
            int last = ChildsCount - 1;
            if (last < 0) return;
            
            int words = (last >> 6) + 1;
            Span<ulong> matches = words <= 256 ? stackalloc ulong[words] : new ulong[words];
            matches.Clear();
            foreach (var layout in layouts)
            {
                if (layout.ReadyCount == 0 || !matcher.CanMatch(layout)) continue;
                for (int i = 0; i < layout.ChunkCount; i++)
                {
                    ref var chunk = ref GetChunk(layout.ChunkIndexAt(i));
                    ulong rows = matcher.MatchRows(in chunk);
                    while (rows != 0)
                    {
                        var entity = chunk.Rows.GetEntity(PopRow(ref rows));
                        int position = last - children.PositionOf(entity.Id);
                        matches[position >> 6] |= 1UL << (position & 63);
                    }
                }
            }

            for (int i = 0; i < words; i++)
            {
                ulong bits = matches[i];
                while (bits != 0)
                {
                    int position = (i << 6) + PopRow(ref bits);
                    group.EntitiesMap.Add(children[children.IndexList[last - position]]);
                }
            }
        }

        private void UpdateGroups(int cid, EffEntity entity)
        {
            var affected = groupsByComponent[cid];
            if (affected == null) return;
            foreach (var entry in affected) UpdateGroup(entry, entity);
        }

        private void UpdateGroup((Matcher matcher, Group group) entry, EffEntity entity)
        {
            var members = entry.group.EntitiesMap;
            if (entry.matcher.Match(this, entity)) members.Add(entity);
            else members.Remove(entity);
        }

        protected virtual void OnDisposeSystems()
        {
        }

        // 回调可嵌套创建或销毁其他实体，但不能释放外层仍在使用的块内存。
        private int chunkCallbackDepth;

        internal readonly ref struct ChunkCallbackScope
        {
            private readonly World world;

            internal ChunkCallbackScope(World world)
            {
                this.world = world;
                world.chunkCallbackDepth++;
            }

            public void Dispose() => world.chunkCallbackDepth--;
        }

        internal void RequireDisposalAllowed()
        {
            if (chunkCallbackDepth != 0 || componentDisposalDepth != 0)
                throw new InvalidOperationException("Cannot dispose a world during an entity, capability or component callback.");
        }

        public virtual void Dispose()
        {
            if (disposing || !initialized) return;
            RequireDisposalAllowed();
            disposing = true;
            DisposeCore();
        }

        // 派生世界的资源清理也必须在释放检查之后开始。
        protected virtual void DisposeCore()
        {
            DisposeChilds();
            OnDisposeSystems();
            DisposeWorld();

            foreach (var (matcher, group) in groups.Values)
            {
                group.EntitiesMap.Clear();
                Matcher.ClearMatcher(matcher);
            }

            Versions++;
            State = IEntity.EntityState.IsClear;
            groupsByComponent = null;
            groups.Clear();
            groups = null;
            DestroyComp();
            initialized = false;
            Parent = null;
        }

        public virtual void OnUpdate(float elapseSeconds, float realElapseSeconds)
        {
            DeltaTime = elapseSeconds * Multiple;
            WorldTime += DeltaTime;
        }

        public virtual void OnFixedUpdate(float elapseSeconds, float realElapseSeconds)
        {
            FixedDeltaTime = elapseSeconds * Multiple;
        }

        public virtual void OnLateUpdate(float elapseSeconds, float realElapseSeconds)
        {
            LateDeltaTime = elapseSeconds * Multiple;
        }
    }
}
