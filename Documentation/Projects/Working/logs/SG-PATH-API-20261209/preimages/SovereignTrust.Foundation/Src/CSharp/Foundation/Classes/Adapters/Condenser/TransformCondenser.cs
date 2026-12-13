using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Utilities.Adapters.Token;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class TransformCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("TransformCondenser.Control");

    public TransformCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    sealed class OrdinaryObject : System.Collections.Specialized.OrderedDictionary
    {
        internal OrdinaryObject() : base(StringComparer.OrdinalIgnoreCase) { }
    }
    static bool IsOrdinaryObject(object value) => value is OrdinaryObject;
    static object OrdinaryCloneRoot(object value)
    {
        var ordinaryClone = new OrdinaryObject();
        foreach (var member in ValueData.Members(value))
        {
            ordinaryClone[member.Key] = member.Value;
        }
        return ordinaryClone;
    }

    static object XmlValue(XmlNode node)
    {
        if (node.ChildNodes.Count == 1 && node.FirstChild.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
        {
            return node.InnerText;
        }
        var value = Paths.NewDictionary();
        if (node.Attributes != null)
        {
            foreach (XmlAttribute attribute in node.Attributes)
            {
                value["@" + attribute.Name] = attribute.Value;
            }
        }
        foreach (XmlNode child in node.ChildNodes)
        {
            if (child.NodeType != XmlNodeType.Element)
            {
                continue;
            }
            var childValue = XmlValue(child);
            if (value.Contains(child.Name))
            {
                value[child.Name] = ValueData.Items(value[child.Name]).Append(childValue).ToArray();
            }
            else
            {
                value[child.Name] = childValue;
            }
        }

        return value;
    }

    public static object Select(object source, string path, string format, bool htmlDecode = true)
    {
        switch (format.ToLowerInvariant())
        {
            case "json":
                return string.IsNullOrEmpty(path) ? null : Paths.Required(source, path);
            case "xml":
                var xml = source as XmlDocument ?? (XmlDocument)FormatCondenser.Format(source, "Xml");
                if (string.IsNullOrEmpty(path))
                {
                    return null;
                }
                var segments = Paths.Split(path, '.');
                foreach (var segment in segments)
                {
                    if (Regex.IsMatch(segment, @"^\d+$"))
                    {
                        throw new ArgumentException("Ordinal XML path segments are unsupported.");
                    }
                    foreach (Match predicate in Regex.Matches(segment, @"\[([^\]]*)\]"))
                    {
                        if (predicate.Groups[1].Value.Trim().IndexOf('=') < 1)
                        {
                            throw new ArgumentException("XML predicates require Key=Value.");
                        }
                    }
                }
                var xpath = string.Join("/", segments.Select(segment => Regex.Replace(segment,
                    @"\[([^=\]]+)=([^\]]+)\]",
                    predicateMatch => "[@" + predicateMatch.Groups[1].Value + "="
                        + (predicateMatch.Groups[2].Value.StartsWith("'") || predicateMatch.Groups[2].Value.StartsWith('"')
                            ? predicateMatch.Groups[2].Value
                            : "'" + predicateMatch.Groups[2].Value.Replace("'", "&apos;") + "'") + "]")));
                var nodes = xml.SelectNodes(xpath.StartsWith("//") ? xpath : "//" + xpath);
                if (nodes == null || nodes.Count == 0)
                {
                    return TokenFunctions.Missing;
                }
                var values = nodes.Cast<XmlNode>().Select(XmlValue).ToArray();
                if (values.Length == 1 && values[0] is string scalar && htmlDecode)
                {
                    values[0] = System.Net.WebUtility.HtmlDecode(scalar);
                }
                return values.Length == 1 ? values[0] : values;
            default:
                return source is string text && htmlDecode ? System.Net.WebUtility.HtmlDecode(text) : source;
        }
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("TransformCondenser.Invoke", item);
        try
        {
            var path = ValueData.String(plan, "Path");
            var defaultPath = ValueData.String(plan, "Config.DefaultPath", "%.@");
            switch (activity.ToLowerInvariant())
            {
                case "inject":
                    var content = Paths.Required(plan, "Config.Content");
                    var config = Paths.Read(plan, "Config");
                    if (Paths.TryMember(config, "IfPresent", out var collision))
                    {
                        if (content == null)
                        {
                            throw new ArgumentException("Inject Content is required for IfPresent=Error.");
                        }
                        if (collision is not string collisionAction || collisionAction != "Error")
                        {
                            throw new ArgumentException("Config.IfPresent supports only the exact string 'Error'.");
                        }
                        var target = Regex.Match(path, @"\A\*\.\#\.([A-Za-z0-9_-]+)\.@\.([A-Za-z0-9_-]+)\z");
                        if (!target.Success)
                        {
                            throw new ArgumentException("IfPresent=Error requires a single graph Result member target.");
                        }
                        var reserved = new[]
                        {
                            "Signal",
                            "Grid",
                            "Result",
                            "Pointer",
                            "Jacket",
                            "ReversePointer"
                        };
                        if (target.Groups.Cast<Group>().Skip(1).Any(targetGroup => reserved.Contains(targetGroup.Value, StringComparer.OrdinalIgnoreCase)))
                        {
                            throw new ArgumentException("Target is a reserved control word.");
                        }
                        var parent = Paths.Required(item, "*.#." + target.Groups[1].Value + ".@");
                        if (parent is not IDictionary)
                        {
                            throw new ArgumentException("Target parent must be a dictionary.");
                        }
                        if (Paths.TryMember(parent, target.Groups[2].Value, out _))
                        {
                            throw new ArgumentException("Inject target already exists.");
                        }
                    }

                    var segments = Paths.Split(path, '.');
                    var parentPath = string.Join(".", segments.Take(segments.Count - 1));
                    var writeParent = segments.Count == 1 ? item : Paths.Read(item, parentPath);
                    var memberName = segments[^1].Trim('\'', '"');
                    // Source Append applies to existing ordinary PS metadata members.
                    // Dictionary parents and symbolic Signal/Graph writes replace.
                    if (IsOrdinaryObject(writeParent) && IsOrdinaryObject(content)
                        && Paths.TryMember(writeParent, memberName, out var existingTarget))
                    {
                        foreach (var member in ValueData.Members(content))
                        {
                            Paths.WriteMember(existingTarget, member.Key, member.Value);
                        }
                    }
                    else
                    {
                        Paths.Write(item, path, content);
                    }
                    break;
                case "registersignal":
                    var source = SignalGraph.Signal.Start("Resolve-PathFromDictionary", item);
                    source.SetResult(Paths.Required(plan, "Config.Content"));
                    ((Graph)item.Pointer).RegisterSignal(ValueData.String(plan, "Config.Key"), source);
                    break;
                case "unregistersignalkeys":
                    foreach (var key in ValueData.Items(Paths.Required(plan, "Config.Keys")))
                    {
                        ((Graph)item.Pointer).UnRegisterSignal(ValueData.Text(key));
                    }
                    break;
                case "clone":
                    var cloneSource = Paths.Required(item, path) ?? throw new ArgumentException("Clone source path resolved to null.");
                    var cloned = ValueData.Clone(cloneSource);
                    // Preserve native object-root provenance for subsequent Append.
                    if (cloneSource is IDictionary)
                    {
                        cloned = OrdinaryCloneRoot(cloned);
                    }
                    operationSignal.SetResult(cloned);
                    break;
                case "merge":
                    var input = Paths.Required(item, defaultPath);
                    var basis = Paths.Required(input, "Base");
                    var overlay = Paths.Required(input, "Overlay");
                    operationSignal.SetResult(MergeCondenser.Merge(basis, overlay, ValueData.String(input, "MergeArrayHandling", "Merge"), ValueData.String(input, "MergeNullValueHandling", "Ignore")));
                    break;
                case "select":
                    if (!Paths.TryMember(plan, "Path", out _))
                    {
                        throw new ArgumentException("Select requires Path.");
                    }
                    var selectSource = Paths.Required(item, defaultPath) ?? throw new ArgumentException("Select source path resolved to null.");
                    var selected = Select(selectSource, path, ValueData.String(plan, "Format"), ValueData.Truth(Paths.Read(plan, "HtmlDecode", true)));
                    if (ReferenceEquals(selected, TokenFunctions.Missing))
                    {
                        return operationSignal;
                    }
                    if (ValueData.Truth(Paths.Read(plan, "Config.Hydrate", false)))
                    {
                        var jacket = SignalGraph.Signal.Start("Select.Template", item);
                        jacket.SetResult(selected);
                        var proxy = SignalGraph.Signal.Start("Select.Hydration", item);
                        proxy.Jacket = jacket;
                        proxy.Pointer = item.Pointer;
                        var hydrated = Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", conduction, ValueData.Dictionary("Path", "%.@", "HydrationPlan", "@", "HydrationStyle", "Deferred", "Config", Paths.Read(plan, "Config")), proxy);
                        if (operationSignal.MergeSignalAndVerifyFailure(hydrated))
                        {
                            return operationSignal;
                        }
                        selected = hydrated.Result;
                    }

                    operationSignal.SetResult(selected);
                    break;
                case "project":
                    var results = new System.Collections.Generic.List<object>();
                    var keyName = ValueData.String(plan, "Key");
                    if (Paths.TryRead(item, "*.#." + keyName, out var nodeSignal) && nodeSignal is Signal nodes)
                    {
                        var template = TokenFunctions.Memory(path, conduction, item, ValueData.Dictionary("Path", path), out var found);
                        if (found)
                        {
                            foreach (var node in ValueData.Items(nodes.Result))
                            {
                                var jacket = SignalGraph.Signal.Start("Project.Template", item);
                                jacket.SetResult(ValueData.Clone(template));
                                var proxy = SignalGraph.Signal.Start("Project.Hydration", item);
                                proxy.Jacket = jacket;
                                proxy.Pointer = item.Pointer;
                                proxy.SetResult(node);
                                var hydrated = Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", conduction, ValueData.Dictionary("Path", "%.@", "HydrationPlan", "@", "HydrationStyle", "Deferred", "Config", Paths.Read(plan, "Config")), proxy);
                                if (operationSignal.MergeSignalAndVerifyFailure(hydrated))
                                {
                                    return operationSignal;
                                }
                                results.Add(hydrated.Result);
                            }
                        }
                    }

                    operationSignal.SetResult(results.ToArray());
                    break;
                default:
                    throw new ArgumentException("Unsupported Transform activity: " + activity);
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }

        return operationSignal;
    }
}
