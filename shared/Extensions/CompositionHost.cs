#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace TipCL.Core.Plugins;

/// <summary>
/// Per-process registry shared by Avalonia and WPF. A select is a choice among
/// typed contributions, never a way to load code, acquire a grant or run a plugin.
/// Changes are serialized. Changed runs on the caller thread after publication.
/// UI owners must marshal to their dispatcher and re-read the current selection.
/// </summary>
public sealed class CompositionHost
{
    private static readonly Lazy<CompositionHost> Shared = new Lazy<CompositionHost>(() =>
        new CompositionHost(Path.Combine(new PluginDirs().Home, "composition.json"),
            Environment.GetEnvironmentVariable("TIPCL_SAFE_MODE") == "1"));

    private static readonly AsyncLocal<CompositionHost?> TestHost = new AsyncLocal<CompositionHost?>();
    public static CompositionHost Current => TestHost.Value ?? Shared.Value;

    internal static IDisposable UseForTests(CompositionHost host)
    {
        var previous = TestHost.Value;
        TestHost.Value = host ?? throw new ArgumentNullException(nameof(host));
        return new Token(host._gate, () => TestHost.Value = previous);
    }
    private readonly object _gate = new object();
    private readonly string? _path;
    private string? _source;
    private CompositionProfile _profile = new CompositionProfile();
    private List<CompositionOffer> _offers = new List<CompositionOffer>();
    private CompositionGraph _graph = new CompositionGraph();
    private readonly Dictionary<string, int> _busy = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly List<Binding> _bindings = new List<Binding>();
    private bool _changing;
    private long _generation;
    private long _loaderEpoch;
    private long _transferEpoch;
    private string? _error;

    public bool SafeMode { get; }
    public bool HasProfile { get { lock (_gate) return _source != null || (_path != null && File.Exists(_path)); } }
    public string? LastError { get { lock (_gate) return _error; } }
    public long Generation { get { lock (_gate) return _generation; } }
    public IReadOnlyList<string> Pending { get { lock (_gate) return _graph.Pending; } }
    public event Action<string>? Changed;

    public CompositionHost(string? profilePath = null, bool safeMode = false)
    {
        _path = profilePath == null ? null : Path.GetFullPath(profilePath);
        SafeMode = safeMode;
        if (_path == null || safeMode) return;
        try
        {
            _source = CompositionProfile.Read(_path);
            if (_source != null) _profile = CompositionProfile.Parse(_source);
            // Real providers arrive during app startup. Retain unresolved choices
            // without creating files or disabling unrelated default capabilities.
            _graph = CompositionGraph.Plan(_offers, _profile, strict: false);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
            ex is InvalidDataException || ex is JsonException || ex is ArgumentException || ex is InvalidOperationException)
        {
            _profile = new CompositionProfile();
            SafeMode = true;
            _error = "Invalid or unreadable composition profile. Defaults are active; file left unchanged.";
        }
    }

    public IReadOnlyList<CompositionEntry> Describe()
    {
        lock (_gate)
            return _offers.OrderBy(o => o.Capability, StringComparer.Ordinal).ThenBy(o => o.Provider, StringComparer.Ordinal)
                .Select(o => new CompositionEntry(o, Active(o.Capability) == o)).ToArray();
    }

    private CompositionOffer? Active(string key) => _graph.Active.TryGetValue(key, out var item) ? item : null;
    public string? Provider(string capability) { lock (_gate) return Active(capability)?.Provider; }
    public string? Version(string capability) { lock (_gate) return Active(capability)?.Version; }
    public T? Resolve<T>(string capability) where T : class
    {
        lock (_gate)
        {
            var item = Active(capability);
            return item?.Contract == typeof(T) ? (T)item.Value : null;
        }
    }

    // The pending decision and selected offer must come from the same published graph.
    internal T ResolveKeepingPending<T>(string capability, T fallback, T pending) where T : class
    {
        lock (_gate)
            return _graph.Pending.Contains(capability) ? pending : Resolve<T>(capability) ?? fallback;
    }

    // Only the loader capability may invalidate a pending loader install. Acquiring a
    // lease prevents profile switches, but a receipt can still be revoked mid-download.
    internal long LoaderEpoch { get { lock (_gate) return _loaderEpoch; } }

    internal void CommitIfCurrent(LoaderChoicePlan expected, long epoch, CancellationToken cancellation,
        string staged, string destination)
    {
        if (Path.GetDirectoryName(staged) != Path.GetDirectoryName(destination))
            throw new InvalidOperationException("Loader publication must be a same-directory rename.");
        lock (_gate)
        {
            if (cancellation.IsCancellationRequested) throw new TaskCancelled();
            if (_changing || epoch != _loaderEpoch || expected != LoaderChoicePlan.Current(this))
                throw new Launcher.InstallError("加载器规则已变化，已取消写入。");
            // No callbacks, parsing, network or wait loops under the registry lock.
            if (File.Exists(destination)) File.Replace(staged, destination, null);
            else File.Move(staged, destination);
        }
    }

    internal long TransferEpoch => Interlocked.Read(ref _transferEpoch);
    internal TransferRun BeginTransfer()
    {
        lock (_gate) return new TransferRun(this, TransferPlan.Current(this), _transferEpoch);
    }

    internal void PublishTransfer(TransferRun run, CancellationToken cancellation, string part, string destination)
    {
        // The host generates part as the destination's sibling. No network,
        // hashing, progress listeners or extension code runs under this lock.
        lock (_gate)
        {
            run.Check();
            if (_changing) throw new TransferChanged();
            if (cancellation.IsCancellationRequested) throw new Launcher.DownloadError("用户取消");
            if (File.Exists(destination)) File.Replace(part, destination, null);
            else File.Move(part, destination);
        }
    }

    private long _modpackEpoch;
    internal (ModpackExportPolicy Policy, long Epoch) ModpackExportSnapshot()
    {
        lock (_gate) return (ModpackExportPolicy.Require(this), _modpackEpoch);
    }

    internal long ModpackEpoch { get { lock (_gate) return _modpackEpoch; } }

    internal void PublishModpack(long epoch, string staged, string destination, bool replace, CancellationToken cancellation)
    {
        if (Path.GetDirectoryName(staged) != Path.GetDirectoryName(destination))
            throw new InvalidOperationException("Modpack publication must be a same-directory rename.");
        lock (_gate)
        {
            cancellation.ThrowIfCancellationRequested();
            if (_changing || epoch != _modpackEpoch) throw Launcher.ModpackOutput.PolicyChanged();
            Launcher.ModpackOutput.Publish(staged, destination, replace);
        }
    }

    // A shortcut can start before general extension discovery. Read only the
    // explicitly selected community package from one registry snapshot.
    internal string? PendingPackage(string capability)
    {
        lock (_gate)
        {
            if (SafeMode || !_graph.Pending.Contains(capability) ||
                !_profile.Choices().TryGetValue(capability, out var choice)) return null;
            string owner = CompositionProfile.Reference(choice, out _);
            const string prefix = "community.";
            return owner.StartsWith(prefix, StringComparison.Ordinal) ? owner.Substring(prefix.Length) : null;
        }
    }

    public string ExportJson() { lock (_gate) return _profile.Export(); }

    private void EnsureWritable()
    {
        if (SafeMode) throw new InvalidOperationException("Composition safe mode is read-only.");
    }

    public void ApplyJson(string json)
    {
        lock (_gate)
        {
            EnsureWritable();
            Commit(_offers, CompositionProfile.Parse(json), strict: true, save: true);
        }
    }

    public void Reload()
    {
        lock (_gate)
        {
            EnsureWritable();
            if (_path == null) return;
            string? source = CompositionProfile.Read(_path);
            Commit(_offers, source == null ? new CompositionProfile() : CompositionProfile.Parse(source),
                strict: true, reload: true, source: source);
        }
    }

    public void Select(string capability, string? provider)
    {
        lock (_gate)
        {
            EnsureWritable();
            if (!_offers.Any(o => o.IsDefault && o.Capability == capability))
                throw new InvalidOperationException("Unknown capability.");
            Commit(_offers, _profile.With(capability, provider), save: true, target: capability);
        }
    }

    // Registration is deliberately assembly-internal. Community documents pass
    // through the host's audited, non-executable adapter bridge, not this API.
    internal IDisposable RegisterDefault<T>(string capability, string provider, T implementation,
        string version = "1.0.0", string[]? requires = null) where T : class =>
        Add(new CompositionOffer(capability, provider, typeof(T), implementation, version, requires, true, false));

    internal IDisposable Register<T>(string capability, string provider, T implementation,
        string version = "1.0.0", string[]? requires = null) where T : class =>
        Add(new CompositionOffer(capability, provider, typeof(T), implementation, version, requires, false, false));

    private static CompositionOffer Adapter<T>(string capability, string provider, T implementation,
        string version, string[] requires, string[] grants) where T : class
    {
        bool dataOnly = capability switch
        {
            "page.launch" or "page.library" or "page.instance" or "page.ai" or "page.multiplayer" or
            "page.tasks" or "page.download" or "slot.launch.news" or "slot.download.sources" =>
                typeof(T) == typeof(IPageProvider) && implementation is PagePresentation,
            FirstRunPlan.Capability => typeof(T) == typeof(FirstRunPlan) &&
                implementation is FirstRunPlan { Kind: "rules" },
            GameLocationPlan.Capability => typeof(T) == typeof(GameLocationPlan) &&
                implementation is GameLocationPlan { Kind: "rules" },
            AppearancePlan.Capability => typeof(T) == typeof(AppearancePlan) &&
                implementation is AppearancePlan { Kind: "rules" },
            LanguagePlan.Capability => typeof(T) == typeof(LanguagePlan) &&
                implementation is LanguagePlan { Kind: "rules" },
            StartupUpdatePlan.Capability => typeof(T) == typeof(StartupUpdatePlan) &&
                implementation is StartupUpdatePlan { Kind: "rules" },
            LaunchAccountPlan.Capability => typeof(T) == typeof(LaunchAccountPlan) &&
                implementation is LaunchAccountPlan { Kind: "rules" },
            JavaRuntimePlan.Capability => typeof(T) == typeof(JavaRuntimePlan) &&
                implementation is JavaRuntimePlan { Kind: "rules" },
            CrashPlan.Capability => typeof(T) == typeof(CrashPlan) &&
                implementation is CrashPlan { Kind: "rules" },
            PlaytimeFormat.Capability => typeof(T) == typeof(PlaytimeFormat) &&
                implementation is PlaytimeFormat { Kind: "rules" },
            PlaytimePlan.Capability => typeof(T) == typeof(PlaytimePlan) &&
                implementation is PlaytimePlan { Kind: "rules" },
            LaunchPresentation.Capability => typeof(T) == typeof(LaunchPresentation) &&
                implementation is LaunchPresentation { Kind: "rules" },
            LaunchWorkflow.Capability => typeof(T) == typeof(LaunchWorkflow) &&
                implementation is LaunchWorkflow { Kind: "rules" },
            SettingsSearchPlan.Capability => typeof(T) == typeof(SettingsSearchPlan) &&
                implementation is SettingsSearchPlan { Kind: "rules" },
            CatalogManagementPlan.Capability => typeof(T) == typeof(CatalogManagementPlan) &&
                implementation is CatalogManagementPlan { Kind: "rules" },
            GlobalModPlan.Capability => typeof(T) == typeof(GlobalModPlan) &&
                implementation is GlobalModPlan { Kind: "rules" },
            MarketBrowsePlan.Capability => typeof(T) == typeof(MarketBrowsePlan) &&
                implementation is MarketBrowsePlan { Kind: "rules" },
            CatalogFavoritesPlan.Capability => typeof(T) == typeof(CatalogFavoritesPlan) &&
                implementation is CatalogFavoritesPlan { Kind: "rules" },
            CatalogFilesPlan.Capability => typeof(T) == typeof(CatalogFilesPlan) &&
                implementation is CatalogFilesPlan { Kind: "rules" },
            ModpackExportPolicy.Capability => typeof(T) == typeof(ModpackExportPolicy) &&
                implementation is ModpackExportPolicy { Kind: "rules" },
            CatalogExportPlan.Capability => typeof(T) == typeof(CatalogExportPlan) &&
                implementation is CatalogExportPlan { Kind: "rules" },
            BusinessServices.Transfer => typeof(T) == typeof(TransferPlan) && implementation is TransferPlan { Kind: "rules" },
            BusinessServices.Catalog => typeof(T) == typeof(CatalogIndex) && ReferenceEquals(implementation, CatalogIndex.ExactBase),
            VersionBrowsePlan.Capability => typeof(T) == typeof(VersionBrowsePlan) &&
                implementation is VersionBrowsePlan { Kind: "rules" },
            AssetOrderPlan.Capability => typeof(T) == typeof(AssetOrderPlan) &&
                implementation is AssetOrderPlan { Kind: "rules" },
            LoaderChoicePlan.Capability => typeof(T) == typeof(LoaderChoicePlan) &&
                implementation is LoaderChoicePlan { Kind: "rules" },
            "service.news" => typeof(T) == typeof(INewsPolicy) && implementation is NewsPolicy { Mode: NewsMode.CacheOnly },
            "service.download.search" => typeof(T) == typeof(IDownloadSearchPolicy) &&
                implementation is DownloadSearchPolicy { Kind: "rules" } or
                    DownloadSearchPolicy { Kind: "source", Source: DownloadSourceChoice.Modrinth or DownloadSourceChoice.CurseForge },
            BusinessServices.Instances => typeof(T) == typeof(InstanceIndex) && implementation is InstanceIndex { Kind: "rules" },
            BusinessServices.Saves => typeof(T) == typeof(SaveIndex) && implementation is SaveIndex { Kind: "rules" },
            BackupPlan.Capability => typeof(T) == typeof(BackupPlan) && implementation is BackupPlan { Kind: "rules" },
            RestorePlan.Capability => typeof(T) == typeof(RestorePlan) && implementation is RestorePlan { Kind: "rules" },
            InstanceCopyPlan.Capability => typeof(T) == typeof(InstanceCopyPlan) && implementation is InstanceCopyPlan { Kind: "rules" },
            InstanceRepairPlan.Capability => typeof(T) == typeof(InstanceRepairPlan) && implementation is InstanceRepairPlan { Kind: "rules" },
            WorldImportPlan.Capability => typeof(T) == typeof(WorldImportPlan) && implementation is WorldImportPlan { Kind: "rules" },
            WorldCopyPlan.Capability => typeof(T) == typeof(WorldCopyPlan) && implementation is WorldCopyPlan { Kind: "rules" },
            WorldRemovalPlan.Capability => typeof(T) == typeof(WorldRemovalPlan) && implementation is WorldRemovalPlan { Kind: "rules" },
            WorldExportPlan.Capability => typeof(T) == typeof(WorldExportPlan) && implementation is WorldExportPlan { Kind: "rules" },
            BackupRemovalPlan.Capability => typeof(T) == typeof(BackupRemovalPlan) && implementation is BackupRemovalPlan { Kind: "rules" },
            WorldDatapackPlan.Capability => typeof(T) == typeof(WorldDatapackPlan) && implementation is WorldDatapackPlan { Kind: "rules" },
            _ => false
        };
        if (!dataOnly || grants == null || !grants.Contains(capability, StringComparer.Ordinal))
            throw new UnauthorizedAccessException("The requested composition contribution is not approved.");
        return new CompositionOffer(capability, provider, typeof(T), implementation, version, requires, false, true);
    }

    internal void ValidateAdapter<T>(string capability, string provider, T implementation, string version,
        string[] requires, string[] grants) where T : class
    {
        ValidateAdapters(provider, set => set.Add(capability, implementation, version, requires, grants));
    }

    internal IDisposable RegisterAdapter<T>(string capability, string provider, T implementation,
        string version, string[] requires, string[] grants) where T : class =>
        Add(Adapter(capability, provider, implementation, version, requires, grants));

    // One owner per reviewed receipt. A renewed receipt cannot remove a neighbour's
    // offerings or inject capabilities under a different provider identity.
    internal sealed class AdapterSet
    {
        private readonly string _provider;
        private readonly List<CompositionOffer> _items = new List<CompositionOffer>();

        internal AdapterSet(string provider)
        {
            if (!CompositionProfile.Id(provider).StartsWith("community.", StringComparison.Ordinal))
                throw new InvalidOperationException("Only an approved adapter owner can be replaced.");
            _provider = provider;
        }

        internal void Add<T>(string capability, T implementation, string version,
            string[] requires, string[] grants) where T : class
        {
            if (_items.Any(x => x.Capability == capability))
                throw new InvalidOperationException("Duplicate contribution in an adapter set.");
            _items.Add(Adapter(capability, _provider, implementation, version, requires, grants));
        }

        internal static CompositionOffer[] Read(string provider, Action<AdapterSet> configure)
        {
            var set = new AdapterSet(provider);
            configure(set);
            if (set._items.Count == 0) throw new InvalidOperationException("An adapter set cannot be empty.");
            return set._items.ToArray();
        }
    }

    private List<CompositionOffer> PlanAdapters(string provider, CompositionOffer[] additions)
    {
        var items = _offers.Where(o => !o.IsAdapter || o.Provider != provider).ToList();
        foreach (var offer in additions)
        {
            ValidateOffer(items, offer);
            items.Add(offer);
        }
        CompositionGraph.ValidateAdapters(items, _profile, additions);
        return items;
    }

    internal void ValidateAdapters(string provider, Action<AdapterSet> configure)
    {
        var additions = AdapterSet.Read(provider, configure);
        lock (_gate) PlanAdapters(provider, additions);
    }

    internal IDisposable ReplaceAdapters(string provider, Action<AdapterSet> configure) =>
        ReplaceAdapters(provider, configure, null);

    // A reviewed view edit commits its owned state only after all lease and staging checks.
    internal IDisposable ReplaceConfiguredView(string provider, Action<AdapterSet> configure, Action persist) =>
        ReplaceAdapters(provider, configure, persist ?? throw new ArgumentNullException(nameof(persist)));

    private IDisposable ReplaceAdapters(string provider, Action<AdapterSet> configure, Action? persist)
    {
        var additions = AdapterSet.Read(provider, configure);
        lock (_gate)
        {
            Commit(PlanAdapters(provider, additions), _profile, persistView: persist);
            // Compare registration identity rather than strings: a late Dispose
            // from an old Node generation must not remove the new generation.
            return new Token(_gate, () =>
            {
                var remaining = _offers.Where(o => !additions.Contains(o)).ToList();
                if (remaining.Count != _offers.Count) Commit(remaining, _profile, revoke: true);
            });
        }
    }

    internal bool IsBusy(string capability) { lock (_gate) return _busy.ContainsKey(capability); }

    private static void ValidateOffer(List<CompositionOffer> items, CompositionOffer candidate)
    {
        if (items.Count >= 512) throw new InvalidOperationException("Too many composition registrations.");
        foreach (var other in items.Where(o => o.Capability == candidate.Capability))
        {
            if (other.Contract != candidate.Contract)
                throw new InvalidOperationException("Incompatible capability contract: " + candidate.Capability);
            if (other.Provider == candidate.Provider || (other.IsDefault && candidate.IsDefault))
                throw new InvalidOperationException("Duplicate provider or default: " + candidate.Capability);
        }
    }

    private IDisposable Add(CompositionOffer offer)
    {
        lock (_gate)
        {
            ValidateOffer(_offers, offer);
            var next = new List<CompositionOffer>(_offers) { offer };
            if (offer.IsAdapter) CompositionGraph.ValidateAdapters(next, _profile, new[] { offer });
            Commit(next, _profile);
            return new Token(_gate, () =>
            {
                var remaining = new List<CompositionOffer>(_offers);
                if (remaining.Remove(offer)) Commit(remaining, _profile, revoke: true);
            });
        }
    }

    /// <summary>Protect a long operation from a profile switch. Revocation
    /// always removes a provider from new lookups; existing data stays valid.</summary>
    public IDisposable Acquire(string capability)
    {
        lock (_gate)
        {
            if (Active(capability) == null) return new Token(_gate, () => { });
            _busy.TryGetValue(capability, out int count);
            _busy[capability] = checked(count + 1);
            return new Token(_gate, () =>
            {
                if (--_busy[capability] == 0) _busy.Remove(capability);
            });
        }
    }

    private sealed class Token : IDisposable
    {
        private readonly object _gate;
        private Action? _remove;
        internal Token(object gate, Action remove) { _gate = gate; _remove = remove; }
        public void Dispose()
        {
            lock (_gate)
            {
                _remove?.Invoke();
                _remove = null;
            }
        }
    }

    private sealed class Binding
    {
        internal readonly string Capability;
        internal readonly Func<CompositionOffer, IDisposable> Mount;
        internal IDisposable? Effect;
        internal Binding(string key, Func<CompositionOffer, IDisposable> mount) { Capability = key; Mount = mount; }
    }

    // Reversible, trusted subscriptions. Prepare the replacement before retiring
    // the old effect. No provider source or plugin-supplied callback runs here.
    internal IDisposable Bind<T>(string capability, Func<T, IDisposable> mount) where T : class
    {
        var binding = new Binding(CompositionProfile.Id(capability), o => o.Contract == typeof(T)
            ? mount((T)o.Value) ?? throw new InvalidOperationException("A binding must return a disposer.")
            : throw new InvalidOperationException("Binding contract mismatch."));
        lock (_gate)
        {
            if (_changing) throw new InvalidOperationException("Composition transaction in progress.");
            _changing = true;
            try
            {
                var live = Active(capability);
                if (live != null) binding.Effect = binding.Mount(live);
                _bindings.Add(binding);
            }
            finally { _changing = false; }
            return new Token(_gate, () =>
            {
                if (_changing) throw new InvalidOperationException("Composition transaction in progress.");
                if (_bindings.Remove(binding)) Retire(binding.Effect);
            });
        }
    }

    private void Retire(IDisposable? effect)
    {
        try { effect?.Dispose(); }
        catch (Exception) { _error = "A composition effect failed to detach."; }
    }

    private void Commit(List<CompositionOffer> items, CompositionProfile profile, bool strict = false,
        bool save = false, bool reload = false, string? source = null, bool revoke = false, string? target = null,
        Action? persistView = null)
    {
        if (_changing) throw new InvalidOperationException("Composition transaction in progress.");
        var next = CompositionGraph.Plan(items, profile, strict);
        if (target != null && (next.Pending.Contains(target) || next.Pending.Except(_graph.Pending).Any()))
            throw new InvalidOperationException("Unavailable provider or incompatible dependencies: " + target);
        var changed = next.ChangesFrom(_graph);
        // Clearing an unresolved selection changes the effective policy even when the
        // same default stays mounted. Notify consumers once; don't remount its effects.
        var pendingChanges = new HashSet<string>(next.Pending, StringComparer.Ordinal);
        pendingChanges.SymmetricExceptWith(_graph.Pending);
        pendingChanges.ExceptWith(changed);
        if (!revoke && (changed.Any(_busy.ContainsKey) || pendingChanges.Any(_busy.ContainsKey)))
            throw new InvalidOperationException("An affected composition service is busy.");
        var removed = _graph.Order.AsEnumerable().Reverse().Where(changed.Contains).ToList();
        var added = next.Order.Where(changed.Contains).ToList();
        var staged = new List<KeyValuePair<Binding, IDisposable>>();
        _changing = true;
        try
        {
            try
            {
                foreach (var key in added)
                    foreach (var binding in _bindings.Where(b => b.Capability == key))
                    {
                        try { staged.Add(new KeyValuePair<Binding, IDisposable>(binding, binding.Mount(next.Active[key]))); }
                        catch (Exception) when (revoke)
                        {
                            // An extension losing approval can never survive a failed UI rebind.
                            _error = "Failed to mount a fallback composition effect.";
                        }
                    }
                if (save)
                {
                    string json = profile.Export();
                    source = _path == null ? json : CompositionProfile.Save(_path, _source, json);
                }
                persistView?.Invoke();
            }
            catch
            {
                for (int i = staged.Count - 1; i >= 0; --i) Retire(staged[i].Value);
                throw;
            }

            _offers = items;
            _profile = profile;
            _graph = next;
            if (save || reload) { _source = source; _error = null; }
            ++_generation;
            if (changed.Contains(LoaderChoicePlan.Capability) || pendingChanges.Contains(LoaderChoicePlan.Capability))
                ++_loaderEpoch;
            if (changed.Contains(BusinessServices.Transfer) || pendingChanges.Contains(BusinessServices.Transfer))
                Interlocked.Increment(ref _transferEpoch);
            if (changed.Contains(ModpackExportPolicy.Capability) || pendingChanges.Contains(ModpackExportPolicy.Capability))
                ++_modpackEpoch;
            foreach (var key in removed)
                foreach (var binding in _bindings.AsEnumerable().Reverse().Where(b => b.Capability == key))
                {
                    Retire(binding.Effect);
                    binding.Effect = null;
                }
            foreach (var pair in staged) pair.Key.Effect = pair.Value;
            // Observer failures are diagnostics, not rollback after durable commit.
            var listeners = Changed?.GetInvocationList();
            if (listeners != null)
                foreach (var key in removed.Where(k => !next.Active.ContainsKey(k)).Concat(added).Concat(pendingChanges))
                    foreach (Action<string> listener in listeners)
                        try { listener(key); }
                        catch (Exception) { _error = "A composition observer failed to refresh."; }
        }
        finally { _changing = false; }
    }
}
