using System.Collections;using SignalGraph;using SovereignTrust.Foundation.Classes.Conduction;
class Program {static int Main(){var c=new Conductor();c.InitializeMappedAdapters(_=>typeof(object),null,null);var s=c.Fab.Register(new Hashtable{{"VirtualPath","Adapters.Mapped.Storage.Fixture.Old"},{"FullType","Fixture"}},Signal.Start("Old"),true,false);return s.Failure()?1:0;}}
