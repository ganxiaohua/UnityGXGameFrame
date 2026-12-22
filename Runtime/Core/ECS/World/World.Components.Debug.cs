#if UNITY_EDITOR
namespace GameFrame.Runtime
{
    public partial class World
    {
        public unsafe void OutputSize()
        {
            long totalData = 0;
            long totalIndex = 0;
            foreach (var layout in layouts)
            {
                int count = layout.Chunks.Count;
                long bytes = count * layout.ChunkBytes;
                int expansions = count - layout.InitialChunkCount;
                long indexBytes = sizeof(ComponentColumn) * (long)layout.IdLimit * count;
                totalData += bytes;
                totalIndex += indexBytes;
                Debugger.Log($"{layout.Type.Name}: {layout.LiveCount}/{count * layout.ChunkCapacity} rows, " +
                             $"{count} chunks, {layout.ColumnCount} columns, {bytes:N0} native bytes, " +
                             $"{indexBytes:N0} column index bytes, {expansions} expansions");
            }
            Debugger.Log($"All component columns: {totalData:N0} native bytes, {totalIndex:N0} column index bytes");
        }
    }
}
#endif
