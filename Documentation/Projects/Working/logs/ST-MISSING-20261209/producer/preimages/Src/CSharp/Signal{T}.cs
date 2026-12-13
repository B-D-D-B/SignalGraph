namespace SignalGraph
{
    public class Signal<T> : Signal, ISignal<T>
    {
        public Signal() { }

        public Signal(T result)
        {
            Result = result;
        }

        public new T Result
        {
            get => base.Result == null ? default(T) : (T)base.Result;
            set => base.Result = value;
        }

        protected override object NormalizeResult(object value)
        {
            if (value == null || value is T)
                return value;
            return (
                value as Newtonsoft.Json.Linq.JToken
                ?? Newtonsoft.Json.Linq.JToken.FromObject(value)
            ).ToObject<T>();
        }
    }
}
