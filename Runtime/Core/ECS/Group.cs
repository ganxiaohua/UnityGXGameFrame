namespace GameFrame.Runtime
{
    public sealed class Group
    {
        public IndexHashSet<EffEntity> EntitiesMap { get; }

        internal Group(int capacity)
        {
            EntitiesMap = new(capacity);
        }
    }
}
