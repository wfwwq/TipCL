using System;
using System.IO;
using System.IO.Compression;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Sync;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class WorldImportInUseTests
{
    [Theory]
    [InlineData("level.dat")]
    [InlineData("Level.DAT")]
    public void ImportedZipPublishesTheRecognizedLevelFileWithThePortableGameName(string archived)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-world-case-").FullName;
        try
        {
            string archive = Path.Combine(root, "map.zip");
            var data = new TipCL.Core.Launcher.Rollback.Nbt.NbtCompound().Set("LevelName",new TipCL.Core.Launcher.Rollback.Nbt.NbtString("Harbor"));
            var bytes = TipCL.Core.Launcher.Rollback.Nbt.NbtIo.WriteGzip(new TipCL.Core.Launcher.Rollback.Nbt.NbtCompound().Set("Data",data));
            using (var zip=System.IO.Compression.ZipFile.Open(archive,System.IO.Compression.ZipArchiveMode.Create))
            {
                using var output=zip.CreateEntry("Map/"+archived).Open();
                output.Write(bytes,0,bytes.Length);
            }
            string result=SaveManager.Import(archive,Path.Combine(root,"saves"));
            string level=Assert.Single(Directory.GetFiles(result));
            Assert.Equal("level.dat",Path.GetFileName(level));
            Assert.Equal(bytes,File.ReadAllBytes(level));
            Assert.True(SaveManager.LooksLikeWorld(result));
            Assert.Equal("Harbor",SaveManager.Describe(root,"Map").LevelName);
        }
        finally {Directory.Delete(root,true);}
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportWaitsForExistingWorldToCloseBeforeChangingAnyDestination(bool multiple)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("world-import") { path = home };
            string saves = Path.Combine(home, "saves");
            string existing = Directory.CreateDirectory(Path.Combine(saves, "Current")).FullName;
            string level = Path.Combine(existing, "level.dat");
            File.WriteAllText(level, "existing world");
            string other = Path.Combine(saves, "Other");
            string archive = Path.Combine(home, "Current.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                if (multiple)
                {
                    using var neighbor = new StreamWriter(zip.CreateEntry("Other/level.dat").Open());
                    neighbor.Write("separate world");
                }
                using var data = new StreamWriter(zip.CreateEntry(multiple ? "Current/level.dat" : "level.dat").Open());
                data.Write("replacement");
            }
            var selection = PyDict.Of("path", archive);
            using (new FileStream(Path.Combine(existing, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(WorldSessionLock.IsLocked(existing));
                Assert.ThrowsAny<IOException>(() => Worlds.InstallWorld(null!, selection, instance));
                Assert.Equal("existing world", File.ReadAllText(level));
                Assert.False(Directory.Exists(other));
                Assert.Empty(Directory.GetDirectories(saves, "*.bak-*"));
            }
            Worlds.InstallWorld(null!, selection, instance);
            Assert.Equal("replacement", File.ReadAllText(level));
            if (multiple) Assert.Equal("separate world", File.ReadAllText(Path.Combine(other, "level.dat")));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void SingleFileImportAlsoLeavesTheOpenWorldAlone()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("world-import") { path = home };
            string world = Directory.CreateDirectory(Path.Combine(home, "saves", "Current")).FullName;
            string source = Path.Combine(home, "Current.dat");
            File.WriteAllText(source, "new data");
            string existing = Path.Combine(world, "Current.dat");
            File.WriteAllText(existing, "original");
            var selection = PyDict.Of("path", source);
            using (new FileStream(Path.Combine(world, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(WorldSessionLock.IsLocked(world));
                Assert.ThrowsAny<IOException>(() => Worlds.InstallWorld(null!, selection, instance));
                Assert.Equal("original", File.ReadAllText(existing));
            }
            Worlds.InstallWorld(null!, selection, instance);
            Assert.Equal("new data", File.ReadAllText(existing));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void ReplacementKeepsOldRegionFilesOnlyInBackup()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("world-replace") { path = Path.Combine(home, "instance") };
            string saves = Path.Combine(instance.path, "saves");
            string world = Directory.CreateDirectory(Path.Combine(saves, "Moon")).FullName;
            string region = Directory.CreateDirectory(Path.Combine(world, "region")).FullName;
            File.WriteAllText(Path.Combine(world, "level.dat"), "old level");
            File.WriteAllText(Path.Combine(region, "old.mca"), "old region");
            string archive = Path.Combine(home, "Moon.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("level.dat").Open())) writer.Write("new level");
                using (var writer = new StreamWriter(zip.CreateEntry("region/new.mca").Open())) writer.Write("new region");
            }
            Worlds.InstallWorld(null!, PyDict.Of("path", archive), instance);
            Assert.False(File.Exists(Path.Combine(region, "old.mca")));
            Assert.Equal("new level", File.ReadAllText(Path.Combine(world, "level.dat")));
            Assert.Equal("new region", File.ReadAllText(Path.Combine(region, "new.mca")));
            string backup = Assert.Single(Directory.GetDirectories(saves, "Moon.bak-*"));
            Assert.Equal("old level", File.ReadAllText(Path.Combine(backup, "level.dat")));
            Assert.Equal("old region", File.ReadAllText(Path.Combine(backup, "region", "old.mca")));
        }
        finally { Directory.Delete(home, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopyDoesNotPublishAWorldThatIsOpenAtStartOrBecomesOpen(bool alreadyOpen)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "world")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "copies")).FullName;
            File.WriteAllText(Path.Combine(source, "level.dat"), "original data");
            string lockPath = Path.Combine(source, "session.lock");
            FileStream? session = null;
            void OpenWorld() => session ??= new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try
            {
                if (alreadyOpen) OpenWorld();
                Assert.ThrowsAny<IOException>(() => SaveManager.Copy(source, destination, "Clone",
                    progress: (_, _, _) => OpenWorld()));
                Assert.NotNull(session);
                Assert.True(WorldSessionLock.IsLocked(source));
                Assert.False(Directory.Exists(Path.Combine(destination, "Clone")));
                Assert.Empty(Directory.EnumerateDirectories(destination, ".tipcl-copy-*"));
                Assert.Equal("original data", File.ReadAllText(Path.Combine(source, "level.dat")));
            }
            finally { session?.Dispose(); }
            string copied = SaveManager.Copy(source, destination, "Clone");
            Assert.Equal("original data", File.ReadAllText(Path.Combine(copied, "level.dat")));
            Assert.False(File.Exists(Path.Combine(copied, "session.lock")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ZipPublicationRefusesAnInstanceOpenedDuringCompression(bool export)
    {
        string root=Directory.CreateTempSubdirectory("tipcl-active-archive-").FullName;
        try
        {
            var inst=new Instance("fixture") {path=root};
            string world=Directory.CreateDirectory(Path.Combine(root,"saves","Map")).FullName;
            string a=Path.Combine(world,"level.dat"),b=Path.Combine(world,"data.txt");
            File.WriteAllText(a,"before");File.WriteAllText(b,"before");
            string previous=Path.Combine(root,"Map.zip");
            if(export) File.WriteAllText(previous,"previous export");
            FileStream? session=null;
            void Update(string _,long count,long total)
            {
                if(count!=1 || session!=null)return;
                session=new FileStream(Path.Combine(world,"session.lock"), FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                File.WriteAllText(a,"after");File.WriteAllText(b,"after");
            }
            string Archive(Action<string,long,long>? cb)
                => export ? Saves.ExportSave(inst,"Map",previous,null,cb) : Py.S(Saves.BackupSave(inst,"Map",null,cb).Get("path"));
            try
            {
                var err=Record.Exception(()=>Archive(Update));
                Assert.NotNull(session);
                if(err==null)
                {
                    string published=export?previous:Directory.GetFiles(Saves.BackupsDir(inst),"*.zip")[0];
                    using var mixed=ZipFile.OpenRead(published);
                    string Read(string path){using var file=new StreamReader(mixed.GetEntry("Map/"+path)!.Open());return file.ReadToEnd();}
                    Assert.Fail("Published archive during live write: level="+Read("level.dat")+", data="+Read("data.txt"));
                }
                Assert.IsAssignableFrom<IOException>(err);
                if(export) Assert.Equal("previous export",File.ReadAllText(previous));
                else Assert.Empty(Directory.GetFiles(Saves.BackupsDir(inst),"*.zip"));
                Assert.Empty(Directory.GetFiles(export?root:Saves.BackupsDir(inst),"*.part"));
            }
            finally {session?.Dispose();}
            using var reopened=ZipFile.OpenRead(Archive(null));
            foreach(string entry in new[]{"Map/level.dat","Map/data.txt"})
            {using var file=new StreamReader(reopened.GetEntry(entry)!.Open()); Assert.Equal("after",file.ReadToEnd());}
        }
        finally{Directory.Delete(root,true);}
    }
}
