using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Jobs;

namespace GameFrame.Runtime
{
    /// <summary>
    /// 用具体的 [BurstCompile] 结构体实现。Batch 使用自动属性，IJobFor.Execute(int index) 原样转发索引。
    /// 单行 Execute 只更新当前实体的状态和已声明的可写组件。
    /// </summary>
    public interface IParallelCapabilityJob<TState> : IJobFor where TState : unmanaged, ICapabilityState
    {
        ChunkJobBatch<TState> Batch { get; set; }
        void Execute(in ParallelCapabilityContext context, ref TState state);
    }

    // 每个工作项独占一个块。地址指向块内独立分配的列，主线程在 Complete 前不执行世界回调。
    internal struct ChunkJobData
    {
        internal int Index;
        internal ChunkRows Rows;
        internal ulong TickMask;
    }

    /// <summary>每次 IJobFor 迭代处理一个块。框架负责初始化、调度和回收。</summary>
    public struct ChunkJobBatch<TState> where TState : unmanaged, ICapabilityState
    {
        // 不标记 ReadOnly。启用安全检查时，Unity 会在访问组件列之前检查并行迭代范围。
        private NativeArray<ChunkJobData> chunks;
        private int stateId;
        private ulong bindingId;
        private float delta;
        private float real;

        internal ChunkJobBatch(NativeArray<ChunkJobData> chunks, int stateId, ulong bindingId,
            float delta, float real)
        {
            this.chunks = chunks;
            this.stateId = stateId;
            this.bindingId = bindingId;
            this.delta = delta;
            this.real = real;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Execute<TJob>(int index, TJob job) where TJob : unmanaged, IParallelCapabilityJob<TState>
        {
            var chunk = chunks[index];
            ulong remaining = chunk.TickMask;
            TState empty = default;
            while (remaining != 0)
            {
                int row = new BitField64(remaining).CountTrailingZeros();
                remaining &= remaining - 1;
                var context = new ParallelCapabilityContext(in chunk.Rows, row, bindingId, delta, real);
                ref var state = ref (stateId < 0 ? ref empty : ref chunk.Rows.GetState<TState>(stateId, row));
                job.Execute(in context, ref state);
            }
        }
    }
}
