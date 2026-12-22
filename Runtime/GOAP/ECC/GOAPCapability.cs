namespace GameFrame.Runtime.Components
{
    public class GOAPCapability : CapabilitySystem<GOAPCapabilityStateComp>
    {
        protected override bool ShouldActivate(EffEntity subject, ref GOAPCapabilityStateComp state)
        {
            return true;
        }

        protected override bool ShouldDeactivate(EffEntity subject, ref GOAPCapabilityStateComp state)
        {
            return true;
        }
    }
}
