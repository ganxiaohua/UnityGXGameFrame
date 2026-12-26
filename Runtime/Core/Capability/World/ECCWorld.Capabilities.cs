using System;
using System.Collections.Generic;

namespace GameFrame.Runtime
{

    public abstract partial class ECCWorld
    {
        private readonly List<CapabilitySystem> capabilitySystems = new();
        private readonly Dictionary<Type, CapabilitySystem> byType = new();
        private readonly HashSet<int> stateIds = new();
        private readonly List<CapabilitySystem>[] stages = { new(), new(), new(), new() };
        public IReadOnlyList<CapabilitySystem> CapabilitySystems => capabilitySystems;

        internal CapabilitySystem RequireCapability<T>() where T : CapabilitySystem =>
            byType.TryGetValue(typeof(T), out var system) ? system :
                throw new InvalidOperationException($"Register capability {typeof(T).Name} before defining its layout.");

        public void RegisterCapability<T>() where T : CapabilitySystem, new()
        {
            var system = new T();
            if (stateIds.Contains(system.StateComponentId))
                throw new InvalidOperationException($"Duplicate capability state for {typeof(T).Name}.");
            system.RegisterState(this);
            system.Initialize(this, capabilitySystems.Count);
            byType.Add(typeof(T), system);
            stateIds.Add(system.StateComponentId);
            capabilitySystems.Add(system);
            var stage = stages[(int)system.UpdateMode];
            int index = stage.FindIndex(other => other.TickGroupOrder > system.TickGroupOrder);
            stage.Insert(index < 0 ? stage.Count : index, system);
        }

        internal sealed override void OnLayoutsBuilt(IReadOnlyList<StorageLayout> layouts)
        {
            int destroyId = ComponentsID<DestroyComp>.TID;
            for (int i = 0; i < layouts.Count; i++)
            {
                var layout = layouts[i];
                foreach (var system in layout.Systems) system.AddLayout(layout);
                if (destroyGroup == null && layout.Contains(destroyId))
                    destroyGroup = GetGroup(Matcher.SetAll(destroyId));
            }
        }

        protected bool HasReadyEntities(CapabilitysUpdateMode mode)
        {
            foreach (var system in stages[(int)mode])
                if (system.HasEntities) return true;
            return false;
        }

        protected void RunCapabilities(CapabilitysUpdateMode mode, float delta, float real)
        {
            using var callbacks = new ChunkCallbackScope(this);
            foreach (var system in stages[(int)mode])
            {
                bool hasEntities = system.HasEntities;
                var batch = system as ICapabilityBatch;
                if (!hasEntities && batch?.HasPending != true) continue;
                using var sample = new Profiler(system);
                if (batch == null)
                {
                    system.Run(delta, real);
                    continue;
                }

                batch.BeginStep();
                try
                {
                    if (hasEntities) system.Run(delta, real);
                }
                finally
                {
                    batch.EndStep();
                }
            }
        }

        private void DisposeCapabilities()
        {
            foreach (var system in capabilitySystems) system.Dispose();
            foreach (var stage in stages) stage.Clear();
            capabilitySystems.Clear();
            byType.Clear();
            stateIds.Clear();
        }
    }
}
