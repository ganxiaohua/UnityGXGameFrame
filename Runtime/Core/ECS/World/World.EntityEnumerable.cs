using System.Collections;
using System.Collections.Generic;

namespace GameFrame.Runtime
{
    public partial class World
    {
        public readonly struct EntityEnumerable
        {
            private readonly World world;
            private readonly int version;

            internal EntityEnumerable(World world)
            {
                this.world = world;
                version = world.Versions;
            }

            public Enumerator GetEnumerator() => new Enumerator(world, version);

            public struct Enumerator : IEnumerator<EffEntity>
            {
                private readonly World world;
                private readonly int version;
                private readonly ulong cutoff;
                private int layoutIndex;
                private int chunkPosition;
                private int chunkIndex;
                private ulong rows;

                internal Enumerator(World world, int version) : this()
                {
                    this.world = world;
                    this.version = version;
                    cutoff = LastEntityGeneration;
                    layoutIndex = world.layouts.Count;
                }

                public EffEntity Current { get; private set; }
                object IEnumerator.Current => Current;

                public bool MoveNext()
                {
                    if (world.Versions != version) return false;
                    while (rows != 0 || MoveToNextChunk())
                    {
                        // 回调可能销毁或复用待访问的行，也可能让块数组扩容。
                        var entity = world.GetChunk(chunkIndex).Rows.GetEntity(PopLastRow(ref rows));
                        if (!entity.IsValid || entity.Generation > cutoff) continue;
                        Current = entity;
                        return true;
                    }
                    return false;
                }

                private bool MoveToNextChunk()
                {
                    while (rows == 0)
                    {
                        while (chunkPosition == 0)
                        {
                            if (layoutIndex == 0) return false;
                            var layout = world.layouts[--layoutIndex];
                            if (layout.LiveCount != 0) chunkPosition = layout.ChunkCount;
                        }
                        chunkIndex = world.layouts[layoutIndex].ChunkIndexAt(--chunkPosition);
                        rows = world.GetChunk(chunkIndex).AllocatedMask;
                    }
                    return true;
                }

                public void Dispose() { }
                void IEnumerator.Reset() => this = new Enumerator(world, version);
            }
        }
    }
}
