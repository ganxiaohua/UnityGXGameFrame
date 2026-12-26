using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    /// <summary>当前系统实例的只读句柄。所有声明的列都必须在当前行启用。</summary>
    public readonly struct ChunkRead<T> where T : unmanaged, EffComponent
    {
        internal readonly int Id;
        internal readonly ulong BindingId;
        internal ChunkRead(int id, ulong bindingId) { Id = id; BindingId = bindingId; }
    }

    /// <summary>限当前行的读写句柄，只能访问没有共享资源的值组件。</summary>
    public readonly struct ChunkWrite<T> where T : unmanaged, EffComponent
    {
        internal readonly int Id;
        internal readonly ulong BindingId;
        internal ChunkWrite(int id, ulong bindingId) { Id = id; BindingId = bindingId; }
    }

    /// <summary>在主线程注册时解析组件 ID。句柄可以跨帧复用，仅属于声明它的系统实例。</summary>
    public readonly ref struct ChunkAccess
    {
        // 不同世界中的系统 ID 可以相同，所有系统类型共享这个注册序号。
        private static ulong nextBindingId;
        private readonly List<int> columns;
        internal readonly ulong BindingId;

        internal ChunkAccess(List<int> columns)
        {
            this.columns = columns;
            BindingId = checked(++nextBindingId);
        }

        public ChunkRead<T> Read<T>() where T : unmanaged, EffComponent => new(Declare<T>(), BindingId);
        public ChunkWrite<T> Write<T>() where T : unmanaged, EffComponent => new(Declare<T>(), BindingId);

        private int Declare<T>() where T : unmanaged, EffComponent
        {
            if (typeof(ICapabilityState).IsAssignableFrom(typeof(T)) || typeof(T) == typeof(CapabilityComponent))
                throw new InvalidOperationException("Access only ordinary data components. Use the state argument for capability state.");
            int id = ComponentsID<T>.TID;
            if (columns.Contains(id))
                throw new InvalidOperationException($"Declare {typeof(T).Name} once. A write handle also permits reads.");
            columns.Add(id);
            return id;
        }
    }

    /// <summary>并行计算期间借用的单行视图。只能访问当前系统声明的列，不能修改组件结构。</summary>
    public readonly ref struct ParallelCapabilityContext
    {
        private readonly ChunkRows rows;
        private readonly int row;
        private readonly ulong bindingId;
        public EffEntity Owner => rows.GetEntity(row);
        public float DeltaTime { get; }
        public float RealElapseSeconds { get; }

        internal ParallelCapabilityContext(in ChunkRows rows, int row, ulong bindingId, float delta, float real)
        {
            this.rows = rows;
            this.row = row;
            this.bindingId = bindingId;
            DeltaTime = delta;
            RealElapseSeconds = real;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref readonly T Read<T>(ChunkRead<T> handle) where T : unmanaged, EffComponent
        {
            CheckBinding(handle.BindingId);
            return ref rows.GetState<T>(handle.Id, row);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref T Write<T>(ChunkWrite<T> handle) where T : unmanaged, EffComponent
        {
            CheckBinding(handle.BindingId);
            return ref rows.GetState<T>(handle.Id, row);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CheckBinding(ulong handleBindingId)
        {
            if (handleBindingId == 0 || handleBindingId != bindingId)
                throw new InvalidOperationException("Chunk component handle does not belong to this capability instance.");
        }
    }
}
