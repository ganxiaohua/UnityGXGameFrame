#if UNITY_EDITOR
namespace GameFrame.Runtime
{
    public partial class World
    {
        public unsafe void OutputSize()
        {
            long totalBytes = 0;
            long totalComponents = 0;
            long totalEntities = 0;
            long totalColumns = 0;
            long totalActive = 0;
            foreach (var layout in layouts)
            {
                int count = layout.ChunkCount;
                long bytes = count * layout.ChunkBytes;
                int expansions = count - layout.InitialChunkCount;
                // 分区包含尾部对齐填充，四项合计等于实际分配大小。
                long components = count * layout.EntitiesOffset;
                long entities = count * (layout.ColumnsOffset - layout.EntitiesOffset);
                long columns = count * (layout.ActiveOffset - layout.ColumnsOffset);
                long active = count * (layout.ChunkBytes - layout.ActiveOffset);
                totalBytes += bytes;
                totalComponents += components;
                totalEntities += entities;
                totalColumns += columns;
                totalActive += active;
                Debugger.Log($"{layout.Type.Name}: {layout.LiveCount}/{count * layout.ChunkCapacity} rows, " +
                             $"{count} chunks, {layout.ColumnCount} columns, {bytes:N0} native bytes, " +
                             $"components={components:N0}, entities={entities:N0}, column index={columns:N0}, " +
                             $"active masks={active:N0}, {expansions} expansions");
            }
            Debugger.Log($"All chunks: {totalBytes:N0} native bytes, components={totalComponents:N0}, " +
                         $"entities={totalEntities:N0}, column index={totalColumns:N0}, active masks={totalActive:N0}");
        }
    }
}
#endif
