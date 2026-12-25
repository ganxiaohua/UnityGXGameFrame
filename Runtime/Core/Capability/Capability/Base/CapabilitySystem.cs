using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    public interface ICapabilityState : EffComponent { }

    /// <summary>无实例字段的伴生状态。回调接收临时引用，组件列仍随布局保留。</summary>
    public interface IEmptyCapabilityState : ICapabilityState { }

    // One instance per world. Only per-world services and immutable metadata live here.
    public abstract class CapabilitySystem : ISystem
    {
        private protected readonly List<StorageLayout> layouts = new();
        protected ECCWorld World { get; private set; }
        public int ID { get; private set; }
        public abstract int StateComponentId { get; }
        public virtual CapabilitysUpdateMode UpdateMode { get; protected set; }
        public virtual int TickGroupOrder { get; protected set; }
        public virtual int[] Tags => Array.Empty<int>();
        internal bool HasEntities
        {
            get
            {
                foreach (var layout in layouts)
                    if (layout.ReadyCount > 0) return true;
                return false;
            }
        }

        internal void Initialize(ECCWorld world, int id)
        {
            World = world;
            ID = id;
        }

        internal void AddLayout(StorageLayout layout) => layouts.Add(layout);

        internal abstract void RegisterState(ECCWorld world);
        internal abstract void InitializeEntity(in CapabilityContext context);
        internal abstract void DestroyEntity(in CapabilityContext context);
        internal abstract void Run(float delta, float real);

        public virtual void Dispose()
        {
            World = null;
            layouts.Clear();
        }
    }

    public abstract class CapabilitySystem<TState> : CapabilitySystem where TState : unmanaged, ICapabilityState
    {
        private static readonly bool IsEmptyState = typeof(IEmptyCapabilityState).IsAssignableFrom(typeof(TState));

        public sealed override int StateComponentId => ComponentsID<TState>.TID;

        protected virtual void OnInitialize(in CapabilityContext context, ref TState state) { }
        protected virtual void OnDestroy(in CapabilityContext context, ref TState state) { }
        protected abstract bool ShouldActivate(in CapabilityContext context, ref TState state);
        protected abstract bool ShouldDeactivate(in CapabilityContext context, ref TState state);
        protected virtual void OnActivated(in CapabilityContext context, ref TState state) { }
        protected virtual void OnDeactivated(in CapabilityContext context, ref TState state) { }
        protected virtual void TickActive(in CapabilityContext context, ref TState state, float deltaTime, float realElapseSeconds) { }

        internal sealed override void RegisterState(ECCWorld world) => world.RegisterComp<TState>();

        internal sealed override void InitializeEntity(in CapabilityContext context)
        {
            TState empty = default;
            ref var state = ref (IsEmptyState ? ref empty : ref context.GetComp<TState>());
            OnInitialize(in context, ref state);
        }

        internal sealed override void DestroyEntity(in CapabilityContext context)
        {
            ref var chunk = ref context.Chunk;
            int row = context.Owner.RowIndex;
            ulong bit = context.RowBit;
            TState empty = default;
            ref var state = ref (IsEmptyState ? ref empty : ref chunk.Rows.GetState<TState>(StateComponentId, row));
            ref var active = ref chunk.ActiveMask(ID);
            if ((active & bit) != 0)
            {
                active &= ~bit;
                OnDeactivated(in context, ref state);
            }
            OnDestroy(in context, ref state);
        }

        internal sealed override void Run(float delta, float real)
        {
            // A callback can destroy another row and immediately reuse it in the same pass.
            ulong cutoff = GameFrame.Runtime.World.LastEntityGeneration;
            int cid = StateComponentId;
            bool isEmpty = IsEmptyState;
            TState empty = default;
            var tags = Tags;
            var world = World;
            foreach (var layout in layouts)
            {
                if (layout.ReadyCount == 0) continue;
                int count = layout.ChunkCount;
                for (int i = 0; i < count; i++)
                {
                    ref var chunk = ref world.GetChunk(layout.ChunkIndexAt(i));
                    ulong mask = chunk.ReadyMask;
                    if (mask == 0) continue;
                    // 回调可能扩容全局块数组，只保留块内稳定的地址和本轮掩码。
                    var rows = chunk.Rows;
                    ref var active = ref chunk.ActiveMask(ID);
                    while (mask != 0)
                    {
                        int row = GameFrame.Runtime.World.PopRow(ref mask);
                        ref readonly var entity = ref rows.GetEntity(row);
                        if (!entity.IsValid || entity.Generation > cutoff) continue;
                        if (tags.Length != 0 && rows.GetState<CapabilityComponent>(ComponentsID<CapabilityComponent>.TID, row).IsBlock(tags))
                            continue;
                        ref var state = ref (isEmpty ? ref empty : ref rows.GetState<TState>(cid, row));
                        var context = new CapabilityContext(world, in entity, in rows);
                        UpdateRow(in context, ref active, ref state, delta, real);
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void UpdateRow(in CapabilityContext context, ref ulong active,
            ref TState state, float delta, float real)
        {
            ulong bit = context.RowBit;
            if ((active & bit) == 0)
            {
                if (!ShouldActivate(in context, ref state) || !context.IsCurrent()) return;
                active |= bit;
                OnActivated(in context, ref state);
            }
            else if (ShouldDeactivate(in context, ref state))
            {
                if (!context.IsCurrent()) return;
                active &= ~bit;
                OnDeactivated(in context, ref state);
                return;
            }

            if (context.IsCurrent()) TickActive(in context, ref state, delta, real);
        }
    }
}
