using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Xml;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

public class NativeValueDataTests
{
    [Fact]
    public void JsonClonesOrdinaryShapesAndRejectsLiveGraphs()
    {
        var source = ValueData.Dictionary("Name", "one", "Array", new object[] { false, 0, null! });
        var clone = Assert.IsType<OrderedDictionary>(ValueData.Clone(source));
        Assert.NotSame(source, clone);
        Assert.Equal("one", clone["name"]);
        Assert.Equal(new object?[] { false, 0L, null }, Assert.IsType<object[]>(clone["Array"]));
        Assert.Null(ValueData.Clone(null!));
        Assert.Equal("text", ValueData.Clone("text"));
        Assert.Equal(3L, ValueData.Clone(3));
        Assert.Empty(Assert.IsType<object[]>(ValueData.Clone(Array.Empty<object>())));
        Assert.Throws<ArgumentException>(() => ValueData.Clone(Signal.Start("live")));
        Assert.Throws<ArgumentException>(() => ValueData.Clone(new Graph()));
        Assert.Throws<ArgumentException>(() => ValueData.Clone(ValueData.Dictionary("nested", Signal.Start("live"))));
    }

    [Fact]
    public void MembersItemsAndJsonTokensKeepDataBoundaries()
    {
        var dictionary = ValueData.Dictionary("One", 1, "Two", null!);
        Assert.Equal(new[] { "One", "Two" }, ValueData.Members(dictionary).Select(p => p.Key));
        Assert.Same(dictionary, Assert.Single(ValueData.Items(dictionary)));
        Assert.Equal("text", Assert.Single(ValueData.Items("text")));
        Assert.Empty(ValueData.Items(null!));
        Assert.Equal(new object[] { 1, 2 }, ValueData.Items(new ArrayList { 1, 2 }));
        Assert.Empty(ValueData.Members(new { Name = "not a dictionary" }));
        Assert.Null(ValueData.FromToken(JValue.CreateNull()));
        var xml = new XmlDocument(); xml.LoadXml("<root>value</root>");
        Assert.Equal(xml.OuterXml, ValueData.JsonValue(xml));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(0, false)]
    [InlineData("", false)]
    [InlineData("false", true)]
    [InlineData(2, true)]
    public void TruthPreservesExistingScalarRules(object? value, bool expected) => Assert.Equal(expected, ValueData.Truth(value!));

    [Fact]
    public void ArrayTruthAndInvariantTextArePreserved()
    {
        Assert.False(ValueData.Truth(Array.Empty<object>()));
        Assert.False(ValueData.Truth(new object[] { 0 }));
        Assert.True(ValueData.Truth(new object[] { 0, 0 }));
        var prior = CultureInfo.CurrentCulture;
        try { CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR"); Assert.Equal("1.5", ValueData.Text(1.5m)); }
        finally { CultureInfo.CurrentCulture = prior; }
        Assert.Equal("fallback", ValueData.Text(SignalPath.Resolve(source: ValueData.Dictionary("Null", null!), path: "Null").GetValueOrThrow() ?? "fallback"));
    }
}
