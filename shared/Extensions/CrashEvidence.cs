using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static partial class Crash
{
    private sealed partial class Analyzer
    {
        private readonly CrashPlan _plan = CrashPlan.Current(CompositionHost.Current);
        private bool _failed;
        private bool Current => !_failed && _plan.Available && _plan == CrashPlan.Current(CompositionHost.Current);

        public void Analyze()
        {
            if (!Current) return;
            try
            {
                // Only an enum set crosses this boundary. Enrichment is deferred until
                // after classification, and cannot be configured by a package.
                foreach (var match in _plan.Diagnose(Observe()))
                    Append(match.Reason, Detail(match.Signal));
            }
            catch (Exception ex) when (ex is ReError or ValueError or RegexMatchTimeoutException)
            {
                _failed = true;
            }
            if (!Current) reasons.Clear();
        }

        public void Finish(PyDict report, string path)
        {
            report["diagnosis"] = Current ? _plan.Kind : "off";
            if (report["diagnosis"] is "off")
            {
                // Do not fall back to a different provider after a revoke. Keep the
                // original exit result, crash files, export and recovery window.
                report["reasons"] = new List<object>();
                string text = Py.Truthy(report["is_crash"])
                    ? I18nCore.Tr("崩溃诊断扩展不可用，请查看游戏日志。")
                    : I18nCore.Tr("游戏已退出");
                report["headline"] = text;
                report["summary"] = text;
                report["detail"] = Py.S(report.Get("exit_hint")) + "\n" + text;
            }
            report["actions"] = BuildActions(report, path);
        }

        private const string Solution = "A potential solution has been determined:";
        private const string Potential = "A potential solution has been determined, this may resolve your problem:";
        private const string Localized = "确定了一种可能的解决方法，这样做可能会解决你的问题：";

        private HashSet<CrashFact> Observe()
        {
            var hits = new HashSet<CrashFact>();
            if (log_mc.Length == 0 && log_hs.Length == 0 && log_crash.Length == 0)
            {
                hits.Add(CrashFact.NoLogs);
                return hits;
            }
            void Probe(CrashFact fact, string text, string marker)
            {
                if (text.Contains(marker)) hits.Add(fact);
            }

            Probe(CrashFact.DefineClassDenied, log_crash, "Unable to make protected final java.lang.Class java.lang.ClassLoader.defineClass");
            Probe(CrashFact.ConfigLoadFailed, log_crash, "Failed loading config file ");
            Probe(CrashFact.UnrecognizedOption, log_mc, "Unrecognized option:");
            Probe(CrashFact.MultipleForgeArgs, log_mc, "Found multiple arguments for option fml.forgeVersion, but you asked for only one");
            Probe(CrashFact.DriverMissingGl, log_mc, "The driver does not appear to support OpenGL");
            Probe(CrashFact.JdkClassCast, log_mc, "java.lang.ClassCastException: java.base/jdk");
            Probe(CrashFact.JdkModuleCast, log_mc, "java.lang.ClassCastException: class jdk.");
            Probe(CrashFact.MissingSpriteMethod, log_mc, "java.lang.NoSuchMethodError: 'void net.minecraft.client.renderer.texture.SpriteContents.");
            Probe(CrashFact.MissingBackendMethod, log_mc, "java.lang.NoSuchMethodError: 'java.lang.String com.mojang.blaze3d.systems.RenderSystem.getBackendDescription");
            Probe(CrashFact.MissingQuadMethod, log_mc, "java.lang.NoSuchMethodError: 'void net.minecraft.client.renderer.block.model.BakedQuad.");
            Probe(CrashFact.MissingForgeGuiMethod, log_mc, "java.lang.NoSuchMethodError: 'void net.minecraftforge.client.gui.overlay.ForgeGui.renderSelectedItemName");
            Probe(CrashFact.MissingDistanceManagerMethod, log_mc, "java.lang.NoSuchMethodError: 'void net.minecraft.server.level.DistanceManager");
            Probe(CrashFact.MissingEllipsisMethod, log_mc, "java.lang.NoSuchMethodError: 'net.minecraft.network.chat.FormattedText net.minecraft.client.gui.Font.ellipsize");
            Probe(CrashFact.OpenJ9Unsupported, log_mc, "Open J9 is not supported");
            Probe(CrashFact.OpenJ9Incompatible, log_mc, "OpenJ9 is incompatible");
            Probe(CrashFact.J9Internals, log_mc, ".J9VMInternals.");
            Probe(CrashFact.UcpFieldMissing, log_mc, "java.lang.NoSuchFieldException: ucp");
            Probe(CrashFact.BaseNotExported, log_mc, "because module java.base does not export");
            Probe(CrashFact.NashornMissing, log_mc, "java.lang.ClassNotFoundException: jdk.nashorn.api.scripting.NashornScriptEngineFactory");
            Probe(CrashFact.LambdaFactoryMissing, log_mc, "java.lang.ClassNotFoundException: java.lang.invoke.LambdaMetafactory");
            Probe(CrashFact.ExtractedDirectories, log_mc, "The directories below appear to be extracted jar files. Fix this before you continue.");
            Probe(CrashFact.ExtractedJars, log_mc, "Extracted mod jars found, loading will NOT continue");
            Probe(CrashFact.MixinTweakerMissing, log_mc, "java.lang.ClassNotFoundException: org.spongepowered.asm.launch.MixinTweaker");
            Probe(CrashFact.PixelFormatRejected, log_mc, "Couldn't set pixel format");
            Probe(CrashFact.OutOfMemory, log_mc, "java.lang.OutOfMemoryError");
            Probe(CrashFact.MemoryErrorText, log_mc, "an out of memory error");
            Probe(CrashFact.ShaderModConflict, log_mc, "Shaders Mod detected. Please remove it, OptiFine has built-in support for shaders.");
            Probe(CrashFact.ManifestVerifierMissing, log_mc, "java.lang.NoSuchMethodError: sun.security.util.ManifestEntryVerifier");
            Probe(CrashFact.ManifestVerifierMethod, log_mc, "java.lang.NoSuchMethodError: 'void sun.security.util.ManifestEntryVerifier");
            Probe(CrashFact.GlInvalidOperation, log_mc, "1282: Invalid operation");
            Probe(CrashFact.SignerConflict, log_mc, "signer information does not match signer information of other classes in the same package");
            Probe(CrashFact.LowerResolutionPack, log_mc, "Maybe try a lower resolution resourcepack?");
            Probe(CrashFact.ProxyTicket, log_mc, "ChunkManager$ProxyTicketManager.shouldForceTicks(J)Z");
            Probe(CrashFact.OptifinePresent, log_mc, "OptiFine");
            Probe(CrashFact.TruncatedToml, log_mc, "com.electronwill.nightconfig.core.io.ParsingException: Not enough data available");
            Probe(CrashFact.RemapFailure, log_mc, "error remapping game jars");
            Probe(CrashFact.MissingFmlClient, log_mc, "Cannot find launch target fmlclient, unable to launch");
            Probe(CrashFact.NoExistingPaths, log_mc, "Invalid paths argument, contained no existing paths");
            Probe(CrashFact.ForgeCorePath, log_mc, "libraries\\net\\minecraftforge\\fmlcore");
            Probe(CrashFact.InvalidModuleName, log_mc, "Invalid module name: '' is not a Java identifier");
            Probe(CrashFact.ClassVersion55, log_mc, "has been compiled by a more recent version of the Java Runtime (class file version 55.0)");
            Probe(CrashFact.UnsafeAnonymousClass, log_mc, "sun.misc.Unsafe.defineAnonymousClass(Class,byte[],Object[])Class/invokeVirtual");
            Probe(CrashFact.Java11Requested, log_mc, "The requested compatibility level JAVA_11 could not be set");
            Probe(CrashFact.UnsupportedClassFile, log_mc, "Unsupported class file major version");
            Probe(CrashFact.UnsupportedMajorMinor, log_mc, "Unsupported major.minor version");
            Probe(CrashFact.UnsupportedAsm, log_mc, "Level is not supported by the active JRE or ASM version");
            Probe(CrashFact.InvalidMaxHeap, log_mc, "Invalid maximum heap size");
            Probe(CrashFact.HeapReservation, log_mc, "Could not reserve enough space");
            Probe(CrashFact.OneGigHeap, log_mc, "for 1048576KB object heap");
            Probe(CrashFact.ModException, log_mc, "Caught exception from ");
            Probe(CrashFact.DuplicateException, log_mc, "DuplicateModsFoundException");
            Probe(CrashFact.DuplicateJar, log_mc, "Found a duplicate mod");
            Probe(CrashFact.DuplicateIds, log_mc, "Found duplicate mods");
            Probe(CrashFact.DuplicateResolution, log_mc, "ModResolutionException: Duplicate");
            Probe(CrashFact.IncompatibleMods, log_mc, "Incompatible mods found!");
            Probe(CrashFact.MissingMandatoryDependencies, log_mc, "Missing or unsupported mandatory dependencies:");
            Probe(CrashFact.NativeRamExhausted, log_hs, "The system is out of physical RAM or swap space");
            Probe(CrashFact.NativeMemoryError, log_hs, "Out of Memory Error");
            Probe(CrashFact.AccessViolation, log_hs, "EXCEPTION_ACCESS_VIOLATION");
            Probe(CrashFact.IntelDriver, log_hs, "# C [ig");
            Probe(CrashFact.AmdDriver, log_hs, "# C [atio");
            Probe(CrashFact.NvidiaDriver, log_hs, "# C [nvoglv");
            Probe(CrashFact.IdRangeExceeded, log_crash, "maximum id range exceeded");
            Probe(CrashFact.CrashOutOfMemory, log_crash, "java.lang.OutOfMemoryError");
            Probe(CrashFact.PixelFormatSlow, log_crash, "Pixel format not accelerated");
            Probe(CrashFact.ManualDebug, log_crash, "Manually triggered debug crash");
            if (log_crash.Contains("has mods that were not found") &&
                Rx(@"The Mod File [^\n]+optifine\\OptiFine[^\n]+ has mods that were not found", RegexOptions.IgnoreCase).IsMatch(log_crash))
                hits.Add(CrashFact.OptifineNotFound);
            if (log_crash.Contains("-- MOD "))
                hits.Add(Py.Lower(Between(log_crash, "-- MOD ", "Failure message:")).Contains(".jar")
                    ? CrashFact.ReportedModFile : CrashFact.ReportedFailure);
            Probe(CrashFact.DuplicateKey, log_crash, "Multiple entries with same key: ");
            Probe(CrashFact.CaughtModCrash, log_crash, "LoaderExceptionModCrash: Caught exception from ");
            if (IsMixin(log_mc)) hits.Add(CrashFact.GameMixin);
            Probe(CrashFact.ForgeErrorScreen, log_mc, "An exception was thrown, the game will display an error screen and halt.");
            Probe(CrashFact.FabricSolution, log_mc, Solution);
            Probe(CrashFact.FabricPotentialSolution, log_mc, Potential);
            Probe(CrashFact.FabricLocalizedSolution, log_mc, Localized);
            Probe(CrashFact.ProviderError, log_mc, "due to errors, provided by ");
            if (IsMixin(log_crash)) hits.Add(CrashFact.CrashMixin);
            if (log_crash.Contains("Suspected Mod") && !log_crash.Contains("Suspected Mods: None"))
                hits.Add(CrashFact.SuspectedMod);
            if (log_mc.Length is > 0 and < 100 && !log_mc.Contains("at net.") && !log_mc.Contains("INFO]") &&
                log_hs.Length == 0 && log_crash.Length == 0) hits.Add(CrashFact.ShortOutput);
            Probe(CrashFact.ModResolution, log_mc, "Mod resolution failed");
            Probe(CrashFact.ModInitialization, log_mc, "Failed to create mod instance.");
            Probe(CrashFact.BlockPosition, log_crash, "\tBlock location: World: ");
            Probe(CrashFact.EntityPosition, log_crash, "\tEntity's Exact location: ");
            return hits;
        }

        private static bool IsMixin(string text) => text.Contains("Mixin prepare failed ") ||
            text.Contains("Mixin apply failed ") || text.Contains("MixinApplyError") ||
            text.Contains("MixinTransformerError") || text.Contains("mixin.injection.throwables.") ||
            text.Contains(".json] FAILED during )");

        private object? Detail(CrashFact signal)
        {
            List<string> Names(string value) => TryModName(Py.Strip(value), log_crash, log_debug);
            List<string> Jars(string pattern) => SearchAll(Seek(log_mc, pattern), @"[^\\/]+\.jar", RegexOptions.IgnoreCase);
            string Suggestion(string line)
            {
                string match = Seek(log_mc, "(?<=" + Regex.Escape(line) + @"\n)(?:[ \t]+-[ \t]+[^\n]+\n?)+");
                return string.Join("\n", Py.SplitLines(match).Where(x => Py.Strip(x).Length > 0).Select(x => Py.Strip(x, " \t-")));
            }
            switch (signal)
            {
                case CrashFact.SignerConflict: return Seek(log_mc, "(?<=class \")[^\"]+(?=\"'s signer information)");
                case CrashFact.RemapFailure: return Seek(log_mc, "(?<=the jar file ).+?(?= can't be written)");
                case CrashFact.ModException: return Names(Seek(log_mc, @"(?<=Caught exception from )[^\n]+"));
                case CrashFact.DuplicateJar: return Jars(@"Found a duplicate mod[^\n]+");
                case CrashFact.DuplicateIds: return Dedup(SearchAll(log_mc, @"(?<=Mod ID: ')\w+?(?=' from mod files:)"));
                case CrashFact.DuplicateResolution: return Jars(@"ModResolutionException: Duplicate[^\n]+");
                case CrashFact.MissingMandatoryDependencies:
                    return SearchAll(log_mc, @"(?<=Missing or unsupported mandatory dependencies:)(?:[\n\r]+\t.*)+",
                        RegexOptions.IgnoreCase).Select(x => Py.Strip(Rx(@"^\s+", RegexOptions.Multiline).Replace(x, ""))).ToList();
                case CrashFact.ReportedModFile:
                    return Py.Strip(Seek(Between(log_crash, "-- MOD ", "Failure message:"), @"(?<=Mod File: ).+"));
                case CrashFact.ReportedFailure:
                    return Py.Strip(Seek(log_crash, @"(?<=Failure message: )[\w\W]+?(?=\tMod)").Replace("\t", " "));
                case CrashFact.DuplicateKey: return Names(Seek(log_crash, @"(?<=Multiple entries with same key: )[^=]+"));
                case CrashFact.CaughtModCrash: return Names(Seek(log_crash, @"(?<=LoaderExceptionModCrash: Caught exception from )[^\n]+"));
                case CrashFact.GameMixin:
                case CrashFact.CrashMixin:
                    string text = signal == CrashFact.GameMixin ? log_mc : log_crash;
                    string name = Seek(text, @"(?<=from mod )[^./ ]+(?=] from)");
                    if (name.Length == 0) name = Seek(text, @"(?<=for mod )[^./ ]+(?= failed)");
                    return name.Length == 0 ? null : Names(name);
                case CrashFact.FabricSolution: return Suggestion(Solution);
                case CrashFact.FabricPotentialSolution: return Suggestion(Potential);
                case CrashFact.FabricLocalizedSolution: return Suggestion(Localized);
                case CrashFact.ProviderError: return Names(Seek(log_mc, @"(?<=due to errors, provided by ')[^']+"));
                case CrashFact.ShortOutput: return FilterSecrets(log_mc);
                case CrashFact.ModInitialization:
                    string id = Seek(log_mc, @"(?<=Failed to create mod instance. ModID: )[^,]+");
                    return Names(id.Length > 0 ? id : Seek(log_mc, @"(?<=Failed to create mod instance. ModId )[^\n]+(?= for )"));
                case CrashFact.BlockPosition:
                    return Py.Strip(Seek(log_crash, @"(?<=\tBlock: Block\{)[^}]+") + " " +
                        Seek(log_crash, @"(?<=\tBlock location: World: )\([^)]+\)"));
                case CrashFact.EntityPosition:
                    string type = Seek(log_crash, @"(?<=\tEntity Type: )[^\n]+(?= \()");
                    string location = Py.Strip(Seek(log_crash, @"(?<=\tEntity's Exact location: )[^\n]+"));
                    return type.Length > 0 ? type + " (" + location + ")" : location;
                default: return null;
            }
        }
    }
}
