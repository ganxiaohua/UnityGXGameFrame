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

        private Dictionary<Matcher, (Matcher matcher, IndexHashSet<EffEntity> group)> groups;

        private List<(Matcher matcher, IndexHashSet<EffEntity> group)>[] groupsByComponent;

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
            groupsByComponent = new List<(Matcher, IndexHashSet<EffEntity>)>[MaxComponentCount];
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

        /// <summary>返回由世界维护的实时查询结果。调用方只读，同一条件复用同一集合。</summary>
        public IndexHashSet<EffEntity> GetGroup(Matcher matcher)
        {
            RequireWorld();
            if (groups.TryGetValue(matcher, out var cached))
            {
                if (!ReferenceEquals(cached.matcher, matcher)) Matcher.ClearMatcher(matcher);
                return cached.group;
            }

            var group = new IndexHashSet<EffEntity>(ChildsCount);
            PopulateGroup(group, matcher);

            var entry = (matcher, group);
            groups.Add(matcher, entry);
            foreach (var cid in matcher.Indices)
                (groupsByComponent[cid] ??= new()).Add(entry);

            return group;
        }

        private void PopulateGroup(IndexHashSet<EffEntity> group, Matcher matcher)
        {
            // 首次建组与 Children 按相同的布局、块、行倒序遍历，只收录已发布的匹配行。
            for (int layoutIndex = layouts.Count - 1; layoutIndex >= 0; layoutIndex--)
            {
                var layout = layouts[layoutIndex];
                if (layout.ReadyCount == 0 || !matcher.CanMatch(layout)) continue;
                for (int i = layout.ChunkCount - 1; i >= 0; i--)
                {
                    ref var chunk = ref GetChunk(layout.ChunkIndexAt(i));
                    ulong rows = matcher.MatchRows(in chunk.Rows, chunk.ReadyMask);
                    while (rows != 0)
                        group.Add(chunk.Rows.GetEntity(PopLastRow(ref rows)));
                }
            }
        }

        private void UpdateGroups(int cid, EffEntity entity, in ChunkRows rows)
        {
            var affected = groupsByComponent[cid];
            if (affected == null) return;
            ulong rowBit = 1UL << entity.RowIndex;
            for (int i = 0; i < affected.Count; i++)
                UpdateGroup(affected[i], entity, in rows, rowBit);
        }

        private static void UpdateGroup((Matcher matcher, IndexHashSet<EffEntity> group) entry,
            EffEntity entity, in ChunkRows rows, ulong rowBit)
        {
            if (entry.matcher.MatchRows(in rows, rowBit) != 0) entry.group.Add(entity);
            else entry.group.Remove(entity);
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
                group.Clear();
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
