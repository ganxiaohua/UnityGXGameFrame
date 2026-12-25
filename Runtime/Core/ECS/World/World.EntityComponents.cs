using System;
using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    public unsafe partial class World
    {
        // 能力回调可能改变同一块后续行的激活条件。只跟踪组件启用位的变化。
        internal ulong ComponentMaskVersion { get; private set; }

        public bool HasComp<T>(EffEntity entity) where T : unmanaged, EffComponent => HasComp(entity, ComponentsID<T>.TID);

        public bool HasComp(EffEntity entity, int cid)
        {
            int index = FindChunkIndex(entity);
            return index >= 0 && GetChunk(index).Rows.Has(cid, entity.RowIndex);
        }

        public bool SupportsComponent<T>(EffEntity entity) where T : unmanaged, EffComponent =>
            SupportsComponent(entity, ComponentsID<T>.TID);

        public bool SupportsComponent(EffEntity entity, int cid)
        {
            int index = FindChunkIndex(entity);
            return index >= 0 && GetLayout(GetChunk(index).LayoutIndex).Contains(cid);
        }

        public bool HasComps(EffEntity entity, int[] cids)
        {
            int index = FindChunkIndex(entity);
            if (index < 0) return false;
            ref var chunk = ref GetChunk(index);
            foreach (int cid in cids) if (!chunk.Rows.Has(cid, entity.RowIndex)) return false;
            return true;
        }

        public bool HasAnyComp(EffEntity entity, int[] cids)
        {
            int index = FindChunkIndex(entity);
            if (index < 0) return false;
            ref var chunk = ref GetChunk(index);
            foreach (int cid in cids) if (chunk.Rows.Has(cid, entity.RowIndex)) return true;
            return false;
        }

        public bool TryGetComp<T>(EffEntity entity, out T value) where T : unmanaged, EffComponent
        {
            int index = FindChunkIndex(entity);
            T* ptr = index < 0 ? null : GetChunk(index).Rows.Find<T>(entity.RowIndex);
            value = ptr == null ? default : *ptr;
            return ptr != null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref T GetComp<T>(EffEntity entity) where T : unmanaged, EffComponent => ref *GetCompPtr<T>(entity);

        /// <summary>返回组件引用，仅在组件缺失时启用并更新分组。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref T GetOrAddComp<T>(EffEntity entity) where T : unmanaged, EffComponent
        {
            ref var chunk = ref RequireChunk(entity);
            T* ptr = chunk.Rows.Find<T>(entity.RowIndex);
            if (ptr == null) ptr = AddComp<T>(ref chunk, entity);
            return ref *ptr;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T* GetCompPtr<T>(EffEntity entity) where T : unmanaged, EffComponent
        {
            T* ptr = RequireChunk(entity).Rows.Find<T>(entity.RowIndex);
            if (ptr == null) throw MissingComponent(entity, typeof(T));
            return ptr;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static InvalidOperationException MissingComponent(EffEntity entity, Type type) =>
            new($"Entity {entity} does not have {type.FullName}.");

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddCompNoGet<T>(EffEntity entity) where T : unmanaged, EffComponent => AddComp<T>(entity);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T* AddComp<T>(EffEntity entity) where T : unmanaged, EffComponent =>
            AddComp<T>(ref RequireChunk(entity), entity);

        // World 和同步能力回调各自校验实体，在这里共用组件生命周期与分组维护。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T* AddComp<T>(ref StorageChunk chunk, EffEntity entity) where T : unmanaged, EffComponent
        {
            int cid = ComponentsID<T>.TID;
            if (componentDisposalDepth != 0)
                throw new InvalidOperationException("Components cannot be added from a component's Dispose callback.");
            T* ptr = chunk.Rows.Add<T>(entity.RowIndex, cid);
            if (ptr == null)
                throw new InvalidOperationException($"Layout {GetLayout(chunk.LayoutIndex).Type} does not include {typeof(T)}.");
            unchecked { ComponentMaskVersion++; }
            if (chunk.IsReady(entity.RowIndex)) UpdateGroups(cid, entity, in chunk.Rows);
            return ptr;
        }

        public bool RemoveComp<T>(EffEntity entity) where T : unmanaged, EffComponent => RemoveComp(entity, ComponentsID<T>.TID);

        public bool RemoveComp(EffEntity entity, int cid)
        {
            int index = FindChunkIndex(entity);
            return index >= 0 && RemoveComp(ref GetChunk(index), entity, cid);
        }

        internal bool RemoveComp(ref StorageChunk chunk, EffEntity entity, int cid)
        {
            if (!chunk.Rows.Has(cid, entity.RowIndex)) return false;
            if (componentInfo[cid].CapabilityState || (this is ECCWorld && cid == ComponentsID<CapabilityComponent>.TID))
                throw new InvalidOperationException("Capability state is fixed by the layout.");
            ReleaseEntityComp(ref chunk, entity.RowIndex, cid);
            if (chunk.IsReady(entity.RowIndex) && chunk.Rows.OwnsRow(entity)) UpdateGroups(cid, entity, in chunk.Rows);
            return true;
        }

        public void Reactive<T>(EffEntity entity) where T : unmanaged, EffComponent => Reactive(entity, ComponentsID<T>.TID);

        public void Reactive(EffEntity entity, int cid) => Reactive(RequireChunk(entity), entity, cid);

        internal void Reactive(in StorageChunk chunk, EffEntity entity, int cid)
        {
            if (!chunk.Rows.Has(cid, entity.RowIndex)) throw new InvalidOperationException($"Entity {entity} does not have component {cid}.");
            if (chunk.IsReady(entity.RowIndex)) UpdateGroups(cid, entity, in chunk.Rows);
        }

        private void ReleaseEntityComp(ref StorageChunk chunk, int row, int cid)
        {
            // Clear membership first so recursive disposal cannot release the same component twice.
            int size = componentInfo[cid].Stride;
            var ptr = chunk.Rows.Remove(row, cid, size);
            unchecked { ComponentMaskVersion++; }
            componentDisposalDepth++;
            try { ComponentDisposeAction.ComponentDisposeActions[cid](ptr); }
            finally
            {
                Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemClear(ptr, size);
                componentDisposalDepth--;
            }
        }
    }
}
