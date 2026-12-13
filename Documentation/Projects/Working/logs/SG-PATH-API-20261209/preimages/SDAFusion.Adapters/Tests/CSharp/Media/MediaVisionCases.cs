using System;
using SignalGraph;
partial class Cases
{
    static void Vision(){foreach(var raw in new[]{"{\"Selected\":\"SQUIRREL\"}","{\"Selected\":\"CAT\"}","{\"selected\":\"SQUIRREL\"}","{\"Selected\":\"SQUIRREL\",\"Extra\":1}","bad"})Check("Vision."+raw,()=>{((Graph)Item.GetPointer()).RegisterResultAsSignal("VisionResponse_OpenAI",new{choices=new[]{new{message=new{content=raw}}}});var s=Call("Vision."+raw,"Vision",new{Producer="OpenAI",ResultKey="VisionResponse_OpenAI"});Need(!s.Failure()&&s.HasResult()&&(bool)Get(s.GetResult(),"TestResult")== (raw=="{\"Selected\":\"SQUIRREL\"}"),"Strict synthetic selection");});
        Check("Vision.DictionaryCarrier",()=>Failure(Call("Vision.DictionaryCarrier","Vision",D("Producer","OpenAI","ResultKey","VisionResponse_OpenAI"))));
        Check("Vision.MissingRaw",()=>{var old=Item;Item=Signal.Start("Missing");Item.CreateGraph();try{Failure(Call("Vision.MissingRaw","Vision",new{Producer="OpenAI",ResultKey="VisionResponse_OpenAI"}));}finally{Item=old;}});
    }
}
