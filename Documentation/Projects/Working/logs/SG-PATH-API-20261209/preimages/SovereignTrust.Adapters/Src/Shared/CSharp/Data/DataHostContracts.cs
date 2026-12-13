using System;
using System.Data.Common;
using System.Net.Http;
using SignalGraph;

namespace SovereignTrust.Adapters.Data;
// Trusted host dependencies, never selected from application configuration.
public delegate Signal DataBearerResolver(object plan, string audience);
public delegate Signal MappedDataInvocation(string adapter, string activity, Signal conduction, object plan, Signal item);
