using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
#if UNITY_EDITOR
using Unity.Profiling;
#endif

namespace GameFrame.Runtime
{
    /// <summary>
    /// 主线程按原顺序处理激活和停用，再按块计算相互独立的行。
    /// 下一系统执行前完成所有写入。组件增删等结构变化交给后续系统。
    /// </summary>
    public abstract class ChunkCapabilitySystem<TState, TJob> : MaskedCapabilitySystem<TState>
        where TState : unmanaged, ICapabilityState
        where TJob : unmanaged, IParallelCapabilityJob<TState>
    {
#if UNITY_EDITOR
        private static readonly ProfilerMarker CollectMarker = new("ChunkCapability.Collect");
        private static readonly ProfilerMarker ScheduleMarker = new("ChunkCapability.Schedule");
        private static readonly ProfilerMarker CompleteMarker = new("ChunkCapability.Complete");
#endif
        private static readonly bool EmptyState = typeof(IEmptyCapabilityState).IsAssignableFrom(typeof(TState));

        private int[] columns;
        private ulong bindingId;
        private TJob jobTemplate;
        private ChunkJobBuffers buffers;
        private int collectingIndex;
        private ulong collectingMask;
        private bool running;

        /// <summary>并行所需的最少有效块数。两个阈值都满足时才提交并行任务。</summary>
        protected virtual int ParallelThreshold => 64;

        /// <summary>仅统计筛选后会实际参与计算的行，避免为大量稀疏块启动工作线程。</summary>
        protected virtual int ParallelEntityThreshold => 4096;

        /// <summary>每个系统注册时调用一次。声明固定的组件访问和 Job 初始参数。</summary>
        protected abstract TJob CreateJob(ref ChunkAccess access);

        /// <summary>主线程收集到候选行后，更新本轮副本的动态参数。组件句柄保持不变。</summary>
        protected virtual void PrepareJob(ref TJob job) { }

        internal sealed override void Initialize(ECCWorld world, int id)
        {
            base.Initialize(world, id);
            var declared = new List<int>();
            var access = new ChunkAccess(declared);
            bindingId = access.BindingId;
            jobTemplate = CreateJob(ref access);
            columns = declared.ToArray();
        }

        internal sealed override void Run(float delta, float real)
        {
            if (running) throw new InvalidOperationException("Cannot re-enter a running chunk capability.");
            running = true;
            try
            {
                ulong cutoff = GameFrame.Runtime.World.LastEntityGeneration;
                TJob job;
                int count;
                bool parallel;
#if UNITY_EDITOR
                using (CollectMarker.Auto())
#endif
                {
                    collectingMask = 0;
                    base.Run(delta, real);
                    FlushChunk();
                    if (buffers == null) return;

                    // 仅复用固定声明，动态参数和借用的块地址只写入当轮副本。
                    job = jobTemplate;
                    PrepareJob(ref job);
                    // 可重写的配置在最终校验前读取，避免回调使已筛选的行失效。
                    int minChunks = ParallelThreshold;
                    int minEntities = ParallelEntityThreshold;
                    int entities = FilterChunks(cutoff);
                    if (entities == 0) return;
                    var chunks = buffers.Chunks.AsArray();
                    count = chunks.Length;
                    parallel = count >= minChunks && entities >= minEntities;
                    job.Batch = new ChunkJobBatch<TState>(chunks, EmptyState ? -1 : StateComponentId, bindingId, delta, real);
                }

                if (!parallel)
                {
#if UNITY_EDITOR
                    using var sync = CompleteMarker.Auto();
#endif
                    job.Run(count);
                }
                else
                {
                    JobHandle handle;
#if UNITY_EDITOR
                    using (ScheduleMarker.Auto())
#endif
                        handle = job.ScheduleParallel(count, 1, default);
#if UNITY_EDITOR
                    using (CompleteMarker.Auto())
#endif
                        handle.Complete();
                }
            }
            finally
            {
                if (buffers != null)
                {
                    World.ReturnChunkJobBuffers(buffers);
                    buffers = null;
                }
                running = false;
            }
        }

        // 复用基类对 Tags、发布状态、激活掩码以及回调中组件变化的处理。
        protected sealed override void TickActive(in CapabilityContext context, ref TState state,
            float deltaTime, float realElapseSeconds)
        {
            int index = context.Owner.ChunkIndex;
            if (collectingIndex != index)
            {
                FlushChunk();
                collectingIndex = index;
            }
            collectingMask |= context.RowBit;
        }

        private void FlushChunk()
        {
            if (collectingMask == 0) return;
            buffers ??= World.RentChunkJobBuffers();
            buffers.Chunks.Add(new ChunkJobData
            {
                Index = collectingIndex,
                Rows = World.GetChunk(collectingIndex).Rows,
                TickMask = collectingMask
            });
            collectingMask = 0;
        }

        // 后续行的激活回调可能销毁早先的实体，或移除它的输入列。调度前统一复核。
        private int FilterChunks(ulong cutoff)
        {
            ref var chunks = ref buffers.Chunks;
            int count = 0;
            int entities = 0;
            bool created = cutoff != GameFrame.Runtime.World.LastEntityGeneration;
            for (int i = 0; i < chunks.Length; i++)
            {
                var data = chunks[i];
                ref var chunk = ref World.GetChunk(data.Index);
                ulong mask = data.TickMask & chunk.ReadyMask & chunk.ActiveMask(ID);
                foreach (int column in columns) mask &= data.Rows.GetMask(column);
                if (created)
                {
                    ulong remaining = mask;
                    while (remaining != 0)
                    {
                        int row = GameFrame.Runtime.World.PopRow(ref remaining);
                        if (data.Rows.GetEntity(row).Generation > cutoff) mask &= ~(1UL << row);
                    }
                }
                if (mask == 0) continue;
                entities += new BitField64(mask).CountBits();
                data.TickMask = mask;
                chunks[count++] = data;
            }
            chunks.ResizeUninitialized(count);
            return entities;
        }

        public override void Dispose()
        {
            if (running) throw new InvalidOperationException("Cannot dispose a running chunk capability.");
            jobTemplate = default;
            columns = null;
            bindingId = 0;
            base.Dispose();
        }
    }
}
