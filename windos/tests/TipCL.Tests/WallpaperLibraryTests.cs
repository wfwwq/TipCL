using System;
using System.IO;
using System.Reflection;
using TipCL.Core;
using Xunit;

namespace TipCL.Tests;

public sealed class WallpaperLibraryTests
{
    [Fact]
    public void SameNameAndLengthDifferentImagesCreateSeparateLibraryEntries()
    {
        const string name = "sample.png";
        byte[] red = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEElEQVR4nGN4pqEBRAwQCgAk7gTZtD5IKgAAAABJRU5ErkJggg==");
        byte[] blue = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEElEQVR4nGOQs3kGRAwQCgAf7gUBNWb4YgAAAABJRU5ErkJggg==");
        Assert.Equal(red.Length, blue.Length);
        Assert.NotEqual(red, blue);
        using var home = new TestHome();
        string first = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir, "first")).FullName, name);
        string second = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir, "second")).FullName, name);
        string library = Path.Combine(home.Dir, "wallpapers");
        File.WriteAllBytes(first, red);
        File.WriteAllBytes(second, blue);
        // The WPF test host can exercise the non-visual production path without exposing it as a public API.
        var implementation = typeof(BackendApi).Assembly.GetType("TipCL.Services.WallpaperLibrary", throwOnError: true)!;
        var import = implementation.GetMethod("Import", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, string, string>>();
        string firstImport = import(library, first);
        string secondImport = import(library, second);
        Assert.Equal(Path.Combine(library, name), firstImport);
        Assert.Equal(Path.Combine(library, "sample (2).png"), secondImport);
        Assert.Equal(red, File.ReadAllBytes(firstImport));
        Assert.Equal(blue, File.ReadAllBytes(secondImport));
        Assert.Equal(secondImport, import(library, second));
        Assert.Equal(secondImport, import(library, secondImport));
        Assert.Equal(2, Directory.GetFiles(library).Length);
        Assert.Equal(red, File.ReadAllBytes(first));
        Assert.Equal(blue, File.ReadAllBytes(second));
    }
}
