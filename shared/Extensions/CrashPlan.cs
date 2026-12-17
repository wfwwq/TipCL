using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Plugins;

// Stable, finite observations. No log text, names, paths, arguments, mod IDs or callbacks.
internal enum CrashFact
{
    NoLogs, DefineClassDenied, ConfigLoadFailed, UnrecognizedOption, MultipleForgeArgs,
    DriverMissingGl, JdkClassCast, JdkModuleCast, MissingSpriteMethod, MissingBackendMethod,
    MissingQuadMethod, MissingForgeGuiMethod, MissingDistanceManagerMethod, MissingEllipsisMethod,
    OpenJ9Unsupported, OpenJ9Incompatible, J9Internals, UcpFieldMissing, BaseNotExported,
    NashornMissing, LambdaFactoryMissing, ExtractedDirectories, ExtractedJars, MixinTweakerMissing,
    PixelFormatRejected, OutOfMemory, MemoryErrorText, ShaderModConflict, ManifestVerifierMissing,
    ManifestVerifierMethod, GlInvalidOperation, SignerConflict, LowerResolutionPack, ProxyTicket,
    OptifinePresent, TruncatedToml, RemapFailure, MissingFmlClient, NoExistingPaths, ForgeCorePath,
    InvalidModuleName, ClassVersion55, UnsafeAnonymousClass, Java11Requested, UnsupportedClassFile,
    UnsupportedMajorMinor, UnsupportedAsm, InvalidMaxHeap, HeapReservation, OneGigHeap,
    ModException, DuplicateException, DuplicateJar, DuplicateIds, DuplicateResolution,
    IncompatibleMods, MissingMandatoryDependencies, NativeRamExhausted, NativeMemoryError,
    AccessViolation, IntelDriver, AmdDriver, NvidiaDriver, IdRangeExceeded, CrashOutOfMemory,
    PixelFormatSlow, ManualDebug, OptifineNotFound, ReportedModFile, ReportedFailure, DuplicateKey,
    CaughtModCrash, GameMixin, ForgeErrorScreen, FabricSolution, FabricPotentialSolution,
    FabricLocalizedSolution, ProviderError, CrashMixin, SuspectedMod, ShortOutput, ModResolution,
    ModInitialization, BlockPosition, EntityPosition
}

internal sealed class CrashPlan
{
    internal const string Capability = "service.crash.diagnosis";
    internal sealed class Rule
    {
        internal readonly CrashFact Signal;
        internal readonly string Reason;
        private readonly CrashFact[] _also, _unless;

        internal Rule(CrashFact signal, string reason, CrashFact[] also, CrashFact[] unless) =>
            (Signal, Reason, _also, _unless) = (signal, reason, also, unless);

        internal bool Matches(HashSet<CrashFact> evidence) => evidence.Contains(Signal) &&
            _also.All(evidence.Contains) && !_unless.Any(evidence.Contains);
    }

    private readonly Rule[][] _bands;
    internal string Kind { get; }
    internal bool Available => _bands.Length != 0;
    internal CrashPlan(string kind, Rule[][] bands) => (Kind, _bands) = (kind, bands);

    // Stop after the first matching confidence band, retaining its authored order.
    internal IEnumerable<Rule> Diagnose(HashSet<CrashFact> evidence)
    {
        foreach (var band in _bands)
        {
            var emitted = new HashSet<CrashFact>();
            foreach (var rule in band)
                if (rule.Matches(evidence) && emitted.Add(rule.Signal)) yield return rule;
            if (emitted.Count != 0) yield break;
        }
    }

    private static readonly CrashPlan Off = new("off", Array.Empty<Rule[]>());
    internal static CrashPlan Default { get; } = OfficialPlan.Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "crash-diagnosis.json"), "69fabd0969b977c509a1a9cd26d68ce1589c28ab1a30428f1b494462f669a251",
        spec => ProviderManifest.CrashRules(spec, "publisher"), Off);
    internal static CrashPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);

    // Reason IDs feed existing host-owned recovery suggestions. A rule cannot assert
    // a missing dependency from a memory error or target a mod from a driver frame.
    internal static bool Supports(CrashFact fact, string reason) => fact switch
    {
        CrashFact.NoLogs => reason is "no_files",
        CrashFact.DefineClassDenied or CrashFact.UcpFieldMissing or CrashFact.BaseNotExported or
            CrashFact.NashornMissing or CrashFact.LambdaFactoryMissing => reason is "java_too_new" or "java_mismatch",
        CrashFact.ConfigLoadFailed => reason is "mod_config" or "loader_error",
        CrashFact.UnrecognizedOption => reason is "jvm_args",
        CrashFact.MultipleForgeArgs => reason is "multi_forge_json",
        CrashFact.DriverMissingGl => reason is "no_opengl",
        CrashFact.JdkClassCast or CrashFact.JdkModuleCast => reason is "jdk" or "java_mismatch",
        CrashFact.MissingSpriteMethod or CrashFact.MissingBackendMethod or
            CrashFact.MissingQuadMethod or CrashFact.MissingForgeGuiMethod or
            CrashFact.MissingDistanceManagerMethod or CrashFact.MissingEllipsisMethod => reason is "optifine_forge",
        CrashFact.OpenJ9Unsupported or CrashFact.OpenJ9Incompatible or CrashFact.J9Internals => reason is "openj9" or "java_mismatch",
        CrashFact.ExtractedDirectories or CrashFact.ExtractedJars => reason is "mod_unzipped",
        CrashFact.MixinTweakerMissing => reason is "mixin_bootstrap" or "loader_error",
        CrashFact.PixelFormatRejected or CrashFact.PixelFormatSlow => reason is "pixel_format",
        CrashFact.OutOfMemory or CrashFact.MemoryErrorText or CrashFact.NativeRamExhausted or
            CrashFact.NativeMemoryError or CrashFact.CrashOutOfMemory => reason is "oom",
        CrashFact.ShaderModConflict => reason is "shaders_optifine" or "mod_incompat",
        CrashFact.ManifestVerifierMissing or CrashFact.ManifestVerifierMethod => reason is "old_forge_new_java" or "java_mismatch",
        CrashFact.GlInvalidOperation => reason is "opengl_1282",
        CrashFact.SignerConflict => reason is "verify_fail",
        CrashFact.LowerResolutionPack => reason is "hd_pack",
        CrashFact.ProxyTicket => reason is "optifine_world",
        CrashFact.TruncatedToml => reason is "nightconfig" or "mod_config",
        CrashFact.RemapFailure => reason is "fabric_remap" or "loader_error",
        CrashFact.MissingFmlClient => reason is "forge_incomplete" or "loader_error",
        CrashFact.NoExistingPaths => reason is "forge_incomplete",
        CrashFact.InvalidModuleName => reason is "mod_name_chars",
        CrashFact.ClassVersion55 or CrashFact.UnsafeAnonymousClass or CrashFact.Java11Requested => reason is "need_java11" or "java_mismatch",
        CrashFact.UnsupportedClassFile or CrashFact.UnsupportedMajorMinor or
            CrashFact.UnsupportedAsm => reason is "java_mismatch",
        CrashFact.InvalidMaxHeap => reason is "java32" or "jvm_args",
        CrashFact.HeapReservation => reason is "oom" or "java32",
        CrashFact.ModException or CrashFact.ReportedModFile or CrashFact.DuplicateKey or
            CrashFact.CaughtModCrash or CrashFact.ProviderError => reason is "mod_certain" or "mod_suspect",
        CrashFact.DuplicateException or CrashFact.DuplicateJar or CrashFact.DuplicateIds or
            CrashFact.DuplicateResolution => reason is "mod_dup",
        CrashFact.IncompatibleMods => reason is "mod_incompat" or "loader_error",
        CrashFact.MissingMandatoryDependencies => reason is "mod_missing" or "loader_error",
        CrashFact.IntelDriver => reason is "intel_av",
        CrashFact.AmdDriver => reason is "amd_av",
        CrashFact.NvidiaDriver => reason is "nvidia_av",
        CrashFact.IdRangeExceeded => reason is "mod_id_limit",
        CrashFact.ManualDebug => reason is "debug_crash",
        CrashFact.OptifineNotFound => reason is "optifine_forge" or "mod_incompat",
        CrashFact.ReportedFailure => reason is "loader_error",
        CrashFact.GameMixin or CrashFact.CrashMixin => reason is "mixin" or "mod_suspect",
        CrashFact.ForgeErrorScreen => reason is "forge_error" or "loader_error",
        CrashFact.FabricSolution or CrashFact.FabricPotentialSolution or
            CrashFact.FabricLocalizedSolution => reason is "fabric_solution" or "loader_error",
        CrashFact.SuspectedMod => reason is "mod_suspect",
        CrashFact.ShortOutput => reason is "tiny_output",
        CrashFact.ModResolution => reason is "loader_error" or "mod_incompat",
        CrashFact.ModInitialization => reason is "mod_init" or "mod_suspect",
        CrashFact.BlockPosition => reason is "bad_block",
        CrashFact.EntityPosition => reason is "bad_entity",
        _ => false
    };
}

public static partial class ProviderManifest
{
    internal static CrashPlan CrashRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "schema", "bands");
        if (spec.Get("capability") is not CrashPlan.Capability || spec.Get("schema") is not 1L)
            throw Error("invalid crash diagnosis contract");
        var bands = Items(spec.Get("bands"), 8);
        if (bands.Count == 0) throw Error("missing crash diagnosis bands");

        CrashFact Fact(object value)
        {
            var name = Text(value, 48);
            if (!Enum.TryParse(name, out CrashFact fact) || Enum.GetName(typeof(CrashFact), fact) != name)
                throw Error("unknown crash observation");
            return fact;
        }

        int count = 0;
        var rules = bands.Select(raw =>
        {
            var rows = Items(raw, 96);
            if (rows.Count == 0 || (count += rows.Count) > 96) throw Error("invalid crash rule count");
            return rows.Select(item =>
            {
                var row = Object(item);
                Fields(row, "signal", "also", "unless", "reason");
                var signal = Fact(row.Get("signal"));
                string reason = Text(row.Get("reason"), 40);
                CrashFact[] Extra(string field) => row.ContainsKey(field)
                    ? Items(row[field], 8).Select(Fact).ToArray() : Array.Empty<CrashFact>();
                var also = Extra("also");
                var unless = Extra("unless");
                var seen = new HashSet<CrashFact> { signal };
                if (!CrashPlan.Supports(signal, reason) || also.Concat(unless).Any(x => !seen.Add(x)))
                    throw Error("unsupported diagnosis or conflicting observations");
                CrashFact? required = signal switch
                {
                    CrashFact.IntelDriver or CrashFact.NvidiaDriver or CrashFact.AmdDriver => CrashFact.AccessViolation,
                    CrashFact.ProxyTicket => CrashFact.OptifinePresent,
                    CrashFact.NoExistingPaths => CrashFact.ForgeCorePath,
                    CrashFact.HeapReservation when reason == "java32" => CrashFact.OneGigHeap,
                    _ => null
                };
                if (required.HasValue && !also.Contains(required.Value))
                    throw Error("missing corroborating evidence");
                return new CrashPlan.Rule(signal, reason, also, unless);
            }).ToArray();
        }).ToArray();
        return new CrashPlan(source, rules);
    }
}
