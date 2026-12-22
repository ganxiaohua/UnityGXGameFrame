using System.Runtime.InteropServices;

namespace GameFrame.Runtime
{
    [StructLayout(LayoutKind.Auto)]
    public partial struct CapabilityComponent : EffComponent
    {
        private int arrayIndex;
        private int tagCount;

        public void Init(int maxCount) => tagCount = maxCount;

        public void Block(int index, CapabilitySystem instigator)
        {
            // Most entities never block a tag. Allocate counters only for those that do.
            if (arrayIndex == 0)
                arrayIndex = ArrayDatas<int>.Instance.AddArrayDatas(tagCount) + 1;
#if UNITY_EDITOR
            if (!CanBlock(index, instigator))
                return;
#endif
            var tags = ArrayDatas<int>.Instance.GetArrayDatas(arrayIndex - 1);
            tags[index]++;
        }

        public void UnBlock(int index, CapabilitySystem instigator)
        {
#if UNITY_EDITOR
            if (!CanUnBlock(index, instigator))
                return;
#endif
            if (arrayIndex == 0) return;
            var tags = ArrayDatas<int>.Instance.GetArrayDatas(arrayIndex - 1);
            if (tags[index] > 0)
                tags[index]--;
        }

        public bool IsBlock(int[] indices)
        {
            if (arrayIndex == 0 || indices == null || indices.Length == 0)
                return false;

            var tags = ArrayDatas<int>.Instance.GetArrayDatas(arrayIndex - 1);
            foreach (var index in indices)
            {
                if (tags[index] > 0)
                    return true;
            }

            return false;
        }

        public void Dispose()
        {
            if (arrayIndex == 0) return;
            ArrayDatas<int>.Instance.RemoveDatas(arrayIndex - 1);
            arrayIndex = 0;
#if UNITY_EDITOR
            DisposeDebug();
#endif
        }
    }
}
