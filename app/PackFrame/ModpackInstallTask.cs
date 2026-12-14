using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PackFrame;

public sealed class ModpackInstallTask
{
    public int SchemaVersion { get; set; } = 1;
    public string PackId { get; set; } = string.Empty;
    public long? Revision { get; set; }
    public string? PackSource { get; set; }
    public string Target { get; set; } = "new";
    public bool UseSteamCmd { get; set; }
    public bool SkipModsDownload { get; set; }
    public bool SkipWorkshopDownload { get; set; }
    public string CurrentStep { get; set; } = "read-list";
    public string CurrentStatus { get; set; } = string.Empty;
    public long UpdatedAtUtcTicks { get; set; }
    public string? ArchiveUri { get; set; }
    public string? ArchivePath { get; set; }
    public long ArchiveBytes { get; set; }
    public long? ArchiveExpectedBytes { get; set; }
    public string? ArchiveETag { get; set; }
    public string? CollectionId { get; set; }
    public bool CollectionIsCollection { get; set; }
    public int? NewlySubscribedCount { get; set; }
    public string[] CollectionItems { get; set; } = Array.Empty<string>();
    public string[] WorkshopItems { get; set; } = Array.Empty<string>();
    public string[] CompletedSteps { get; set; } = Array.Empty<string>();
    public string[] CompletedConfigFiles { get; set; } = Array.Empty<string>();
}

internal static class ModpackInstallTaskStore
{
    internal static void Delete(string packRoot, string? packId, long? revision) =>
        FileTransactions.TryDeleteDirectory(GetDirectory(packRoot, packId, revision));

    internal static string GetDirectory(string packRoot, string? packId, long? revision = null)
    {
        var key = (string.IsNullOrWhiteSpace(packId) ? "pack" : packId.Trim()) + "|" + (revision?.ToString() ?? "0");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
            .ToLowerInvariant()[..16];
        return Path.Combine(packRoot, "runtime", "modpack-tasks", hash);
    }

    internal static string GetStagingRoot(string packRoot, string? packId, long? revision = null) =>
        Path.Combine(packRoot, "runtime", "install-" + SafeName(packId) + "-" + (revision?.ToString() ?? "0"));

    private static string SafeName(string? value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "pack" : value.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars()) text = text.Replace(invalid, '_');
        return text.Length > 48 ? text[..48] : text;
    }

    internal static ModpackInstallTask? Load(string packRoot, string? packId, long? revision = null)
    {
        var path = Path.Combine(GetDirectory(packRoot, packId, revision), "task.json");
        try
        {
            if (!File.Exists(path)) return null;
            var task = JsonSerializer.Deserialize(
                File.ReadAllText(path), PackFrameJsonContext.Default.ModpackInstallTask);
            if (task is null || task.SchemaVersion != 1 ||
                !string.Equals(task.PackId, packId, StringComparison.Ordinal)) return null;

            var taskDirectory = GetDirectory(packRoot, packId, revision);
            if (!string.IsNullOrWhiteSpace(task.ArchivePath))
            {
                var archive = Path.GetFullPath(task.ArchivePath);
                var downloadsDirectory = Path.GetFullPath(Path.Combine(taskDirectory, "downloads")) + Path.DirectorySeparatorChar;
                if (!archive.StartsWith(downloadsDirectory,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    task.ArchivePath = null;
                else if (File.Exists(archive))
                    task.ArchiveBytes = new FileInfo(archive).Length;
                else
                    task.ArchiveBytes = 0;
            }
            return task;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static void Save(string packRoot, ModpackInstallTask task)
    {
        task.UpdatedAtUtcTicks = DateTime.UtcNow.Ticks;
        var directory = GetDirectory(packRoot, task.PackId, task.Revision);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "task.json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary,
            JsonSerializer.Serialize(task, PackFrameJsonContext.Default.ModpackInstallTask));
        File.Move(temporary, path, overwrite: true);
    }
}
