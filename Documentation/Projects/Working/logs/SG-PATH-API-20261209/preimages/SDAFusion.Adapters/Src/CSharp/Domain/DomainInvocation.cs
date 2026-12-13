using System;
using SignalGraph;

namespace SDAFusion.Adapters.Domain;
public delegate Signal SdaCondenserInvocation(string slot, string activity, Signal conduction, object plan, Signal item);
public delegate Signal SdaMappedInvocation(string adapter, string activity, Signal conduction, object plan, Signal item);
