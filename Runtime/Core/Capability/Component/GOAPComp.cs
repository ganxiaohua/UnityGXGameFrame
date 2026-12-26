namespace GameFrame.Runtime.Components
{
    public struct GOAPComp : EffComponent
    {
        private GOAPAgent.Handle handle;

        public void Init(GOAPAgent data)
        {
            if (ReferenceEquals(GetData(), data)) return;
            var old = handle;
            handle = data == null ? default : new GOAPAgent.Handle(data);
            old.Dispose();
        }

        public GOAPAgent GetData() => handle.GetData();

        public static GOAPAgent Create()
        {
            var agent = ReferencePool.Acquire<GOAPAgent>();
            agent.Init();
            return agent;
        }

        public void Dispose()
        {
            var old = handle;
            handle = default;
            old.Dispose();
        }
    }
}
