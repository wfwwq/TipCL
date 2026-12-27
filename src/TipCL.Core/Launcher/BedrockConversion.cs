using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TipCL.Core.Launcher;

/// <summary>
/// The tipcl-bedrock-worker adapter is part of the host, not an executable named
/// by a pack or an editable manifest. Only the exact upstream CLI is launched.
/// </summary>
public static partial class BedrockConversion
{
    public const string TargetVersion = "1.21.10";
    public const int TargetDataVersion = 4556;
    public const string MaximumSourceVersion = "1.21.123";
    public const string EngineRevision = "50aaf6d82e8b68929279161b790d95fdddfe0a40";
    public const string EngineName = "chunker-cli-1.21.0.jar";
    internal const string EngineSha256 = "63148e587f5ee5a2ca7ebae1079b235c82ae4d1eff8f7a8a8a3398332513dda6";
    private const long EngineSize = 31883497;

    public static string EnginePath => new[] { AppContext.BaseDirectory, Utils.ROOT }
        .Select(root => Path.Combine(root, "tools", "bedrock-converter", EngineName))
        .FirstOrDefault(File.Exists) ?? Path.Combine(Utils.ROOT, "tools", "bedrock-converter", EngineName);

    public static string Limitations => I18nCore.Tr("仅转换到新的 Java 1.21.10 世界。地形、方块和本地玩家物品可能有差异；多数实体、结构数据、附加包、末影箱与多人账号不保证迁移。请保留原存档。");

    public static string CheckEngine(bool verifyHash = true)
    {
        try
        {
            string path = EnginePath;
            if (!File.Exists(path))
                return I18nCore.Tr("缺少可选的 Chunker 1.21.0 组件。请将组件包中的 tools 文件夹解压到启动器数据目录：") + Utils.ROOT;
            LauncherDiscovery.NoLinks(path);
            if (new FileInfo(path).Length != EngineSize) return I18nCore.Tr("转换组件校验失败，请重新安装组件");
            if (verifyHash)
            {
                using var input = File.OpenRead(path);
                Verify(input);
            }
            if (Runtime() == null) return I18nCore.Tr("需要系统安装的 Java 17 或更高版本。");
            return "";
        }
        catch (Exception ex) { return I18nCore.Tr("转换组件不可用：") + ex.Message; }
    }

    private static void Verify(Stream file)
    {
        if (file.Length != EngineSize || !System.Convert.ToHexString(SHA256.HashData(file)).Equals(EngineSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(I18nCore.Tr("转换组件校验失败，请重新安装组件"));
    }

    // Don't resolve java from PATH, a downloaded client, launcher settings or the world.
    // Only inspect JRE installations in OS-owned directories; do not run a probe.
    internal static string Runtime()
    {
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programs))
                foreach (string vendor in new[] { "Java", "Eclipse Adoptium", "Microsoft", "Amazon Corretto", "BellSoft" })
                    roots.Add(Path.Combine(programs, vendor));
        }
        else if (OperatingSystem.IsMacOS()) roots.Add("/Library/Java/JavaVirtualMachines");
        else roots.Add("/usr/lib/jvm");
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string dir in Directory.EnumerateDirectories(root).Take(128))
            {
                string home = OperatingSystem.IsMacOS() ? Path.Combine(dir, "Contents", "Home") : dir;
                string java = Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
                string release = Path.Combine(home, "release");
                try
                {
                    if (SuitableSystemRuntime(java, release)) return java;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return null;
    }

    internal static bool SuitableSystemRuntime(string java, string release)
    {
        if (!File.Exists(java) || !File.Exists(release) || new FileInfo(release).Length > 128 * 1024) return false;
        LauncherDiscovery.NoLinks(java);
        LauncherDiscovery.NoLinks(release);
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(java) &
            (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0) return false;
        string field = File.ReadLines(release).FirstOrDefault(line => line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal));
        if (field == null) return false;
        var number = Regex.Match(field.Substring(13).Trim('"'), @"\A" + Java.VersionNumberPattern + @"\z", RegexOptions.CultureInvariant);
        return number.Success && int.TryParse(number.Groups[1].Value.Split('.')[0], NumberStyles.None,
            CultureInfo.InvariantCulture, out int major) && major >= 17;
    }

    public sealed record Result(string Path, int Chunks, int Warnings);

    public static Result Convert(BedrockWorldInfo source, Instance target, string version,
        CancellationToken token = default, IProgress<string> progress = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        token.ThrowIfCancellationRequested();
        ExternalInstances.RequireManaged(target);
        Utils.SafeVersionId(version);
        if (!target.HasVersion(version) || LauncherDiscovery.Identity(target.path, version).Item1 != TargetVersion)
            throw new IOException(I18nCore.Tr("请先安装 Java 1.21.10 并选择该目标版本。"));
        string engineError = CheckEngine();
        if (engineError.Length != 0) throw new IOException(engineError);
        string saves = LauncherDataImport.ContentDirectory(target, version, "saves");
        LauncherDiscovery.NoLinks(saves);
        if (!source.Archive && (SaveSafety.Inside(source.Path, saves) || SaveSafety.Inside(saves, source.Path)))
            throw new IOException(I18nCore.Tr("来源和目标目录不能互相包含"));
        Directory.CreateDirectory(saves);
        string job = Path.Combine(saves, ".tipcl-convert-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(job);
        else Directory.CreateDirectory(job, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string snapshot = Path.Combine(job, "snapshot");
            string output = Path.Combine(job, "output");
            progress?.Report(I18nCore.Tr("为转换创建原档副本…"));
            BedrockWorlds.Snapshot(source, snapshot, token, progress);
            var world = BedrockWorlds.Probe(snapshot);
            if (world == null || !Version.TryParse(world.Version, out var sourceVersion)
                || sourceVersion < new Version(1, 12, 0) || sourceVersion.Minor == 15 || sourceVersion > new Version(MaximumSourceVersion))
                throw new InvalidDataException(I18nCore.Tr("该基岩版本未在转换范围内，可改用原格式复制。"));
            PrepareInput(snapshot, Path.Combine(job, "input"), token);
            Directory.Delete(snapshot, true); // No unrelated pack content in the worker directory.
            var warnings = RunWorker(job, token, progress);
            token.ThrowIfCancellationRequested();
            progress?.Report(I18nCore.Tr("校验 Java 世界与区域数据…"));
            var audit = ValidateOutput(output, token);
            int chunks = audit.Dimensions.Values.Sum();
            var report = new
            {
                adapter = "tipcl-bedrock-worker", engine = EngineName, sha256 = EngineSha256, revision = EngineRevision,
                sourceVersion = world.Version, targetVersion = TargetVersion, dataVersion = TargetDataVersion,
                dimensions = audit.Dimensions, chunks, localInventorySlots = audit.Inventory, warnings, limitations = Limitations
            };
            SaveSafety.WriteDurable(Path.Combine(output, "tipcl-conversion-report.json"),
                JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions { WriteIndented = true }));
            if (!LauncherDiscovery.SamePath(saves, LauncherDataImport.ContentDirectory(
                    LauncherDataImport.ResolveTarget(target.name), version, "saves")) || !target.HasVersion(version))
                throw new IOException(I18nCore.Tr("请选择已安装的目标版本"));
            string name = SaveManager.UniqueFolder(saves, world.Name + " (Java)");
            string targetPath = SaveSafety.Child(saves, name);
            LauncherDiscovery.NoLinks(Path.Combine(Path.GetDirectoryName(saves), "backups", "timemachine", ".locks"));
            using var held = SaveSafety.Lock(I18nCore.Tr("导入世界"), targetPath);
            token.ThrowIfCancellationRequested();
            Directory.Move(output, targetPath);
            return new Result(targetPath, chunks, warnings.Values.Sum());
        }
        finally { if (Directory.Exists(job)) Directory.Delete(job, true); }
    }

    // The CLI auto-loads *.chunker.json from the input world. Never give it those
    // settings, add-ons, scripts, resource packs, launcher files or Java options.
    internal static void PrepareInput(string snapshot, string input, CancellationToken token)
    {
        string db = Path.Combine(input, "db");
        Directory.CreateDirectory(db);
        File.Move(Path.Combine(snapshot, "level.dat"), Path.Combine(input, "level.dat"));
        foreach (string file in Directory.EnumerateFiles(Path.Combine(snapshot, "db")))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(file);
            if (Regex.IsMatch(name, @"\A(CURRENT|MANIFEST-[0-9]+|[0-9]+\.(ldb|log|sst))\z", RegexOptions.CultureInvariant))
                File.Move(file, Path.Combine(db, name));
        }
    }

    private static Dictionary<string, int> RunWorker(string job, CancellationToken token, IProgress<string> progress)
    {
        string jar = Path.Combine(job, EngineName);
        // Copy before verifying and keep the verified copy open. Never launch from
        // the optional package directory or load dependencies from a game directory.
        string path = EnginePath;
        LauncherDiscovery.NoLinks(path);
        using (var input = File.OpenRead(path))
        using (var output = new FileStream(jar, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            if (input.Length != EngineSize) throw new InvalidDataException(I18nCore.Tr("转换组件校验失败，请重新安装组件"));
            input.CopyTo(output);
        }
        using var held = File.OpenRead(jar);
        Verify(held);
        var start = new ProcessStartInfo(Runtime() ?? throw new IOException(I18nCore.Tr("需要系统安装的 Java 17 或更高版本。")))
        {
            WorkingDirectory = job, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment.Clear();
        start.Environment["HOME"] = job;
        start.Environment["TEMP"] = start.Environment["TMP"] = job;
        start.Environment["LANG"] = "C.UTF-8";
        if (OperatingSystem.IsWindows()) start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (string arg in new[] { "-Duser.home=" + job, "-Djava.io.tmpdir=" + job, "-Dfile.encoding=UTF-8",
                     "-Duser.language=en", "-Duser.country=US", "-XX:ActiveProcessorCount=2", "-Xmx1536m",
                     "-jar", EngineName, "-i", "input", "-o", "output", "-f", "JAVA_1_21_10" })
            start.ArgumentList.Add(arg);
        var warnings = new Dictionary<string, int>();
        bool completed = false;
        // No raw CLI output goes into a user's world or the UI. Bound each line
        // even if a malformed mapping produces very long diagnostics.
        async Task Drain(StreamReader reader, bool stderr)
        {
            var line = new StringBuilder();
            char[] buffer = new char[4096];
            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] != '\n')
                    {
                        if (line.Length < 256) line.Append(buffer[i]);
                        continue;
                    }
                    string msg = line.ToString().Trim();
                    line.Clear();
                    if (!stderr && msg.StartsWith("Conversion complete!", StringComparison.Ordinal)) completed = true;
                    else if (!stderr && msg.EndsWith('%') && double.TryParse(msg[..^1], NumberStyles.AllowDecimalPoint,
                             CultureInfo.InvariantCulture, out var pct) && pct >= 0 && pct <= 100)
                        progress?.Report(I18nCore.Tr("正在转换：") + msg);
                    else if (msg.StartsWith("Missing ", StringComparison.Ordinal) || (stderr && msg.Length != 0))
                    {
                        string category = new[] { "entity", "block", "item", "biome" }.FirstOrDefault(
                            key => msg.StartsWith("Missing " + key + " mapping", StringComparison.Ordinal)) ?? "other";
                        lock (warnings) warnings[category] = warnings.GetValueOrDefault(category) + 1;
                    }
                }
        }
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException(I18nCore.Tr("转换进程启动失败"));
        var stdout = Drain(process.StandardOutput, false);
        var stderr = Drain(process.StandardError, true);
        try
        {
            var watch = Stopwatch.StartNew();
            while (!process.WaitForExit(100))
            {
                token.ThrowIfCancellationRequested();
                if (watch.Elapsed > TimeSpan.FromHours(4)) throw new TimeoutException(I18nCore.Tr("转换超时，原存档已保留。"));
                if (stdout.IsFaulted || stderr.IsFaulted) throw new IOException(I18nCore.Tr("读取转换结果失败"));
            }
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(); }
            Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
        }
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || !completed)
            throw new IOException(I18nCore.Tr("本地转换未完成，请检查世界格式和可用内存。原存档未修改。"));
        return warnings;
    }
}
