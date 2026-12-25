using System.Runtime.CompilerServices;

namespace GameFrame.Runtime
{
    internal unsafe struct ComponentColumn
    {
        internal byte* Data;
        internal ulong Mask;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T* At<T>(int row) where T : unmanaged, EffComponent => (T*)Data + row;
    }
}
