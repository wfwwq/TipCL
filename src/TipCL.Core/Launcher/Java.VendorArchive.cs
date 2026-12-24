using System;
using System.IO;
using System.Threading;

namespace TipCL.Core.Launcher;

public static partial class Java
{
	private const string VendorStagePrefix = ".tipcl-java-install-";

	// Downloads and validation are private to this attempt. Only the short directory
	// swap is serialized, including when two launcher processes finish concurrently.
	private static string InstallVendorArchive(string target, string suffix, string vendor, string label,
		long major, string arch, bool force, Action<string> prepareArchive)
	{
		long? detectedMajor = null;
		return InstallStagedRuntime(target, force, (job, payload) =>
		{
			string archive = Path.Combine(job, "package" + suffix);
			prepareArchive(archive);
			DownloadManager.ExtractArchive(archive, payload);
			string exe = Utils.FindExecutable(payload);
			if (exe == null)
				throw new DownloadError(label + " Java " + major + " 解压后未找到 java 可执行文件");
			detectedMajor = GetJavaMajor(exe);
			lock (_MAJOR_LOCK) _MAJOR_CACHE.Remove(exe); // the private path will never be reused
			Utils.WriteJson(Path.Combine(payload, "runtime.meta.json"), PyDict.Of("kind", vendor,
				"name", label + " Java " + major + " (" + arch + ")", "version", major.ToString(),
				"major", MajorObj(detectedMajor), "arch", arch));
			return exe;
		}, () =>
		{
			// First-time installs retain foreign-architecture support.
			if (detectedMajor != major)
				throw new DownloadError(label + " Java " + major + ": " +
					"解压后的 Java 版本无法确认或不匹配；已保留原有运行时。");
		});
	}

	private static string InstallStagedRuntime(string target, bool force,
		Func<string, string, string> prepare, Action checkReplacement)
	{
		string targetPath = Utils.AbsPath(target);
		string job = Path.Combine(Path.GetDirectoryName(targetPath), VendorStagePrefix + Guid.NewGuid().ToString("N"));
		string payload = Path.Combine(job, "runtime");
		string previous = Path.Combine(job, "previous");
		bool preservePrevious = false;
		try
		{
			Directory.CreateDirectory(payload);
			string exe = prepare(job, payload);
			if (exe == null) return null;
			string rel = new PPath(exe).RelativeTo(payload).ToString();

			using var gate = new Mutex(false, "TipCL.JavaVendor.Publish.v1");
			try { gate.WaitOne(); } catch (AbandonedMutexException) { }
			try
			{
				if (Directory.Exists(targetPath))
				{
					string existing = Utils.FindExecutable(target);
					if (existing != null)
					{
						if (!force) return existing;
						checkReplacement?.Invoke();
					}
					Directory.Move(targetPath, previous);
					preservePrevious = true;
				}
				try { Directory.Move(payload, targetPath); }
				catch
				{
					if (preservePrevious) Directory.Move(previous, targetPath);
					preservePrevious = false;
					throw;
				}
				preservePrevious = false;
			}
			finally { gate.ReleaseMutex(); }
			ResetCaches();
			return PPath.Join(target, rel);
		}
		finally
		{
			// If a rollback itself failed, never delete the only remaining old copy.
			if (!preservePrevious) Utils.RemoveTree(job);
		}
	}
}
