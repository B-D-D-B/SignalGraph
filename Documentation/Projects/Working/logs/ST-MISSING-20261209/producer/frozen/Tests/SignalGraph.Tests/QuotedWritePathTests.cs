using System.Collections;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

public class QuotedWritePathTests
{
    static JObject Fixture => JObject.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "fixtures", "quoted-write-paths.json")));

    [Fact]
    public void SharedPowerShellCasesWriteLiteralKeysAndReadBack()
    {
        foreach (var item in Fixture["cases"]!)
        {
            var root = ValueData.NewDictionary();
            var value = ((JValue)item["value"]!).Value;
            var path = (string)item["path"]!;
            Assert.True(Mutations.AddPathToDictionary(root, path, value).Success(), path);
            object? current = root;
            foreach (var key in item["keys"]!.Values<string>())
            {
                var dictionary = Assert.IsAssignableFrom<IDictionary>(current);
                Assert.Single(dictionary);
                Assert.True(dictionary.Contains(key!), path);
                current = dictionary[key!];
            }
            Assert.Equal(value, current);
            // C# also supports literals beyond the current PS resolver grammar.
            var read = SignalPath.Resolve(source: root, path: path, defaultValue: PathDefault.Supplied(null), missingSeverity: SignalLevel.Critical).Signal;
            Assert.True(read.Success(), path);
            Assert.Equal(value, read.Result);
        }
    }

    [Fact]
    public void InvalidPathsCannotCreateContainers()
    {
        foreach (var path in Fixture["invalid"]!.Values<string>())
        {
            var root = ValueData.NewDictionary();
            Assert.True(Mutations.AddPathToDictionary(root, path!, 1).Failure(), path);
            Assert.Empty(root);
            var signal = Signal.Start("invalid");
            Assert.True(Mutations.AddPathToDictionary(signal, "*.#." + path, 1).Failure(), path);
            Assert.Null(signal.Pointer);
        }
    }

    public class Host
    {
        public object? Data { get; set; }
    }

    [Fact]
    public void QuotedParentsWorkAcrossHostsAndAppendPreservesIdentity()
    {
        var value = new object();
        var host = new Host();
        Assert.True(Mutations.AddPathToDictionary(host, "Data.\"A.B\"", value).Success());
        Assert.Same(value, ((IDictionary)host.Data!)["A.B"]);
        var signal = Signal.Start("graph");
        Assert.True(Mutations.AddPathToDictionary(signal, "*.#.\"A.B\".@.\"C.D\"", value).Success());
        var graph = Assert.IsType<Graph>(signal.Pointer);
        Assert.Same(value, ((IDictionary)graph.Grid["A.B"].Result)["C.D"]);
        foreach (var key in new[] { "Result", "@", "plain" })
        {
            Assert.True(Mutations.AddPathToDictionary(signal, "*.#.\"" + key + "\"", value).Success());
            Assert.Same(value, graph.Grid[key].Result);
        }
        var dict = ValueData.NewDictionary();
        var original = ValueData.NewDictionary();
        original["old"] = 1;
        dict["A.B"] = original;
        Assert.True(Mutations.AddPathToDictionary(dict, "\"A.B\"", new { New = 2 }, "Append").Success());
        Assert.Same(original, dict["A.B"]);
        Assert.Equal(1, original["old"]);
        Assert.Equal(2, original["New"]);
    }
}
