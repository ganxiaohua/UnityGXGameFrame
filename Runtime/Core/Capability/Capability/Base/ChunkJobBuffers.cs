using System;
using Unity.Collections;

namespace GameFrame.Runtime
{
    /// <summary>由 ECCWorld 持有，供不同类型的 Chunk 系统串行复用。</summary>
    internal sealed class ChunkJobBuffers : IDisposable
    {
        internal NativeList<ChunkJobData> Chunks = new(4, Allocator.Persistent);

        public void Dispose() => Chunks.Dispose();
    }
}
