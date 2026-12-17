using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static partial class ContentExport
{
    public static string DefaultExportDir() => PreferredExportDir(CatalogExportPlan.Require().Remember);

    public static string RememberExportDir(object path)
    {
        var plan = CatalogExportPlan.Require();
        var folder = new PPath(Py.AsStr(path, "__fspath__"));
        if (!folder.IsDir()) return PreferredExportDir(plan.Remember);
        if (plan.Remember)
        {
            Config.CONFIG.Set("export_dir", folder.ToString());
            Config.CONFIG.Save();
        }
        return folder.ToString();
    }

    public static string ExportOne(Instance instance, object kind, object name, object dest_dir = null, object version = null)
    {
        using var lease = CompositionHost.Current.Acquire(CatalogExportPlan.Capability);
        var plan = CatalogExportPlan.Require();
        string folder = Py.Truthy(dest_dir) ? new PPath(Py.Str(dest_dir)).ToString() : PreferredExportDir(plan.Remember);
        return Export(instance, kind, name, folder, version, plan);
    }

    public static PyDict ExportMany(Instance instance, object kind, object names, object dest_dir = null, object version = null)
    {
        using var lease = CompositionHost.Current.Acquire(CatalogExportPlan.Capability);
        var plan = CatalogExportPlan.Require();
        string folder = Py.Truthy(dest_dir) ? new PPath(Py.Str(dest_dir)).ToString() : PreferredExportDir(plan.Remember);
        IEnumerable<object> items = !Py.Truthy(names) ? Array.Empty<object>() : names switch
        {
            string single => new object[] { single },
            List<object> list => list,
            PyDict dict => dict.Keys.Cast<object>(),
            _ => throw new TypeError("'" + Py.TypeName(names) + "' object is not iterable")
        };
        var exported = new List<object>();
        var failed = new List<object>();
        foreach (object item in plan.Batch(items))
        {
            try { exported.Add(Export(instance, kind, item, folder, version, plan)); }
            catch (Exception ex) { failed.Add(PyDict.Of("name", Py.Str(item), "error", Py.ExcStr(ex))); }
        }
        return PyDict.Of("dir", folder, "exported", exported, "failed", failed);
    }

    private static string Export(Instance instance, object kind, object name, string folder, object version, CatalogExportPlan plan)
    {
        string source = PPath.Abs(SourcePath(instance, kind, name, version));
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new ExportError("不能导出链接文件。");
        bool directory = Directory.Exists(source);
        string output = Path.GetFullPath(PPath.Abs(folder));
        if (directory && (output + Path.DirectorySeparatorChar).StartsWith(source + Path.DirectorySeparatorChar,
            Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ExportError("不能把导出文件放入正在导出的目录内。");

        var result = plan.Choose((string)kind, Path.GetFileName(source), directory);
        Directory.CreateDirectory(output);
        // The provider can select packaging and a short label, never a destination or overwrite.
        string final = Path.Combine(output, result.Name);
        for (int index = 2; File.Exists(final) || Directory.Exists(final); index++)
            final = Path.Combine(output, plan.Numbered(result.Name, index));

        string temp = Path.Combine(output, ".tipcl-" + Guid.NewGuid().ToString("N") + (result.Zip ? ".zip" : ".part"));
        try
        {
            if (kind is "world") Saves.ExportSave(instance, name, temp, version);
            else if (result.Zip) Archive(temp, source, directory);
            else File.Copy(source, temp);
            File.Move(temp, final);
            return PPath.Join(folder, Path.GetFileName(final));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static void Archive(string output, string source, bool directory)
    {
        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        Write(source, directory ? "" : Path.GetFileName(source), directory);

        void Write(string path, string entry, bool isDirectory)
        {
            if (isDirectory)
            {
                foreach (string child in Directory.EnumerateFileSystemEntries(path).OrderBy(x => x, StringComparer.Ordinal))
                {
                    var attributes = File.GetAttributes(child);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new ExportError("导出目录包含链接。");
                    bool subfolder = (attributes & FileAttributes.Directory) != 0;
                    string nested = entry + Path.GetFileName(child) + (subfolder ? "/" : "");
                    if (subfolder) zip.CreateEntry(nested).LastWriteTime = Time(child);
                    Write(child, nested, subfolder);
                }
                return;
            }
            var member = zip.CreateEntry(entry, CompressionLevel.Optimal);
            member.LastWriteTime = Time(path);
            using var input = File.OpenRead(path);
            using var target = member.Open();
            input.CopyTo(target);
        }

        static DateTime Time(string path)
        {
            var time = File.GetLastWriteTime(path);
            return time.Year < 1980 ? new DateTime(1980, 1, 1) : time;
        }
    }
}
