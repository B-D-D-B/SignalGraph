#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;

internal sealed record ExecutionService(string Name, string Authority, string ResourceScope,
    int MaxConcurrency, int QueueLimit, string Classifier)
{
    internal string Key => Authority + "\n" + ResourceScope;
    internal static ExecutionService Parse(object value)
    {
        var members = ExecutionMembers.Read(value, "InvalidService");
        ExecutionMembers.Only(members, "InvalidService", "Name", "Authority", "ResourceScope", "MaxConcurrency", "QueueLimit", "Scope", "Classifier");
        string name = ExecutionMembers.Text(members, "Name", "");
        string resource = ExecutionMembers.Text(members, "ResourceScope", "");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || string.IsNullOrWhiteSpace(resource) || resource.Contains('\n'))
        {
            throw new ArgumentException("InvalidService: Name and ResourceScope are required.");
        }
        if (ExecutionMembers.Text(members, "Scope", "InProcess") != "InProcess")
        {
            throw new ArgumentException("InvalidService: only InProcess is supported.");
        }
        string classifier = ExecutionMembers.Text(members, "Classifier", "TerminalOnly");
        if (string.IsNullOrWhiteSpace(classifier))
        {
            throw new ArgumentException("InvalidService: Classifier is required.");
        }
        return new ExecutionService(name, CanonicalAuthority(ExecutionMembers.Text(members, "Authority", "")), resource,
            ExecutionMembers.Integer(members, "MaxConcurrency", 1, 1, 1024), ExecutionMembers.Integer(members, "QueueLimit", 100, 0, 10000), classifier);
    }
    internal static string CanonicalAuthority(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
        {
            throw new ArgumentException("InvalidService: Authority must be a canonical HTTP origin.");
        }
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }
}

/// <summary>One native registry per loaded closure; never serialized or reconstructed by worker setup.</summary>
public sealed class ServiceAdmissionRegistry : IDisposable
{
    public static ServiceAdmissionRegistry Shared { get; } = new();
    public static Guid RuntimeClosureId { get; } = Guid.NewGuid();
    public int ProcessId { get; } = Environment.ProcessId;
    public Guid InstanceId { get; } = Guid.NewGuid();
    readonly object gate = new();
    readonly Dictionary<string, Entry> aliases = new(StringComparer.Ordinal);
    readonly Dictionary<string, Entry> services = new(StringComparer.Ordinal);
    readonly HashSet<string> classifiers = new(StringComparer.Ordinal) { "TerminalOnly" };
    readonly HashSet<string> nativeClassifiers = new(StringComparer.Ordinal);
    readonly Dictionary<string, ExecutionRestResourceBinding> restBindings = new(StringComparer.Ordinal);
    readonly AsyncLocal<Lease?> held = new();
    readonly CancellationTokenSource shutdown = new();
    internal CancellationToken ShutdownToken => shutdown.Token;
    bool disposed;

    internal sealed class Entry
    {
        internal readonly ExecutionService Definition;
        internal readonly LinkedList<Ticket> Waiting = new();
        internal readonly HashSet<Lease> Leases = new();
        internal int Uncertain;
        internal Entry(ExecutionService service) => Definition = service;
    }
    internal sealed class Ticket
    {
        internal readonly ManualResetEventSlim Ready = new(false);
        internal LinkedListNode<Ticket>? Node;
        internal Lease? Granted;
        internal string? Rejected;
    }
    internal sealed class Lease : IDisposable
    {
        readonly ServiceAdmissionRegistry owner;
        readonly Entry entry;
        int released, uncertain;
        internal Lease(ServiceAdmissionRegistry owner, Entry entry)
        {
            this.owner = owner;
            this.entry = entry;
        }
        internal void Quarantine(Task actualTermination)
        {
            lock (owner.gate)
            {
                if (released != 0 || uncertain != 0)
                {
                    throw new InvalidOperationException("Lease quarantine ownership mismatch.");
                }
                uncertain = 1;
                entry.Uncertain++;
                owner.RejectWaiting(entry, "CleanupUncertain");
            }
            // This continuation owns native accounting only. No provider/runspace/Signal callback.
            ExecutionAttemptOutcome.OnTermination(actualTermination, () => Release(true));
        }
        void Release(bool terminal)
        {
            lock (owner.gate)
            {
                if (released != 0 || uncertain != 0 && !terminal)
                {
                    return;
                }
                released = 1;
                entry.Leases.Remove(this);
                if (uncertain != 0)
                {
                    entry.Uncertain--;
                }
                owner.GrantWaiting(entry);
                Monitor.PulseAll(owner.gate);
            }
        }
        public void Dispose()
        {
            Release(false);
            if (ReferenceEquals(owner.held.Value, this))
            {
                owner.held.Value = null;
            }
        }
    }
    internal sealed record Admission(Lease? Lease, string? Reason, long QueueMs);

    public void VerifyIdentity(int processId, Guid closureId, Guid registryId)
    {
        if (processId != ProcessId || processId != Environment.ProcessId || closureId != RuntimeClosureId || registryId != InstanceId)
        {
            throw new ArgumentException("InvalidService: registry process/closure/instance mismatch.");
        }
    }
    // Host code only; there is no declarative API for installing classifiers.
    internal void RegisterClassifier(string name)
    {
        lock (gate)
        {
            if (disposed || services.Count != 0)
            {
                throw new InvalidOperationException("Classifiers must be registered before services.");
            }
            classifiers.Add(name);
        }
    }
    internal void Register(IEnumerable<object> definitions, bool reuseIdentical = false)
        => RegisterCore(definitions, reuseIdentical, null);
    internal void RegisterRest(IEnumerable<object> definitions, IEnumerable<ExecutionRestResourceBinding> bindings)
        => RegisterCore(definitions, true, bindings.ToArray());
    static string RestKey(string alias, string resource) => alias + "\n" + resource;
    internal bool IsNativeRestClassifier(string name)
    {
        lock (gate)
        {
            return nativeClassifiers.Contains(name);
        }
    }
    internal ExecutionRestResourceBinding ResolveRestBinding(string alias, Uri resource, string method, string classifier,
        ExecutionRestResourceBinding? expected = null)
    {
        string canonical = ExecutionRestResourceBinding.CanonicalResource(resource);
        lock (gate)
        {
            if (disposed || !aliases.TryGetValue(alias, out var entry) ||
                !restBindings.TryGetValue(RestKey(alias, canonical), out var binding) ||
                binding.Classifier != classifier || entry.Definition.Classifier != classifier ||
                binding.ResourceScope != entry.Definition.ResourceScope ||
                entry.Definition.Authority != ExecutionService.CanonicalAuthority(resource.GetLeftPart(UriPartial.Authority)) ||
                !binding.Allows(method) || expected != null && !ReferenceEquals(expected, binding))
            {
                throw new ArgumentException("InvalidService: unregistered REST resource binding.");
            }
            return binding;
        }
    }
    void RegisterCore(IEnumerable<object> definitions, bool reuseIdentical, ExecutionRestResourceBinding[]? bindings)
    {
        var parsedDefinitions = definitions.Select(ExecutionService.Parse).ToArray();
        lock (gate)
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(ServiceAdmissionRegistry));
            }
            if (bindings != null && services.Count != 0 && parsedDefinitions.Any(definition => !aliases.ContainsKey(definition.Name)))
            {
                throw new ArgumentException("InvalidService: public REST service definitions require startup registration.");
            }
            // Validate the entire registration before changing the registry.
            var pendingAliases = new Dictionary<string, Entry>(aliases, StringComparer.Ordinal);
            var pendingServices = new Dictionary<string, Entry>(services, StringComparer.Ordinal);
            var pendingClassifiers = new HashSet<string>(classifiers, StringComparer.Ordinal);
            var pendingNativeClassifiers = new HashSet<string>(nativeClassifiers, StringComparer.Ordinal);
            var pendingBindings = new Dictionary<string, ExecutionRestResourceBinding>(restBindings, StringComparer.Ordinal);
            if (bindings != null)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var binding in bindings)
                {
                    if (binding == null)
                    {
                        throw new ArgumentException("InvalidService: null REST binding.");
                    }
                    string key = RestKey(binding.Service, binding.ResourceKey);
                    if (!keys.Add(key))
                    {
                        throw new ArgumentException("InvalidService: duplicate REST binding.");
                    }
                    var definition = parsedDefinitions.SingleOrDefault(candidate => candidate.Name == binding.Service);
                    if (definition == null || definition.Authority != ExecutionService.CanonicalAuthority(binding.ResourceUri.GetLeftPart(UriPartial.Authority)) ||
                        definition.ResourceScope != binding.ResourceScope || definition.Classifier != binding.Classifier)
                    {
                        throw new ArgumentException("InvalidService: REST binding does not match selected role.");
                    }
                    if (classifiers.Contains(binding.Classifier) && !nativeClassifiers.Contains(binding.Classifier))
                    {
                        throw new ArgumentException("InvalidService: classifier already belongs to another capability.");
                    }
                    if (restBindings.TryGetValue(key, out var prior))
                    {
                        if (!ReferenceEquals(prior, binding))
                        {
                            throw new ArgumentException("InvalidService: conflicting REST binding.");
                        }
                    }
                    else if (services.Count != 0)
                    {
                        throw new ArgumentException("InvalidService: REST binding requires startup registration.");
                    }
                    pendingBindings[key] = binding;
                    pendingClassifiers.Add(binding.Classifier);
                    pendingNativeClassifiers.Add(binding.Classifier);
                }
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in parsedDefinitions)
            {
                if (!pendingClassifiers.Contains(definition.Classifier))
                {
                    throw new ArgumentException("InvalidService: unregistered classifier.");
                }
                if (!seen.Add(definition.Name))
                {
                    throw new ArgumentException("InvalidService: duplicate alias.");
                }
                if (pendingAliases.TryGetValue(definition.Name, out var existing))
                {
                    if (!reuseIdentical || existing.Definition.Key != definition.Key || existing.Definition.MaxConcurrency != definition.MaxConcurrency || existing.Definition.QueueLimit != definition.QueueLimit || existing.Definition.Classifier != definition.Classifier)
                    {
                        throw new ArgumentException("InvalidService: duplicate or conflicting alias.");
                    }
                    continue;
                }
                if (pendingServices.TryGetValue(definition.Key, out var entry))
                {
                    if (entry.Definition.MaxConcurrency != definition.MaxConcurrency || entry.Definition.QueueLimit != definition.QueueLimit || entry.Definition.Classifier != definition.Classifier)
                    {
                        throw new ArgumentException("InvalidService: conflicting service definitions.");
                    }
                }
                else
                {
                    entry = new Entry(definition);
                    pendingServices.Add(definition.Key, entry);
                }
                pendingAliases.Add(definition.Name, entry);
            }
            foreach (var alias in pendingAliases)
            {
                aliases[alias.Key] = alias.Value;
            }
            foreach (var service in pendingServices)
            {
                services[service.Key] = service.Value;
            }
            foreach (var name in pendingClassifiers)
            {
                classifiers.Add(name);
            }
            foreach (var name in pendingNativeClassifiers)
            {
                nativeClassifiers.Add(name);
            }
            foreach (var binding in pendingBindings)
            {
                restBindings[binding.Key] = binding.Value;
            }
        }
    }
    internal ExecutionService Definition(string alias)
    {
        lock (gate)
        {
            if (disposed || !aliases.TryGetValue(alias, out var entry))
            {
                throw new ArgumentException("InvalidService: unknown alias or disposed registry.");
            }
            return entry.Definition;
        }
    }
    internal ExecutionService Resolve(string name, string authority, string resource, string classifier)
    {
        lock (gate)
        {
            if (disposed || !aliases.TryGetValue(name, out var entry))
            {
                throw new ArgumentException("InvalidService: unknown alias or disposed registry.");
            }
            if (entry.Definition.Authority != ExecutionService.CanonicalAuthority(authority) || entry.Definition.ResourceScope != resource || entry.Definition.Classifier != classifier)
            {
                throw new ArgumentException("InvalidService: trusted operation binding does not match service.");
            }
            return entry.Definition;
        }
    }
    internal Admission Acquire(string alias, int queueTimeoutMs, CancellationToken cancellation)
    {
        long start = Stopwatch.GetTimestamp();
        long Elapsed() => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Ticket? ticket = null;
        Entry entry;
        lock (gate)
        {
            if (held.Value != null)
            {
                return new(null, "NestedAcquisition", 0);
            }
            if (cancellation.IsCancellationRequested)
            {
                return new(null, "Cancelled", 0);
            }
            if (disposed || !aliases.TryGetValue(alias, out entry!))
            {
                return new(null, "InvalidService", 0);
            }
            if (entry.Uncertain != 0)
            {
                return new(null, "CleanupUncertain", 0);
            }
            if (entry.Waiting.Count == 0 && entry.Leases.Count < entry.Definition.MaxConcurrency)
            {
                var lease = CreateLease(entry);
                held.Value = lease;
                return new(lease, null, Elapsed());
            }
            if (queueTimeoutMs == 0)
            {
                return new(null, "QueueTimeout", Elapsed());
            }
            if (entry.Waiting.Count >= entry.Definition.QueueLimit)
            {
                return new(null, "QueueFull", Elapsed());
            }
            ticket = new Ticket();
            ticket.Node = entry.Waiting.AddLast(ticket);
        }
        try
        {
            // Never wait with the registry gate held. Cancellation races are resolved below.
            try
            {
                ticket.Ready.Wait(queueTimeoutMs, cancellation);
            }
            catch (OperationCanceledException)
            {
            }
            lock (gate)
            {
                if (ticket.Node?.List != null)
                {
                    entry.Waiting.Remove(ticket.Node);
                }
                string? reason = cancellation.IsCancellationRequested ? "Cancelled" : disposed ? "Cancelled" :
                    ticket.Rejected ?? (Elapsed() >= queueTimeoutMs ? "QueueTimeout" : null);
                if (ticket.Granted == null)
                {
                    return new(null, reason ?? "QueueTimeout", Elapsed());
                }
                if (reason != null)
                {
                    ticket.Granted.Dispose();
                    return new(null, reason, Elapsed());
                }
                held.Value = ticket.Granted;
                return new(ticket.Granted, null, Elapsed());
            }
        }
        finally
        {
            ticket.Ready.Dispose();
        }
    }
    Lease CreateLease(Entry entry)
    {
        var lease = new Lease(this, entry);
        entry.Leases.Add(lease);
        return lease;
    }
    void GrantWaiting(Entry entry)
    {
        if (disposed || entry.Uncertain != 0)
        {
            return;
        }
        while (entry.Leases.Count < entry.Definition.MaxConcurrency && entry.Waiting.First is { } node)
        {
            entry.Waiting.RemoveFirst();
            node.Value.Granted = CreateLease(entry);
            node.Value.Ready.Set();
        }
    }
    void RejectWaiting(Entry entry, string reason)
    {
        while (entry.Waiting.First is { } node)
        {
            entry.Waiting.RemoveFirst();
            node.Value.Rejected = reason;
            node.Value.Ready.Set();
        }
    }
    internal (int Active, int Waiting, int Uncertain) Snapshot(string alias)
    {
        lock (gate)
        {
            var entry = aliases[alias];
            return (entry.Leases.Count, entry.Waiting.Count, entry.Uncertain);
        }
    }
    public bool Shutdown(int drainTimeoutMs)
    {
        if (drainTimeoutMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(drainTimeoutMs));
        }
        long start = Stopwatch.GetTimestamp();
        lock (gate)
        {
            disposed = true;
            foreach (var entry in services.Values)
            {
                RejectWaiting(entry, "Cancelled");
            }
        }
        // Cancellation callbacks never run under the registry lock.
        shutdown.Cancel();
        lock (gate)
        {
            while (services.Values.Any(entry => entry.Leases.Count != 0))
            {
                int remaining = Math.Max(0, drainTimeoutMs - (int)Math.Min(int.MaxValue, Stopwatch.GetElapsedTime(start).TotalMilliseconds));
                if (remaining == 0)
                {
                    return false;
                }
                Monitor.Wait(gate, remaining);
            }
            return true;
        }
    }
    public void Dispose() => Shutdown(0);
}
