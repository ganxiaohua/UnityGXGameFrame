namespace GameFrame.Runtime
{
#if UNITY_EDITOR
    /// <summary>标记仅在编辑器中编译的事件接收类。</summary>
    [System.AttributeUsage(System.AttributeTargets.Class, Inherited = false)]
    public sealed class EditorOnlyEventReceiverAttribute : System.Attribute { }
#endif

    public interface IEvent
    {
        
    }
}
