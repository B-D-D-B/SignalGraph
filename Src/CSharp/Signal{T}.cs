//------------------------------------------------------------------------------
// <copyright file="Signal{T}.cs" company="BDDB LLC">
//     Copyright (c) Silicon Dream Artists. Current copyright holder: BDDB LLC.
// </copyright>
//------------------------------------------------------------------------------

namespace SignalGraph
{
    using System;
    using System.Runtime.Serialization;

    public class Signal<T> : Signal, ISignal<T>
    {
        public Signal()
        {
            try
            {
                this.Result = (T)Activator.CreateInstance(typeof(T));
            }
            catch
            {
                // Swallow creation error.
            }
        }

        public Signal(bool createDefaultResult = true, params Signal[] priorExecutionResults)
            : base(priorExecutionResults)
        {
            if (createDefaultResult)
            {
                this.Result = (T)Activator.CreateInstance(typeof(T));
            }
        }

        public Signal(T defaultResult, params Signal[] priorExecutionResults)
            : base(priorExecutionResults)
        {
            this.Result = defaultResult;
        }

        [DataMember]
        public new T Result
        {
            get => base.Result == null ? default(T) : (T)base.Result;
            set => base.Result = value;
        }

        protected override object NormalizeResult(object value)
        {
            if (value == null || value is T)
                return value;
            var token = value as Newtonsoft.Json.Linq.JToken
                ?? Newtonsoft.Json.Linq.JToken.FromObject(value);
            return token.ToObject<T>();
        }

        public bool HasValue => this.Result != null;
    }
}
