namespace GameFrame.Runtime.Components
{
    public class GOAPCapability : CapabilitySystem<GOAPCapabilityStateComp>
    {
        protected override bool ShouldActivate(in CapabilityContext context, ref GOAPCapabilityStateComp state)
        {
            return true;
        }

        protected override bool ShouldDeactivate(in CapabilityContext context, ref GOAPCapabilityStateComp state)
        {
            return true;
        }
    }
}
