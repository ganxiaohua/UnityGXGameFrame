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

        /// <summary>Publish a fully populated owner to its layout's systems and cached groups once.</summary>
        public void FinishEntityCreation(EffEntity entity)
        {
            var chunk = RequireChunk(entity);
            int row = entity.RowIndex;
            ulong bit = 1UL << row;
            if (chunk.IsReady(row) || chunk.IsDestroying(row) || (chunk.InitializingMask & bit) != 0)
                throw new InvalidOperationException($"Cannot finish creating {entity} twice or during destruction.");

            var systems = chunk.Layout.Systems;
            int initialized = 0;
            chunk.InitializingMask |= bit;
            try
            {
                for (; initialized < systems.Count; initialized++)
                    systems[initialized].InitializeEntity(entity);
            }
            catch
            {
                try
                {
                    while (initialized > 0) systems[--initialized].DestroyEntity(entity, chunk);
                }
                finally
                {
                    chunk.InitializingMask &= ~bit;
                    DestroyEntity(entity);
                }
                throw;
            }
            chunk.InitializingMask &= ~bit;
            PublishEntity(entity, chunk);
        }

        protected override void OnEntityDestroying(EffEntity entity)
        {
            var chunk = RequireChunk(entity);
            if (!chunk.IsReady(entity.RowIndex)) return;
            // State and ordinary components remain available through the last cleanup callback.
            var systems = chunk.Layout.Systems;
            for (int i = systems.Count - 1; i >= 0; i--) systems[i].DestroyEntity(entity, chunk);
        }

        public bool IsCapabilityActive<T>(EffEntity entity) where T : CapabilitySystem =>
            byType.TryGetValue(typeof(T), out var system) && IsCapabilityActive(entity, system);

        public bool IsCapabilityActive(EffEntity entity, CapabilitySystem system)
        {
            if (system == null || (uint)system.ID >= (uint)capabilitySystems.Count || capabilitySystems[system.ID] != system)
                return false;
            var chunk = FindChunk(entity);
            return chunk != null && chunk.Layout.Contains(system.StateComponentId) &&
                   (chunk.Active[system.ID] & (1UL << entity.RowIndex)) != 0;
        }

        public override void OnUpdate(float elapseSeconds, float realElapseSeconds)
        {
            base.OnUpdate(elapseSeconds, realElapseSeconds);
            RunCapabilities(CapabilitysUpdateMode.Update, DeltaTime, realElapseSeconds);
            OnUpdateSystem(DeltaTime, realElapseSeconds);
        }

        /// <summary>Process one batch of marked entities at the point chosen by the derived world.</summary>
        protected void DestroyPendingEntities()
        {
            var members = destroyGroup?.EntitiesMap;
            if (members == null || members.Count == 0) return;

            // Callbacks may change the group or recycle a row while this batch is running.
            pendingDestroy.Clear();
            pendingDestroy.AddRange(members.Datas);
            // RemoveSwapBack fills the first slot from the tail. Follow it to avoid repeated linear searches.
            pendingDestroy.Reverse(1, pendingDestroy.Count - 1);
            foreach (var entity in pendingDestroy)
                if (HasComp<DestroyComp>(entity)) DestroyEntity(entity);
        }

        public override void OnFixedUpdate(float elapseSeconds, float realElapseSeconds)
        {
            base.OnFixedUpdate(elapseSeconds, realElapseSeconds);
            RunCapabilities(CapabilitysUpdateMode.FixedUpdate, FixedDeltaTime, realElapseSeconds);
            OnFixedUpdateSystem(FixedDeltaTime, realElapseSeconds);
        }

        public override void OnLateUpdate(float elapseSeconds, float realElapseSeconds)
        {
            base.OnLateUpdate(elapseSeconds, realElapseSeconds);
            RunCapabilities(CapabilitysUpdateMode.LateUpdate, DeltaTime, realElapseSeconds);
            OnLateUpdateSystem(DeltaTime, realElapseSeconds);
        }

        protected override void OnDisposeSystems()
        {
            DisposeCapabilities();
            destroyGroup = null;
            pendingDestroy.Clear();
            DisposeSystem();
            base.OnDisposeSystems();
        }
    }
}
