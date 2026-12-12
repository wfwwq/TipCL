using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using TipCL.Core.Plugins;

namespace TipCL.Extensions;

/// <summary>Local wall clock, not elapsed UTC hours. Both intervals include their start.</summary>
internal sealed class TimedSchedule
{
    internal readonly bool Enabled;
    internal readonly int Day;
    internal readonly int Night;
    internal static readonly TimedSchedule Default = new(false, "07:00", "19:00");

    internal TimedSchedule(bool enabled, string day, string night)
    {
        Day = Parse(day);
        Night = Parse(night);
        if (Day == Night) throw new FormatException();
        Enabled = enabled;
    }

    private static int Parse(string text)
    {
        if (!DateTime.TryParseExact(text?.Trim(), "HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.NoCurrentDateDefault, out var time)) throw new FormatException();
        return time.Hour * 60 + time.Minute;
    }

    internal static string Clock(int minute) =>
        TimeSpan.FromMinutes(minute).ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    internal bool IsDay(DateTime local)
    {
        int minute = local.Hour * 60 + local.Minute;
        return Day < Night ? minute >= Day && minute < Night : minute >= Day || minute < Night;
    }
}

/// <summary>Only a fixed schedule and two normalized PNG copies, never paths from a manifest.</summary>
internal sealed class TimedFiles
{
    private readonly string _root;
    internal TimedFiles(string home) => _root = Path.GetFullPath(home);

    private string FilePath(string filename, bool create = false)
    {
        string dir = _root;
        foreach (string child in new[] { "wallpapers", "timed" })
        {
            dir = Path.Combine(dir, child);
            if (create) Directory.CreateDirectory(dir);
            if (Directory.Exists(dir)) LocalImage.RejectLink(dir);
        }
        var path = Path.Combine(dir, filename);
        if (File.Exists(path)) LocalImage.RejectLink(path);
        return path;
    }

    internal TimedSchedule Read()
    {
        string path = FilePath("schedule.json");
        if (!File.Exists(path)) return TimedSchedule.Default;
        using var json = JsonDocument.Parse(LocalImage.ReadBounded(path, 2048));
        var root = json.RootElement;
        if (root.GetProperty("version").GetInt32() != 1) throw new InvalidDataException();
        return new TimedSchedule(root.GetProperty("enabled").GetBoolean(),
            root.GetProperty("day").GetString(), root.GetProperty("night").GetString());
    }

    internal void Save(TimedSchedule schedule) =>
        ExtensionPackStore.WriteAtomic(FilePath("schedule.json", create: true), JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, enabled = schedule.Enabled,
            day = TimedSchedule.Clock(schedule.Day), night = TimedSchedule.Clock(schedule.Night)
        }));

    private static string ImageName(bool day) => day ? "day.png" : "night.png";

    internal byte[]? ReadPicture(bool day)
    {
        string path = FilePath(ImageName(day));
        if (!File.Exists(path)) return null;
        byte[] data = LocalImage.ReadBounded(path, LocalImage.MaxBytes);
        LocalImage.Dimensions(data, png: true);
        return data;
    }

    internal void SetPicture(bool day, byte[]? normalized)
    {
        if (normalized == null)
        {
            string path = FilePath(ImageName(day));
            if (File.Exists(path)) File.Delete(path); // Only the copy owned by this extension.
            return;
        }
        LocalImage.Dimensions(normalized, png: true);
        ExtensionPackStore.WriteAtomic(FilePath(ImageName(day), create: true), normalized);
    }
}
