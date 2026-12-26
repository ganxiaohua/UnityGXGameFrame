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
        private Stack<ChunkJobBuffers> freeChunkBuffers;
        public IReadOnlyList<CapabilitySystem> CapabilitySystems => capabilitySystems;

        // 收集期间的回调可能驱动其他阶段，嵌套系统需要独立的块列表。
        internal ChunkJobBuffers RentChunkJobBuffers()
        {
            freeChunkBuffers ??= new Stack<ChunkJobBuffers>(1);
            if (!freeChunkBuffers.TryPop(out var buffers)) return new ChunkJobBuffers();
            buffers.Chunks.Clear();
            return buffers;
        }

        internal void ReturnChunkJobBuffers(ChunkJobBuffers buffers) => freeChunkBuffers.Push(buffers);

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
            if (freeChunkBuffers != null)
            {
                while (freeChunkBuffers.TryPop(out var buffers)) buffers.Dispose();
                freeChunkBuffers = null;
            }
            foreach (var stage in stages) stage.Clear();
            capabilitySystems.Clear();
            byType.Clear();
            stateIds.Clear();
        }
    }
}
