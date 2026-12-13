using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using SignalGraph;
using SovereignTrust.Adapters.Intelligence;
using SovereignTrust.Adapters.Transport;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;
namespace IntelligenceFixtures;
public sealed class RecordedHttp:IIntelligenceHttpTransport {public readonly List<IntelligenceHttpRequest> Requests=new();public int Status=200;public object Reply="{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"output_text\",\"text\":\"fixture answer\"}]}]}";public bool Throw;public IntelligenceHttpResponse Send(IntelligenceHttpRequest r,CancellationToken token){Requests.Add(r);if(Throw)throw new IOException("synthetic-private-marker");return new(){StatusCode=Status,Content=Reply};}}
public sealed class FixtureContext {
 public object Native,Owner;public Func<object,Signal> Construct;public Func<string,string,Signal,object,Signal,Signal> Invoke;public readonly RecordedHttp Http=new();public readonly List<object> Calls=new();public object Reply=Cases.D("data",new[]{Cases.D("b64_json","synthetic")});public bool Fail,NoResult,Null;public Func<string,string,Signal,object,Signal,Signal> MappedOverride,FormatOverride;
 public Signal Mapped(string adapter,string activity,Signal conduction,object plan,Signal item){Calls.Add(new{Adapter=adapter,Activity=activity,Plan=plan,SameConduction=ReferenceEquals(conduction,Cases.Conduction),SameItem=ReferenceEquals(item,Cases.Item)});if(MappedOverride!=null)return MappedOverride(adapter,activity,conduction,plan,item);if(Null)return null;var s=Signal.Start("FixtureMapped",conduction);if(Fail)s.LogMessage("Critical","controlled mapped failure");else if(!NoResult)s.SetResult(Reply);return s;}
 public Signal Format(string slot,string activity,Signal conduction,object plan,Signal item){Calls.Add(new{Slot=slot,Activity=activity,SameConduction=ReferenceEquals(conduction,Cases.Conduction),SameGraph=ReferenceEquals(item.GetPointer(),Cases.Item.GetPointer()),JacketIsSignal=item.GetJacket() is Signal});if(FormatOverride!=null)return FormatOverride(slot,activity,conduction,plan,item);var s=Signal.Start("FixtureFormat",item);s.SetResult(Reply);return s;}
 public static FixtureContext Create(string provider){var c=new FixtureContext();if(provider=="OpenAI"){var a=new OpenAIAdapter(c.Mapped,c.Format,c.Http);c.Native=a;c.Construct=a.Construct;c.Invoke=a.Invoke;}else if(provider=="AzureFoundry"){var a=new AzureFoundryAdapter(c.Mapped,c.Format);c.Native=a;c.Construct=a.Construct;c.Invoke=a.Invoke;}else{var a=new CodexCLIAdapter(c.Format);c.Native=a;c.Construct=a.Construct;c.Invoke=a.Invoke;}c.Owner=c.Native;return c;}
}