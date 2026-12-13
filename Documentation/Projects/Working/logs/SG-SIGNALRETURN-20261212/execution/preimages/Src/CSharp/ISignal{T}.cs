namespace SignalGraph
{
    public interface ISignal<T> : ISignal
    {
        new T Result { get; set; }
    }
}
