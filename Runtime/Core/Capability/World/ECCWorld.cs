using System;
using System.Collections.Generic;

namespace GameFrame.Runtime
{
    public abstract unsafe partial class ECCWorld : World
    {
        private int maxCapabilityTag;
        private Group destroyGroup;
        private readonly List<EffEntity> pendingDestroy = new();

        protected void InitCapabilitys(int maxTag) => maxCapabilityTag = maxTag;

        protected override void OnEntityCreated(EffEntity child)
        {
            AddComp<CapabilityComponent>(child)->Init(maxCapabilityTag);
        }

        public void FinishEntityCreation(EffEntity entity)
        {
            ref var chunk = ref RequireChunk(entity);
            int row = entity.RowIndex;
            ulong bit = 1UL << row;
            if (chunk.IsReady(row) || chunk.IsDestroying(row) || (chunk.InitializingMask & bit) != 0)
                throw new InvalidOperationException($"Cannot finish creating {entity} twice or during destruction.");

            var systems = GetLayout(chunk.LayoutIndex).Systems;
            var context = new CapabilityContext(this, entity, chunk.Rows);
            int initialized = 0;
            using var callbacks = new ChunkCallbackScope(this);
            chunk.InitializingMask |= bit;
            try
            {
                for (; initialized < systems.Count; initialized++)
                    systems[initialized].InitializeEntity(in context);
            }
            catch
            {
                try
                {
                    while (initialized > 0) systems[--initialized].DestroyEntity(in context);
                }
                finally
                {
                    // 初始化和回滚回调都可能导致块数组扩容。
                    GetChunk(entity.ChunkIndex).InitializingMask &= ~bit;
                    DestroyEntity(entity);
                }
                throw;
            }
            GetChunk(entity.ChunkIndex).InitializingMask &= ~bit;
            PublishEntity(entity);
        }

        protected override void OnEntityDestroying(EffEntity entity)
        {
            ref var chunk = ref RequireChunk(entity);
            if (!chunk.IsReady(entity.RowIndex)) return;
            // State and ordinary components remain available through the last cleanup callback.
            var systems = GetLayout(chunk.LayoutIndex).Systems;
            var context = new CapabilityContext(this, entity, chunk.Rows);
            for (int i = systems.Count - 1; i >= 0; i--) systems[i].DestroyEntity(in context);
        }

        public bool IsCapabilityActive<T>(EffEntity entity) where T : CapabilitySystem =>
            byType.TryGetValue(typeof(T), out var system) && IsCapabilityActive(entity, system);

        public bool IsCapabilityActive(EffEntity entity, CapabilitySystem system)
        {
            if (system == null || (uint)system.ID >= (uint)capabilitySystems.Count || capabilitySystems[system.ID] != system)
                return false;
            int index = FindChunkIndex(entity);
            if (index < 0) return false;
            ref var chunk = ref GetChunk(index);
            return GetLayout(chunk.LayoutIndex).Contains(system.StateComponentId) &&
                   (chunk.ActiveMask(system.ID) & (1UL << entity.RowIndex)) != 0;
        }

        public override void OnUpdate(float elapseSeconds, float realElapseSeconds)
        {
            base.OnUpdate(elapseSeconds, realElapseSeconds);
            RunCapabilities(CapabilitysUpdateMode.Update, DeltaTime, realElapseSeconds);
        }

        /// <summary>Process one batch of marked entities at the point chosen by the derived world.</summary>
        protected void DestroyPendingEntities()
        {
            var members = destroyGroup?.EntitiesMap;
            if (members == null || members.Count == 0) return;
            pendingDestroy.Clear();
            pendingDestroy.AddRange(members.Datas);
            pendingDestroy.Reverse(1, pendingDestroy.Count - 1);
            foreach (var entity in pendingDestroy)
                if (HasComp<DestroyComp>(entity)) DestroyEntity(entity);
        }

        public override void OnFixedUpdate(float elapseSeconds, float realElapseSeconds)
        {
            base.OnFixedUpdate(elapseSeconds, realElapseSeconds);
            RunCapabilities(CapabilitysUpdateMode.FixedUpdate, FixedDeltaTime, realElapseSeconds);
        }

        public override void OnLateUpdate(float elapseSeconds, float realElapseSeconds)
        {
            base.OnLateUpdate(elapseSeconds, realElapseSeconds);
            RunCapabilities(CapabilitysUpdateMode.LateUpdate, DeltaTime, realElapseSeconds);
        }

        protected override void OnDisposeSystems()
        {
            DisposeCapabilities();
            destroyGroup = null;
            pendingDestroy.Clear();
            base.OnDisposeSystems();
        }
    }
}
