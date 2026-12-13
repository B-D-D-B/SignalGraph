using System;
using System.Collections;
using System.Text.RegularExpressions;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class SignalCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("SignalCondenser.Control");

    public SignalCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    static bool ValidPath(object path) => path is string pathText && pathText.Length <= 512 && Regex.IsMatch(pathText, @"\A(?:[A-Za-z_][A-Za-z0-9_]*|[*#@%~])(?:\.(?:[A-Za-z_][A-Za-z0-9_]*|[*#@%~]))*\z");
    static bool Text(object value) => value is string messageText && !string.IsNullOrWhiteSpace(messageText) && messageText.Length <= 2048;
    static bool ReadPath(Signal item, string path, out object value)
    {
        object current = item;
        value = null;
        foreach (var segment in path.Split('.'))
        {
            if (current is IEnumerable && current is not IDictionary && current is not string)
            {
                return false;
            }
            if (!Paths.TryMember(current, Paths.Symbol(segment), out current) || current == null)
            {
                return false;
            }
        }

        value = current;
        return true;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("SignalCondenser.Invoke", item);
        if (activity is "ConfigureLogging" or "GetLoggingConfiguration")
        {
            try
            {
                var hasConfig = Paths.TryMember(plan, "Config", out var loggingConfig);
                if (activity == "GetLoggingConfiguration" && hasConfig
                    && (loggingConfig is not IDictionary empty || empty.Count != 0)) throw new ArgumentException();
                if (activity == "ConfigureLogging" && (!hasConfig || loggingConfig is not IDictionary)) throw new ArgumentException();
                var response = Conductor.Lifecycle(activity == "ConfigureLogging" ? "Logging.Configure" : "Logging.GetConfiguration", loggingConfig);
                if (response is not IDictionary receipt || receipt["Activity"] as string != activity
                    || activity == "ConfigureLogging" && receipt["Applied"] is not true) throw new ArgumentException();
                operationSignal.SetResult(response);
                return operationSignal;
            }
            catch { return operationSignal.LogMessage("Critical", "Invalid or unavailable Signal logging configuration."); }
        }
        if (activity != "Log" && activity != "Assert")
        {
            return operationSignal.LogMessage("Critical", "Unsupported SignalCondenser activity.");
        }
        try
        {
            var config = Paths.Required(plan, "Config");
            if (config == null)
            {
                throw new ArgumentException();
            }
            bool hasMessage = Paths.TryMember(config, "Message", out var message);
            bool hasExpected = Paths.TryMember(config, "Expected", out var expected);
            if (activity == "Log")
            {
                var level = Paths.Read(config, "Level");
                bool hasPath = Paths.TryMember(config, "MessagePath", out var messagePath);
                if (hasExpected || level is not string severity || severity is not ("Information" or "Warning" or "Critical") || hasMessage == hasPath)
                {
                    throw new ArgumentException();
                }
                if (hasPath)
                {
                    if (!ValidPath(messagePath) || !ReadPath(item, (string)messagePath, out message))
                    {
                        throw new ArgumentException();
                    }
                }

                if (!Text(message))
                {
                    throw new ArgumentException();
                }
                operationSignal.LogMessage(severity, (string)message);
                if (severity != "Critical")
                {
                    operationSignal.SetResult(ValueData.Dictionary("Activity", "Log", "Passed", true, "Level", severity));
                }
                return operationSignal;
            }

            var path = Paths.Read(config, "ValuePath");
            var predicate = Paths.Read(config, "Predicate");
            if (!ValidPath(path) || predicate is not string predicateName || predicateName is not ("IsString" or "IsNonBlankString" or "EqualsString") || !Text(message))
            {
                throw new ArgumentException();
            }
            if (predicateName == "EqualsString")
            {
                if (!hasExpected || expected is not string expectedText || expectedText.Length > 2048)
                {
                    throw new ArgumentException();
                }
            }
            else if (hasExpected)
            {
                throw new ArgumentException();
            }
            var passed = ReadPath(item, (string)path, out var value) && value is string;
            if (passed)
            {
                passed = predicateName switch
                {
                    "IsNonBlankString" => !string.IsNullOrWhiteSpace((string)value),
                    "EqualsString" => string.Equals((string)value, (string)expected, StringComparison.Ordinal),
                    _ => true
                };
            }
            if (!passed)
            {
                var suffix = " [Path=" + path + "; Predicate=" + predicateName + "]";
                var text = (string)message;
                return operationSignal.LogMessage("Critical", text[..Math.Min(text.Length, 2560 - suffix.Length)] + suffix);
            }

            operationSignal.LogMessage("Information", "Assertion passed.");
            operationSignal.SetResult(ValueData.Dictionary("Activity", "Assert", "Passed", true, "Predicate", predicateName));
        }
        catch
        {
            operationSignal.LogMessage("Critical", "Invalid SignalCondenser configuration or value path.");
        }

        return operationSignal;
    }
}
