namespace GameFrame.Runtime.Components
{
    public class GOAPCapability : MaskedCapabilitySystem<GOAPCapabilityStateComp>, ICapabilityBatch
    {
        private readonly GOAPPlanningBatch batch = new();

        public override CapabilitysUpdateMode UpdateMode { get; protected set; } = CapabilitysUpdateMode.FixedUpdate;

        bool ICapabilityBatch.HasPending => batch.HasPending;
        void ICapabilityBatch.BeginStep() => batch.BeginStep(World.Versions);
        void ICapabilityBatch.EndStep() => batch.EndStep();

        protected override ulong GetActivationMask(in CapabilityMask mask) => mask.Get<GOAPComp>();

        protected override bool ShouldActivate(in CapabilityContext context, ref GOAPCapabilityStateComp state)
        {
            return context.GetComp<GOAPComp>().GetData() != null;
        }

        protected override bool ShouldDeactivate(in CapabilityContext context, ref GOAPCapabilityStateComp state)
        {
            return !context.HasComp<GOAPComp>() || context.GetComp<GOAPComp>().GetData() == null;
        }

        protected override void TickActive(in CapabilityContext context, ref GOAPCapabilityStateComp state,
            float deltaTime, float realElapseSeconds)
        {
            context.GetComp<GOAPComp>().GetData().TickFixed(deltaTime, batch, context.Owner);
        }

        public override void Dispose()
        {
            batch.Dispose();
            base.Dispose();
        }
    }
}
