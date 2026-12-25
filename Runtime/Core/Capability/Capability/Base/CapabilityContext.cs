using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    /// <summary>
    /// 当前能力回调的实体访问入口。组件移除或实体销毁后，先前取得的引用失效。
    /// </summary>
    public readonly ref struct CapabilityContext
    {
        private readonly World world;
        private readonly EffEntity owner;
        private readonly ChunkRows rows;

        public EffEntity Owner => owner;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal CapabilityContext(World world, in EffEntity owner, in ChunkRows rows)
        {
            this.world = world;
            this.owner = owner;
            this.rows = rows;
        }

        // 组件读写复用稳定的行、列数组。需要修改块元数据时再按索引获取当前引用。
        internal ref StorageChunk Chunk => ref world.GetChunk(owner.ChunkIndex);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsCurrent(int row) => world != null && rows.GenerationAt(row) == owner.Generation;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe ref T GetComp<T>() where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            if (!IsCurrent(row)) throw World.MissingEntity(owner);
            T* ptr = rows.Find<T>(row);
            if (ptr == null) throw World.MissingComponent(owner, typeof(T));
            return ref *ptr;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasComp<T>() where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            return IsCurrent(row) && rows.Has(ComponentsID<T>.TID, row);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe bool TryGetComp<T>(out T value) where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            T* ptr = IsCurrent(row) ? rows.Find<T>(row) : null;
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
            return ref *world.AddComp<T>(ref Chunk, owner);
        }

        /// <summary>已存在时直接返回引用，只有缺失时才添加并更新分组。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe ref T GetOrAddComp<T>() where T : unmanaged, EffComponent
        {
            int row = owner.RowIndex;
            if (!IsCurrent(row)) throw World.MissingEntity(owner);
            T* ptr = rows.Find<T>(row);
            if (ptr == null) ptr = world.AddComp<T>(ref Chunk, owner);
            return ref *ptr;
        }

        /// <summary>添加或覆盖整个值组件。持有外部资源的组件应使用专用接口管理资源。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddOrSetComp<T>(in T value) where T : unmanaged, EffComponent => GetOrAddComp<T>() = value;

        /// <summary>移除并释放组件。实体失效或组件不存在时返回 false。</summary>
        public bool RemoveComp<T>() where T : unmanaged, EffComponent =>
            IsCurrent(owner.RowIndex) && world.RemoveComp(ref Chunk, owner, ComponentsID<T>.TID);

        /// <summary>按当前组件状态重新匹配该实体的相关分组。</summary>
        public void Reactive<T>() where T : unmanaged, EffComponent
        {
            if (!IsCurrent(owner.RowIndex)) throw World.MissingEntity(owner);
            world.Reactive(in Chunk, owner, ComponentsID<T>.TID);
        }
    }
}
