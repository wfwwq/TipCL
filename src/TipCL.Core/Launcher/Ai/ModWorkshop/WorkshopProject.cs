// AI-workshop：模组工程骨架（Fabric / Forge / NeoForge）与产物校验。 // i18n:ignore-file(错误与工具结果给模型看)
//
// 模板不是凭空写的：每个加载器都按官方 MDK 的 build 脚本结构裁剪到「能编出一个空模组」的最小集，
// 版本变量全部来自 WorkshopMatrix（不查最新、不猜）。模型随后用 fs_write 改 src/ 下的 Java 与资源。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>脚手架与产物校验（纯文件操作，不联网、不跑进程）。</summary>
public static class WorkshopProject
{
    public static readonly Regex ModIdRx = new("^[a-z][a-z0-9_]{1,63}$", RegexOptions.CultureInvariant);

    /// <summary>工程里那份元信息的文件名。</summary>
    public const string MetaFile = ".workshop.json";

    /// <summary>生成工程骨架；dir 必须已存在且为空（调用方负责校验它在工坊目录下）。</summary>
    public static List<string> Scaffold(string dir, WorkshopCombo combo, string modId, string modName, string description)
    {
        if (!ModIdRx.IsMatch(modId))
        {
            throw new ValueError("mod_id 只能用小写字母、数字和下划线，且以字母开头（2–64 位）");
        }
        string pkg = "com.example." + modId;
        string pkgDir = Path.Combine(dir, "src", "main", "java", "com", "example", modId);
        string resDir = Path.Combine(dir, "src", "main", "resources");
        Directory.CreateDirectory(pkgDir);
        Directory.CreateDirectory(resDir);
        var files = new List<string>();

        void Write(string rel, string text)
        {
            string path = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text.Replace("\r\n", "\n"), new System.Text.UTF8Encoding(false));
            files.Add(path);
        }

        switch (combo.Loader)
        {
            case "fabric":
                Write("build.gradle", FabricBuildGradle(combo));
                Write("gradle.properties", GradleProperties(combo, modId, modName));
                Write("settings.gradle", SettingsGradle(combo, modId));
                Write("src/main/java/com/example/" + modId + "/ExampleMod.java", FabricModJava(pkg, modId, modName));
                Write("src/main/resources/fabric.mod.json", FabricModJson(combo, modId, modName, description, pkg));
                break;
            case "forge":
                Write("build.gradle", ForgeBuildGradle(combo, modId));
                Write("gradle.properties", GradleProperties(combo, modId, modName));
                Write("settings.gradle", SettingsGradle(combo, modId));
                Write("src/main/java/com/example/" + modId + "/ExampleMod.java", ForgeModJava(pkg, modId, modName, neo: false));
                Write("src/main/resources/META-INF/mods.toml", ForgeModsToml(combo, modId, modName, description));
                break;
            case "neoforge":
                Write("build.gradle", NeoForgeBuildGradle(combo, modId));
                Write("gradle.properties", GradleProperties(combo, modId, modName));
                Write("settings.gradle", SettingsGradle(combo, modId));
                Write("src/main/java/com/example/" + modId + "/ExampleMod.java", ForgeModJava(pkg, modId, modName, neo: true));
                Write("src/main/resources/META-INF/neoforge.mods.toml", NeoForgeModsToml(combo, modId, modName, description));
                break;
            default:
                throw new ValueError("不支持的加载器: " + combo.Loader);
        }

        Utils.WriteJson(Path.Combine(dir, MetaFile), PyDict.Of(
            "mod_id", modId,
            "name", modName,
            "description", description,
            "loader", combo.Loader,
            "mc_version", combo.Mc,
            "created_at", DateTime.UtcNow.ToString("o")));
        files.Add(Path.Combine(dir, MetaFile));
        return files;
    }

    public static PyDict ReadMeta(string dir)
    {
        string path = Path.Combine(dir, MetaFile);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("工程缺少 " + MetaFile + "，不是工坊建的工程");
        }
        return Utils.ReadJson(path) as PyDict ?? throw new ValueError("工程的 " + MetaFile + " 不是对象");
    }

    /// <summary>build/libs 里最新的那个可用 jar（排除 sources / javadoc / dev）；没编出来返回 null。</summary>
    public static string? FindBuiltJar(string dir)
    {
        string libs = Path.Combine(dir, "build", "libs");
        if (!Directory.Exists(libs))
        {
            return null;
        }
        return Directory.GetFiles(libs, "*.jar")
            .Where(p => !p.Contains("-sources", StringComparison.OrdinalIgnoreCase)
                        && !p.Contains("-javadoc", StringComparison.OrdinalIgnoreCase)
                        && !p.Contains("-dev", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    /// <summary>产物必须是带加载器元数据的合法 zip，否则装进实例也只会让游戏崩。</summary>
    public static (bool Ok, string Why) VerifyJar(string jarPath, string loader)
    {
        if (!File.Exists(jarPath))
        {
            return (false, "产物不存在");
        }
        try
        {
            using ZipArchive zip = ZipFile.OpenRead(jarPath);
            var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string expected = loader switch
            {
                "fabric" => "fabric.mod.json",
                "forge" => "META-INF/mods.toml",
                "neoforge" => "META-INF/neoforge.mods.toml",
                _ => "",
            };
            bool hasMeta = loader switch
            {
                "fabric" => names.Contains("fabric.mod.json"),
                "forge" => names.Contains("META-INF/mods.toml"),
                "neoforge" => names.Contains("META-INF/neoforge.mods.toml") || names.Contains("META-INF/mods.toml"),
                _ => false,
            };
            if (!hasMeta)
            {
                return (false, "jar 里没有 " + loader + " 需要的模组元数据（" + expected + "）");
            }
            if (!names.Any(n => n.EndsWith(".class", StringComparison.OrdinalIgnoreCase)))
            {
                return (false, "jar 里没有编译后的 class");
            }
            return (true, "");
        }
        catch (InvalidDataException)
        {
            return (false, "不是合法的 jar/zip");
        }
    }

    // ─────────────────────────────── 模板 ───────────────────────────────

    /// <summary>
    /// pluginManagement 必须显式写：Gradle 默认只查 Plugin Portal，而 loom / ForgeGradle / ModDevGradle
    /// 都不在那里 —— 少了这段，构建会在第 2 行报 UnknownPluginException（实测踩过一次）。
    /// </summary>
    private static string SettingsGradle(WorkshopCombo combo, string modId)
    {
        string repo = combo.Loader switch
        {
            "fabric" => "maven { name = 'Fabric'; url = 'https://maven.fabricmc.net/' }",
            "forge" => "maven { name = 'MinecraftForge'; url = 'https://maven.minecraftforge.net/' }",
            "neoforge" => "maven { name = 'NeoForged'; url = 'https://maven.neoforged.net/releases' }",
            _ => "",
        };
        return "pluginManagement {\n    repositories {\n        " + repo +
               "\n        mavenCentral()\n        gradlePluginPortal()\n    }\n}\n\n" +
               "rootProject.name = '" + modId + "'\n";
    }

    private static string GradleProperties(WorkshopCombo combo, string modId, string name) =>
        """
        org.gradle.jvmargs=-Xmx1G
        org.gradle.daemon=false
        org.gradle.parallel=false
        mod_id=__MOD_ID__
        mod_name=__MOD_NAME__
        mod_version=1.0.0
        maven_group=com.example
        archives_base_name=__MOD_ID__
        minecraft_version=__MC__
        loader_version=__LOADER__
        forge_version=__LOADER__
        neoforge_version=__LOADER__
        """.Replace("__MOD_ID__", modId).Replace("__MOD_NAME__", name)
            .Replace("__MC__", combo.Mc).Replace("__LOADER__", combo.LoaderVersion) + "\n";

    private static string FabricBuildGradle(WorkshopCombo combo) =>
        """
        plugins {
            id 'fabric-loom' version '__PLUGIN__'
            id 'maven-publish'
        }

        version = project.mod_version
        group = project.maven_group

        base {
            archivesName = project.archives_base_name
        }

        repositories {
            maven { name = 'Fabric'; url = 'https://maven.fabricmc.net/' }
            mavenCentral()
        }

        dependencies {
            minecraft "com.mojang:minecraft:${project.minecraft_version}"
            mappings loom.officialMojangMappings()
            modImplementation "net.fabricmc:fabric-loader:${project.loader_version}"
        }

        tasks.withType(JavaCompile).configureEach {
            it.options.release = __JAVA__
        }

        java {
            withSourcesJar()
            sourceCompatibility = JavaVersion.VERSION___JAVA__
            targetCompatibility = JavaVersion.VERSION___JAVA__
        }
        """.Replace("__PLUGIN__", combo.TemplateApiVersion).Replace("__JAVA__", combo.JavaMajor.ToString()) + "\n";

    private static string ForgeBuildGradle(WorkshopCombo combo, string modId) =>
        """
        plugins {
            id 'eclipse'
            id 'idea'
            id 'maven-publish'
            id 'net.minecraftforge.gradle' version '__PLUGIN__'
        }

        version = mod_version
        group = maven_group

        base {
            archivesName = mod_id
        }

        java.toolchain.languageVersion = JavaLanguageVersion.of(__JAVA__)

        minecraft {
            mappings channel: 'official', version: minecraft_version
            copyIdeResources = true
            runs {
                client {
                    workingDirectory project.file('run')
                    property 'forge.logging.markers', 'REGISTRIES'
                    property 'forge.logging.console.level', 'debug'
                    mods {
                        "__MOD_ID__" {
                            source sourceSets.main
                        }
                    }
                }
            }
        }

        repositories {
            maven { name = 'MinecraftForge'; url = 'https://maven.minecraftforge.net/' }
        }

        dependencies {
            minecraft "net.minecraftforge:forge:${minecraft_version}-${forge_version}"
        }
        """.Replace("__PLUGIN__", combo.TemplateApiVersion)
            .Replace("__JAVA__", combo.JavaMajor.ToString())
            .Replace("__MOD_ID__", modId) + "\n";

    private static string NeoForgeBuildGradle(WorkshopCombo combo, string modId) =>
        """
        plugins {
            id 'java-library'
            id 'eclipse'
            id 'idea'
            id 'net.neoforged.moddev' version '__PLUGIN__'
        }

        version = mod_version
        group = maven_group

        base {
            archivesName = mod_id
        }

        java.toolchain.languageVersion = JavaLanguageVersion.of(__JAVA__)

        neoForge {
            version = neoforge_version
            runs {
                client {
                    client()
                }
                server {
                    server()
                }
            }
            mods {
                "__MOD_ID__" {
                    sourceSet sourceSets.main
                }
            }
        }
        """.Replace("__PLUGIN__", combo.TemplateApiVersion)
            .Replace("__JAVA__", combo.JavaMajor.ToString())
            .Replace("__MOD_ID__", modId) + "\n";

    private static string FabricModJava(string pkg, string modId, string name) =>
        """
        package __PKG__;

        import net.fabricmc.api.ModInitializer;
        import org.slf4j.Logger;
        import org.slf4j.LoggerFactory;

        public class ExampleMod implements ModInitializer {
            public static final String MOD_ID = "__MOD_ID__";
            public static final Logger LOGGER = LoggerFactory.getLogger(MOD_ID);

            @Override
            public void onInitialize() {
                LOGGER.info("{} loaded", "__NAME__");
            }
        }
        """.Replace("__PKG__", pkg).Replace("__MOD_ID__", modId).Replace("__NAME__", name) + "\n";

    private static string ForgeModJava(string pkg, string modId, string name, bool neo)
    {
        string annotation = neo ? "net.neoforged.fml.common.Mod" : "net.minecraftforge.fml.common.Mod";
        return """
        package __PKG__;

        import __ANNOTATION__;

        @Mod(ExampleMod.MOD_ID)
        public class ExampleMod {
            public static final String MOD_ID = "__MOD_ID__";

            public ExampleMod() {
            }
        }
        """.Replace("__PKG__", pkg).Replace("__ANNOTATION__", annotation)
            .Replace("__MOD_ID__", modId).Replace("__NAME__", name) + "\n";
    }

    private static string FabricModJson(WorkshopCombo combo, string modId, string name, string description, string pkg) =>
        """
        {
          "schemaVersion": 1,
          "id": "__MOD_ID__",
          "version": "1.0.0",
          "name": "__NAME__",
          "description": __DESC__,
          "license": "MIT",
          "environment": "*",
          "entrypoints": {
            "main": [
              "__PKG__.ExampleMod"
            ]
          },
          "depends": {
            "fabricloader": ">=0.15.0",
            "minecraft": "~__MC__",
            "java": ">=__JAVA__"
          }
        }
        """.Replace("__MOD_ID__", modId).Replace("__NAME__", name)
            .Replace("__DESC__", JsonString(description)).Replace("__PKG__", pkg)
            .Replace("__MC__", combo.Mc).Replace("__JAVA__", combo.JavaMajor.ToString()) + "\n";

    private static string ForgeModsToml(WorkshopCombo combo, string modId, string name, string description) =>
        """
        modLoader = "javafml"
        loaderVersion = "[__LOADER_MAJOR__,)"
        license = "MIT"

        [[mods]]
        modId = "__MOD_ID__"
        version = "1.0.0"
        displayName = "__NAME__"
        description = '''__DESC__'''

        [[dependencies.__MOD_ID__]]
        modId = "forge"
        mandatory = true
        versionRange = "[__LOADER_MAJOR__,)"
        ordering = "NONE"
        side = "BOTH"

        [[dependencies.__MOD_ID__]]
        modId = "minecraft"
        mandatory = true
        versionRange = "[__MC__,__MC_NEXT__)"
        ordering = "NONE"
        side = "BOTH"
        """.Replace("__MOD_ID__", modId).Replace("__NAME__", TOML(name)).Replace("__DESC__", TOML(description))
            .Replace("__LOADER_MAJOR__", combo.LoaderVersion.Split('.')[0])
            .Replace("__MC_NEXT__", NextMinor(combo.Mc)).Replace("__MC__", combo.Mc) + "\n";

    private static string NeoForgeModsToml(WorkshopCombo combo, string modId, string name, string description) =>
        """
        modLoader = "javafml"
        loaderVersion = "[4,)"
        license = "MIT"

        [[mods]]
        modId = "__MOD_ID__"
        version = "1.0.0"
        displayName = "__NAME__"
        description = '''__DESC__'''

        [[dependencies.__MOD_ID__]]
        modId = "neoforge"
        type = "required"
        versionRange = "[__LOADER_MAJOR__,)"
        ordering = "NONE"
        side = "BOTH"

        [[dependencies.__MOD_ID__]]
        modId = "minecraft"
        type = "required"
        versionRange = "[__MC__,__MC_NEXT__)"
        ordering = "NONE"
        side = "BOTH"
        """.Replace("__MOD_ID__", modId).Replace("__NAME__", TOML(name)).Replace("__DESC__", TOML(description))
            .Replace("__LOADER_MAJOR__", combo.LoaderVersion)
            .Replace("__MC_NEXT__", NextMinor(combo.Mc)).Replace("__MC__", combo.Mc) + "\n";

    private static string NextMinor(string mc)
    {
        string[] parts = mc.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[1], out int minor))
        {
            return parts[0] + "." + (minor + 1);
        }
        return mc;
    }

    private static string JsonString(string text) =>
        "\"" + (text ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string TOML(string text) =>
        (text ?? "").Replace("'''", "''").Replace("\r", "").Replace("\n", " ");
}
