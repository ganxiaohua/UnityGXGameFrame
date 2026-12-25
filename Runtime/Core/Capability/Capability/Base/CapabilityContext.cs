using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    /// <summary>
    /// 当前能力回调的实体访问入口。组件移除或实体销毁后，先前取得的引用失效。
    /// </summary>
    public readonly ref struct CapabilityContext
    {
        internal readonly World.StorageChunk Chunk;
        private readonly EffEntity owner;

        public EffEntity Owner => owner;

        internal CapabilityContext(World.StorageChunk chunk, EffEntity owner)
        {
            Chunk = chunk;
            this.owner = owner;
        }

        // 创建时已知所属块和行。回调可销毁实体并立即复用该行，必须用原来的代次校验。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsCurrent(int row) => Chunk != null && Chunk.GenerationAt(row) == owner.Generation;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe ref T GetComp<T>() where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            if (!IsCurrent(row)) throw World.MissingEntity(owner);
            T* ptr = Chunk.Find<T>(row);
            if (ptr == null) throw World.MissingComponent(owner, typeof(T));
            return ref *ptr;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasComp<T>() where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            return IsCurrent(row) && Chunk.Has(ComponentsID<T>.TID, row);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe bool TryGetComp<T>(out T value) where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            T* ptr = IsCurrent(row) ? Chunk.Find<T>(row) : null;
            value = ptr == null ? default : *ptr;
            return ptr != null;
        }

        /// <summary>覆盖已存在的整个值组件。持有外部资源的组件应使用专用接口管理资源。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetComp<T>(in T value) where T : unmanaged, EffComponent => GetComp<T>() = value;

        /// <summary>添加组件并返回当前行的引用。重复添加或布局未声明时抛出异常。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe ref T AddComp<T>() where T : unmanaged, EffComponent
        {
            if (!IsCurrent(owner.RowIndex)) throw World.MissingEntity(owner);
            return ref *Chunk.Layout.OwnerWorld.AddComp<T>(Chunk, owner);
        }

        /// <summary>已存在时直接返回引用，只有缺失时才添加并更新分组。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe ref T GetOrAddComp<T>() where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            if (!IsCurrent(row)) throw World.MissingEntity(owner);
            T* ptr = Chunk.Find<T>(row);
            if (ptr == null) ptr = Chunk.Layout.OwnerWorld.AddComp<T>(Chunk, owner);
            return ref *ptr;
        }

        /// <summary>添加或覆盖整个值组件。持有外部资源的组件应使用专用接口管理资源。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddOrSetComp<T>(in T value) where T : unmanaged, EffComponent => GetOrAddComp<T>() = value;

        /// <summary>移除并释放组件。实体失效或组件不存在时返回 false。</summary>
        public bool RemoveComp<T>() where T : unmanaged, EffComponent =>
            IsCurrent(owner.RowIndex) && Chunk.Layout.OwnerWorld.RemoveComp(Chunk, owner, ComponentsID<T>.TID);

        /// <summary>按当前组件状态重新匹配该实体的相关分组。</summary>
        public void Reactive<T>() where T : unmanaged, EffComponent
        {
            if (!IsCurrent(owner.RowIndex)) throw World.MissingEntity(owner);
            Chunk.Layout.OwnerWorld.Reactive(Chunk, owner, ComponentsID<T>.TID);
        }
    }
}
