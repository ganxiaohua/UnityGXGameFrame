namespace GameFrame.Runtime
{
    public abstract partial class ECCWorldUnityEcs : ECCWorld, IFixedUpdateForEndEcsSystem
    {
        public bool HasFixedUpdateForEndEcsCapabilities => HasReadyEntities(CapabilitysUpdateMode.FixedUpdateForEndEcs);

        public virtual void OnFixedUpdateForEndEcs(float elapseSeconds, float realElapseSeconds)
        {
            // The fixed step already advanced and scaled time before the Unity ECS bridge.
            RunCapabilities(CapabilitysUpdateMode.FixedUpdateForEndEcs, FixedDeltaTime, realElapseSeconds);
        }
    }
}
