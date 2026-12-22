#if UNITY_EDITOR
namespace GameFrame.Runtime
{
    public partial struct CapabilityComponent
    {
        private int dicIndex;

        private bool CanBlock(int index, CapabilitySystem instigator)
        {
            if (instigator == null)
                return true;
            if (dicIndex == 0)
                dicIndex = DicDatas<(CapabilitySystem, int), byte>.Instance.AddArrayDatas(0) + 1;
            var sources = DicDatas<(CapabilitySystem, int), byte>.Instance.GetArrayDatas(dicIndex - 1);
            if (sources.TryAdd((instigator, index), 0))
                return true;

            Debugger.LogError($"{instigator.GetType().Name} already blocked tag {index}");
            return false;
        }

        private bool CanUnBlock(int index, CapabilitySystem instigator)
        {
            if (instigator == null)
                return true;
            if (dicIndex != 0 && DicDatas<(CapabilitySystem, int), byte>.Instance
                .GetArrayDatas(dicIndex - 1).Remove((instigator, index)))
                return true;

            Debugger.LogError($"{instigator.GetType().Name} did not block tag {index}");
            return false;
        }

        private void DisposeDebug()
        {
            if (dicIndex == 0) return;
            DicDatas<(CapabilitySystem, int), byte>.Instance.RemoveDatas(dicIndex - 1);
            dicIndex = 0;
        }
    }
}
#endif
