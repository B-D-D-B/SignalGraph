using System.Collections;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

public class ReviewerDepthRepro
{
    static JObject ParseEnvelope(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 208 };
        return JObject.Load(reader);
    }

    static Signal Nested(int levels, bool arrays = false)
    {
        object value = "end";
        for (int i = 0; i < levels; i++)
        {
            if (arrays)
                value = new[] { value };
            else
            {
                var dictionary = ValueData.NewDictionary();
                dictionary["child"] = value;
                value = dictionary;
            }
        }
        var signal = Signal.Start("depth");
        signal.Result = value;
        return signal;
    }

    [Theory]
    [InlineData(24, false)]
    [InlineData(63, false)]
    [InlineData(63, true)]
    public void WithinDepthRoundTrip(int levels, bool arrays)
    {
        var json = Nested(levels, arrays).ToGraphJson();
        var round = Signal.FromJson(json);
        Assert.NotNull(round.Result);
        Assert.True(JToken.DeepEquals(ParseEnvelope(json), ParseEnvelope(round.ToGraphJson())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverSemanticDepthIsRejectedByWriterAndReader(bool arrays)
    {
        Assert.Throws<JsonSerializationException>(() => Nested(64, arrays).ToGraphJson());
        var envelope = ParseEnvelope(Nested(63, arrays).ToGraphJson());
        var signal = ((JArray)envelope["nodes"]!).OfType<JObject>().Single();
        var prior = signal["result"]!.DeepClone();
        signal["result"] = arrays
            ? new JObject { ["kind"] = "array", ["items"] = new JArray(prior) }
            : new JObject
            {
                ["kind"] = "dictionary",
                ["items"] = new JArray(new JArray("child", prior)),
            };
        Assert.Throws<JsonSerializationException>(() =>
            Signal.FromJson(envelope.ToString(Formatting.None))
        );
    }

    [Theory]
    [InlineData("items[Name='O''Brien']", "O'Brien")]
    [InlineData("items[Name=\"O\"\"Brien\"]", "O\"Brien")]
    [InlineData("items[Name~=i'o''b*']", "O'Brien")]
    public void EscapedFilter(string path, string name)
    {
        var root = ValueData.NewDictionary();
        var row = ValueData.NewDictionary();
        row["Name"] = name;
        root["items"] = new[] { row };
        var result = SignalPath.Resolve(source: root, path: path, missingSeverity: SignalLevel.Critical).Signal;
        Assert.False(result.Failure());
        Assert.Single(Assert.IsAssignableFrom<IList>(result.Result));
    }
}
