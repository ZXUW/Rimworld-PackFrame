using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace PackFrame;

public sealed class ModpackIndex
{
    public int SchemaVersion { get; set; } = 1;
    public List<ModpackEntry> Packs { get; set; } = new();
}

public sealed class ModpackEntry
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Summary { get; set; }
    public string? Image { get; set; }
    public string? File { get; set; }
    public string? GiteeFile { get; set; }
    public int ModCount { get; set; }
}

public sealed class ModpackDefinition
{
    public long? Revision { get; set; }
    public string? Version { get; set; }
    public string? Changelog { get; set; }
    public string? PackSource { get; set; }
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Author { get; set; }
    public string? Description { get; set; }
    public string? Image { get; set; }
    public string? GameVersion { get; set; }
    public string? WorkshopCollectionId { get; set; }
    public string? WorkshopUrl { get; set; }
    public string? ConfigBaseUrl { get; set; }
    public string? Repo { get; set; }
    public string? Ref { get; set; }
    public string? ModsArchive { get; set; }
    public string? ModsArchiveR2 { get; set; }
    public List<string> ConfigFiles { get; set; } = new();
    public List<ModpackMod> Mods { get; set; } = new();
    public List<string> PackageIds { get; set; } = new();
}

public sealed class ArchiveDownloadControl : IDisposable
{
    public bool PreferOss { get; private set; }
    internal CancellationTokenSource R2Cancellation { get; } = new();

    public void SwitchToOss()
    {
        PreferOss = true;
        R2Cancellation.Cancel();
    }

    public void Dispose() => R2Cancellation.Dispose();
}

public sealed class ModpackMod
{
    public string? Source { get; set; }
    public string? Name { get; set; }
    public string? WorkshopId { get; set; }
    public string? WorkshopUrl { get; set; }
    public string? PackageId { get; set; }
    public string? Repo { get; set; }
    public string? Asset { get; set; }
    public string? Tag { get; set; }
    public string? DownloadUrl { get; set; }
    public string? Path { get; set; }
}

public sealed record ModpackInstallResult(
    string Name,
    IReadOnlyList<string> PackageIds,
    int WorkshopCount,
    int GithubCount,
    int LocalCount,
    int UnresolvedWorkshopCount,
    string? ModsSourcePath,
    string? ConfigSourcePath,
    string? Id,
    string? ConfigBaseUrl,
    IReadOnlyList<string> ConfigFiles,
    bool SteamCmd,
    string? PackSource = null,
    long? Revision = null,
    string? Version = null,
    IReadOnlyList<string>? ReplacedModFolders = null,
    string? ModsArchiveName = null,
    IReadOnlyDictionary<string, string>? AppliedOverlays = null,
    bool SparseMods = false,
    IReadOnlyList<string>? SkippedStages = null
);

public static class ModpackService
{
    public const string GiteeIndexUrl =
        "https://gitee.com/zxuw/PackFrame-Modpacks/raw/main/index.json";
    public const string GitHubIndexUrl =
        "https://raw.githubusercontent.com/ZXUW/PackFrame-Modpacks/main/index.json";

    private const long MaxDownloadBytes = 4L * 1024 * 1024 * 1024;
    private static readonly TimeSpan DownloadIdleTimeout = TimeSpan.FromSeconds(120);

    private static readonly HttpClient Http = CreateHttpClient();

    // Downloads have no overall deadline; a stalled stream is caught by the idle timeout instead.
    internal static readonly HttpClient DownloadHttp = CreateDownloadClient();

    private static readonly Regex WorkshopIdPattern = new(
        @"(?:CommunityFilePage/|filedetails/\?id=|[?&]id=)(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    public static string NormalizeIndexUrl(string? input)
    {
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            throw new InvalidOperationException("Modpack repository URL is empty.");
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Modpack repository URL is invalid.");
        }

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var parts = uri.AbsolutePath.Trim('/').Split(
                '/',
                StringSplitOptions.RemoveEmptyEntries
            );
            if (parts.Length >= 2)
            {
                if (parts.Length >= 4 &&
                    parts[2].Equals("blob", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = string.Join('/', parts.Skip(4));
                    return $"https://raw.githubusercontent.com/{parts[0]}/{parts[1]}/{parts[3]}/{rest}";
                }

                return $"https://raw.githubusercontent.com/{parts[0]}/{parts[1]}/main/index.json";
            }
        }

        if (text.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        return text.TrimEnd('/') + "/index.json";
    }

    private static bool IsKnownIndex(string url)
    {
        return url.Equals(GiteeIndexUrl, StringComparison.OrdinalIgnoreCase) ||
            url.Equals(GitHubIndexUrl, StringComparison.OrdinalIgnoreCase);
    }

    internal static string StartupIndexUrl(string? url) =>
        string.IsNullOrWhiteSpace(url)
            ? GiteeIndexUrl
            : url;

    public static async Task<ModpackIndex> LoadIndexAsync(
        string? url,
        CancellationToken cancellationToken = default
    )
    {
        var normalized = NormalizeIndexUrl(url);
        var candidates = new List<string>();
        if (IsKnownIndex(normalized))
        {
            if (normalized.Contains("gitee.com", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(GiteeIndexUrl);
                candidates.Add(GitHubIndexUrl);
            }
            else
            {
                candidates.Add(GitHubIndexUrl);
                candidates.Add(GiteeIndexUrl);
            }
        }
        else
        {
            candidates.Add(normalized);
            if (normalized.Contains(
                    "raw.githubusercontent.com/",
                    StringComparison.OrdinalIgnoreCase
                ) &&
                normalized.Contains("/main/index.json", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(normalized.Replace(
                    "/main/index.json",
                    "/master/index.json",
                    StringComparison.OrdinalIgnoreCase
                ));
            }
        }

        Exception? lastError = null;
        foreach (var candidate in candidates)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken
                );
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                var json = await Http.GetStringAsync(candidate, timeout.Token);
                var index = JsonSerializer.Deserialize(
                    json,
                    PackFrameJsonContext.Default.ModpackIndex
                );
                if (index is null)
                {
                    throw new InvalidOperationException("Modpack index is empty.");
                }

                index.Packs ??= new List<ModpackEntry>();
                return index;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                lastError = exception;
            }
        }

        throw lastError ?? new InvalidOperationException("Modpack index could not be loaded.");
    }

    public static async Task<ModpackDefinition> LoadPackAsync(
        ModpackEntry entry,
        Uri indexUri,
        CancellationToken cancellationToken = default
    )
    {
        var files = new List<string>();
        var giteeFirst = indexUri.Host.Contains("gitee.com", StringComparison.OrdinalIgnoreCase);
        void AddFile(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) files.Add(value);
        }
        if (giteeFirst)
        {
            AddFile(entry.GiteeFile);
            AddFile(entry.File);
        }
        else
        {
            AddFile(entry.File);
            AddFile(entry.GiteeFile);
        }
        if (files.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                throw new InvalidOperationException("Modpack entry has no id or file.");
            }

            files.Add($"packs/{entry.Id}.json");
        }

        Exception? lastError = null;
        foreach (var file in files)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken
                );
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var packUri = new Uri(indexUri, file);
                using var request = new HttpRequestMessage(HttpMethod.Get, packUri);
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                using var response = await Http.SendAsync(request, timeout.Token);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(timeout.Token);
                var pack = JsonSerializer.Deserialize(
                    json,
                    PackFrameJsonContext.Default.ModpackDefinition
                ) ?? throw new InvalidOperationException("Modpack file is empty.");

                pack.Mods ??= new List<ModpackMod>();
                pack.PackageIds ??= new List<string>();
                pack.ConfigFiles ??= new List<string>();
                pack.Id ??= entry.Id;
                pack.PackSource = indexUri.AbsoluteUri;
                pack.Name = string.IsNullOrWhiteSpace(pack.Name) ? entry.Name : pack.Name;
                pack.Description = string.IsNullOrWhiteSpace(pack.Description)
                    ? entry.Summary
                    : pack.Description;
                pack.Image = !string.IsNullOrWhiteSpace(pack.Image)
                    ? ResolveImage(packUri, pack.Image)
                    : ResolveImage(indexUri, entry.Image);
                if (!string.IsNullOrWhiteSpace(pack.ModsArchive) &&
                    !Uri.TryCreate(pack.ModsArchive, UriKind.Absolute, out _))
                {
                    pack.ModsArchive = new Uri(packUri, pack.ModsArchive).AbsoluteUri;
                }
                if (!string.IsNullOrWhiteSpace(pack.ModsArchiveR2) &&
                    !Uri.TryCreate(pack.ModsArchiveR2, UriKind.Absolute, out _))
                {
                    pack.ModsArchiveR2 = new Uri(packUri, pack.ModsArchiveR2).AbsoluteUri;
                }
                if (!string.IsNullOrWhiteSpace(pack.ConfigBaseUrl) &&
                    !Uri.TryCreate(pack.ConfigBaseUrl, UriKind.Absolute, out _))
                {
                    pack.ConfigBaseUrl = new Uri(packUri, pack.ConfigBaseUrl).AbsoluteUri;
                }
                else if (string.IsNullOrWhiteSpace(pack.ConfigBaseUrl) &&
                    pack.ConfigFiles.Count > 0)
                {
                    pack.ConfigBaseUrl = new Uri(packUri, "config/").AbsoluteUri;
                }
                return pack;
            }
            catch (Exception exception)
            {
                lastError = exception;
            }
        }

        throw lastError ?? new InvalidOperationException("Modpack file could not be loaded.");
    }

    internal static string? ResolveImage(Uri baseUri, string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        return Uri.TryCreate(baseUri, image, out var resolved)
            ? resolved.AbsoluteUri
            : image;
    }

    public static async Task<ModpackInstallResult> InstallAsync(
        ModpackDefinition pack,
        RimWorldInstallation game,
        string packRoot,
        string modsRoot,
        string? workshopLink = null,
        bool useSteamCmd = false,
        bool skipLocalModsDownload = false,
        Action<string>? status = null,
        CancellationToken cancellationToken = default,
        string? language = null,
        ArchiveDownloadControl? archiveDownloadControl = null,
        string? existingModsRoot = null,
        string? installedArchiveName = null,
        IReadOnlyDictionary<string, string>? recordedOverlays = null,
        bool continueOnStageFailure = false,
        IEnumerable<string>? initialSkippedStages = null,
        ModpackInstallTask? installTask = null,
        Action<string, string>? stepChanged = null,
        bool skipWorkshopDownload = false
    )
    {
        if (string.IsNullOrWhiteSpace(game.GamePath))
        {
            throw new InvalidOperationException("RimWorld game path is not set.");
        }

        var skippedStages = initialSkippedStages is null
            ? new List<string>()
            : new List<string>(initialSkippedStages.Where(item => !string.IsNullOrWhiteSpace(item)));
        void RecordSkipped(string stage, Exception exception)
        {
            AppLog.Error("Skipped modpack stage: " + stage, exception);
            skippedStages.Add(FormatSkippedStage(language, stage, exception.Message));
        }
        bool ShouldSkip(Exception exception) =>
            continueOnStageFailure && !cancellationToken.IsCancellationRequested;

        void ReportStep(string step, string statusText)
        {
            if (installTask is not null)
            {
                installTask.CurrentStep = step;
                installTask.CurrentStatus = statusText;
                ModpackInstallTaskStore.Save(packRoot, installTask);
            }
            stepChanged?.Invoke(step, statusText);
            status?.Invoke(statusText);
        }

        ReportStep("read-list", OperationText.Choose(
            language,
            $"Reading list: {pack.PackSource ?? "unknown source"}",
            $"读取列表：{pack.PackSource ?? "来源未知"}",
            $"讀取清單：{pack.PackSource ?? "來源未知"}",
            $"リストを読み込み中: {pack.PackSource ?? "不明なソース"}"));
        if (installTask is not null)
        {
            installTask.CompletedSteps = installTask.CompletedSteps.Append("read-list").Distinct().ToArray();
            installTask.PackId = pack.Id ?? installTask.PackId;
            installTask.Revision = pack.Revision;
            installTask.PackSource = pack.PackSource;
            installTask.UseSteamCmd = useSteamCmd;
            installTask.SkipModsDownload = skipLocalModsDownload;
            installTask.SkipWorkshopDownload = skipWorkshopDownload;
            ModpackInstallTaskStore.Save(packRoot, installTask);
        }
        else
        {
            stepChanged?.Invoke("read-list", pack.PackSource ?? "unknown source");
        }

        Directory.CreateDirectory(modsRoot);
        var modsArchiveExtracted = false;
        string? downloadedArchivePath = null;
        var downloadedOverlayPaths = new List<string>();
        var replacedModFolders = new List<string>();
        var appliedOverlays = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var packageIds = new List<string>();
        var workshopIds = new List<ulong>();
        var collectionIds = new List<ulong>();
        var explicitWorkshopPackageIds = new Dictionary<ulong, string>();
        var resolvedPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mods = pack.Mods ?? new List<ModpackMod>();
        var githubCount = 0;
        var localCount = 0;
        var collectionId = ParseWorkshopId(pack.WorkshopCollectionId) ?? ParseWorkshopId(pack.WorkshopUrl);
        var downloadCacheDirectory = installTask is null
            ? Path.Combine(Path.GetDirectoryName(modsRoot)!, "downloads")
            : Path.Combine(ModpackInstallTaskStore.GetDirectory(packRoot, pack.Id, pack.Revision), "downloads");
        var ossArchiveUri = ResolveModsArchiveUri(pack);
        var r2ArchiveUri = ResolveR2ArchiveUri(pack);
        // Resolve and persist the collection membership before the large archive starts.
        if (collectionId is not null && !skipWorkshopDownload)
        {
            try
            {
                var cached = installTask?.CollectionId == collectionId.Value.ToString()
                    ? installTask.CollectionItems.Select(value => ulong.TryParse(value, out var id) ? id : 0).Where(id => id > 0).ToList()
                    : null;
                if (cached is not null && installTask!.CollectionIsCollection)
                {
                    AddUnique(collectionIds, collectionId.Value);
                    foreach (var child in cached) AddUnique(workshopIds, child);
                    installTask.CompletedSteps = installTask.CompletedSteps.Append("download-workshop-collection").Distinct().ToArray();
                    ModpackInstallTaskStore.Save(packRoot, installTask);
                    ReportStep("download-workshop-collection", FormatCollectionResolved(language, cached.Count));
                }
                else if (cached is null)
                {
                    ReportStep("download-workshop-collection", OperationText.ResolveCollection(language));
                    await AddWorkshopTargetAsync(collectionId.Value, workshopIds, collectionIds, cancellationToken);
                    if (installTask is not null)
                    {
                        installTask.CollectionId = collectionId.Value.ToString();
                        installTask.CollectionItems = workshopIds.Select(id => id.ToString()).ToArray();
                        installTask.CollectionIsCollection = collectionIds.Contains(collectionId.Value);
                        if (workshopIds.Count > 0)
                            installTask.CompletedSteps = installTask.CompletedSteps.Append("download-workshop-collection").Distinct().ToArray();
                        ModpackInstallTaskStore.Save(packRoot, installTask);
                    }
                    if (workshopIds.Count == 0)
                        throw new InvalidDataException("Workshop collection response contained no valid items.");
                    ReportStep("download-workshop-collection", FormatCollectionResolved(language, workshopIds.Count));
                }
            }
            catch (Exception exception) when (ShouldSkip(exception))
            {
                RecordSkipped(OperationText.Choose(language,
                    $"Resolve Steam Workshop collection ({collectionId.Value})",
                    $"解析创意工坊合集（{collectionId.Value}）",
                    $"解析創意工坊合集（{collectionId.Value}）",
                    $"ワークショップコレクションの解析（{collectionId.Value}）"), exception);
            }
        }
        var useR2 = r2ArchiveUri is not null &&
            archiveDownloadControl?.PreferOss != true;
        var archiveUri = useR2 ? r2ArchiveUri : ossArchiveUri;
        if (installTask is not null && archiveUri is not null)
        {
            var cachedArchivePath = installTask.ArchivePath ??
                GetDownloadCachePath(archiveUri, pack.Revision, downloadCacheDirectory);
            if (File.Exists(cachedArchivePath) &&
                installTask.ArchiveExpectedBytes is > 0 &&
                new FileInfo(cachedArchivePath).Length == installTask.ArchiveExpectedBytes.Value &&
                installTask.CompletedSteps.Contains("extract-local-mods") == false)
            {
                Directory.CreateDirectory(modsRoot);
                await Task.Run(() => ExtractModsArchive(cachedArchivePath, modsRoot, status, language, cancellationToken), cancellationToken);
                modsArchiveExtracted = true;
                downloadedArchivePath = cachedArchivePath;
                installTask.CompletedSteps = installTask.CompletedSteps.Append("download-local-archive").Append("extract-local-mods").Distinct().ToArray();
                ModpackInstallTaskStore.Save(packRoot, installTask);
                ReportStep("extract-local-mods", OperationText.Choose(language,
                    "Recovered and extracted downloaded archive.", "已恢复已下载压缩包并解压。", "已恢復已下載壓縮包並解壓。", "ダウンロード済みアーカイブを復元して展開しました。"));
            }
        }
        var archiveName = archiveUri is null ? null : ArchiveFileName(archiveUri);
        var reuseBase = !skipLocalModsDownload &&
            archiveUri is not null &&
            !string.IsNullOrWhiteSpace(existingModsRoot) &&
            Directory.Exists(existingModsRoot) &&
            ShouldReuseBaseArchive(archiveName, installedArchiveName);
        if (reuseBase)
        {
            if (Directory.Exists(modsRoot))
            {
                Directory.Delete(modsRoot, true);
            }
            Directory.CreateDirectory(modsRoot);
            ReportStep("download-local-archive", OperationText.ReuseBaseArchive(language));
            if (installTask is not null)
            {
                installTask.CompletedSteps = installTask.CompletedSteps
                    .Append("download-local-archive").Append("extract-local-mods").Distinct().ToArray();
                ModpackInstallTaskStore.Save(packRoot, installTask);
            }
        }
        else if (!skipLocalModsDownload && archiveUri is not null && !modsArchiveExtracted)
        {
            var archivePath = installTask is not null && string.Equals(installTask.ArchiveUri, archiveUri.AbsoluteUri, StringComparison.Ordinal)
                ? installTask.ArchivePath ?? GetDownloadCachePath(archiveUri, pack.Revision, downloadCacheDirectory)
                : GetDownloadCachePath(archiveUri, pack.Revision, downloadCacheDirectory);
            if (installTask is not null)
            {
                installTask.ArchiveUri = archiveUri.AbsoluteUri;
                installTask.ArchivePath = archivePath;
                installTask.ArchiveExpectedBytes = null;
                installTask.ArchiveBytes = File.Exists(archivePath) ? new FileInfo(archivePath).Length : 0;
                installTask.ArchiveETag = TryReadText(archivePath + ".meta");
            if (installTask.ArchiveExpectedBytes is null)
                installTask.ArchiveExpectedBytes = await TryGetRemoteLengthAsync(archiveUri, cancellationToken);
            if (installTask.ArchiveExpectedBytes is > 0 && installTask.ArchiveBytes == installTask.ArchiveExpectedBytes)
                installTask.CompletedSteps = installTask.CompletedSteps.Append("download-local-archive").Distinct().ToArray();
            else
                installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "download-local-archive").ToArray();
                ReportStep("download-local-archive", OperationText.Download(language));
            }
            var archiveDownloaded = false;
            try
            {
                if (installTask is null) status?.Invoke(OperationText.Download(language));
                if (useR2)
                {
                    using var linked = archiveDownloadControl is null
                        ? null
                        : CancellationTokenSource.CreateLinkedTokenSource(
                            cancellationToken,
                            archiveDownloadControl.R2Cancellation.Token
                        );
                    try
                    {
                        await DownloadAsync(
                            r2ArchiveUri!,
                            archivePath,
                            status,
                            linked?.Token ?? cancellationToken,
                            language,
                            downloadProgress: installTask is null ? null : (bytes, expected, etag) =>
                            {
                installTask.ArchiveBytes = bytes;
                installTask.ArchiveExpectedBytes = expected;
                installTask.ArchiveETag = etag;
                installTask.CurrentStep = "download-local-archive";
                installTask.CurrentStatus = expected is > 0
                    ? $"{FormatBytes(bytes)} / {FormatBytes(expected.Value)} ({bytes * 100d / expected.Value:0.0}%)"
                    : FormatBytes(bytes);
                if (expected is > 0 && bytes == expected)
                    installTask.CompletedSteps = installTask.CompletedSteps.Append("download-local-archive").Distinct().ToArray();
                else
                    installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "download-local-archive").ToArray();
                ModpackInstallTaskStore.Save(packRoot, installTask);
                            },
                            progressStatus: text => ReportStep("download-local-archive", text)
                        );
                    }
                    catch (OperationCanceledException) when (
                        !cancellationToken.IsCancellationRequested &&
                        archiveDownloadControl?.PreferOss == true &&
                        ossArchiveUri is not null)
                    {
                        status?.Invoke(OperationText.Choose(
                            language,
                            "Cloudflare R2 download cancelled; switching to Aliyun OSS...",
                            "已取消 Cloudflare R2 下载，正在切换为阿里云 OSS...",
                            "已取消 Cloudflare R2 下載，正在切換為阿里雲 OSS...",
                            "Cloudflare R2 のダウンロードを中止し、Aliyun OSS に切り替えています..."
                        ));
                        archivePath = GetDownloadCachePath(
                            ossArchiveUri,
                            pack.Revision,
                            downloadCacheDirectory
                        );
                        if (installTask is not null)
                        {
                            installTask.ArchiveUri = ossArchiveUri.AbsoluteUri;
                            installTask.ArchivePath = archivePath;
                            ModpackInstallTaskStore.Save(packRoot, installTask);
                        }
                        await DownloadAsync(
                            ossArchiveUri,
                            archivePath,
                            status,
                            cancellationToken,
                            language,
                            downloadProgress: installTask is null ? null : (bytes, expected, etag) =>
                            {
                                installTask.ArchiveBytes = bytes;
                installTask.ArchiveExpectedBytes = expected;
                installTask.ArchiveETag = etag;
                if (expected is > 0 && bytes == expected)
                    installTask.CompletedSteps = installTask.CompletedSteps.Append("download-local-archive").Distinct().ToArray();
                else
                    installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "download-local-archive").ToArray();
                ModpackInstallTaskStore.Save(packRoot, installTask);
                            },
                            progressStatus: text => ReportStep("download-local-archive", text)
                        );
                    }
                    catch (Exception) when (
                        !cancellationToken.IsCancellationRequested &&
                        ossArchiveUri is not null)
                    {
                        status?.Invoke(OperationText.Choose(
                            language,
                            "Cloudflare R2 download failed; switching to Aliyun OSS...",
                            "Cloudflare R2 下载失败，正在切换为阿里云 OSS...",
                            "Cloudflare R2 下載失敗，正在切換為阿里雲 OSS...",
                            "Cloudflare R2 のダウンロードに失敗しました。Aliyun OSS に切り替えています..."
                        ));
                        archivePath = GetDownloadCachePath(
                            ossArchiveUri,
                            pack.Revision,
                            downloadCacheDirectory
                        );
                        if (installTask is not null)
                        {
                            installTask.ArchiveUri = ossArchiveUri.AbsoluteUri;
                            installTask.ArchivePath = archivePath;
                            ModpackInstallTaskStore.Save(packRoot, installTask);
                        }
                        await DownloadAsync(
                            ossArchiveUri,
                            archivePath,
                            status,
                            cancellationToken,
                            language,
                            downloadProgress: installTask is null ? null : (bytes, expected, etag) =>
                            {
                                installTask.ArchiveBytes = bytes;
                                installTask.ArchiveExpectedBytes = expected;
                                installTask.ArchiveETag = etag;
                                ModpackInstallTaskStore.Save(packRoot, installTask);
                            },
                            progressStatus: installTask is null ? null : text => ReportStep("download-local-archive", text)
                        );
                        archiveDownloaded = true;
                    }
                }
                else
                {
                    await DownloadAsync(
                        archiveUri,
                        archivePath,
                        status,
                        cancellationToken,
                        language,
                        downloadProgress: installTask is null ? null : (bytes, expected, etag) =>
                        {
                            installTask.ArchiveBytes = bytes;
                            installTask.ArchiveExpectedBytes = expected;
                            installTask.ArchiveETag = etag;
                            if (expected is > 0 && bytes == expected)
                                installTask.CompletedSteps = installTask.CompletedSteps.Append("download-local-archive").Distinct().ToArray();
                            else
                                installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "download-local-archive").ToArray();
                            ModpackInstallTaskStore.Save(packRoot, installTask);
                        },
                        progressStatus: installTask is null ? null : text => ReportStep("download-local-archive", text)
                    );
                }
                archiveDownloaded = true;
            }
            catch (Exception exception) when (ShouldSkip(exception))
            {
                RecordSkipped(
                    OperationText.Choose(
                        language,
                        "Download local mods archive",
                        "下载本地模组压缩包",
                        "下載本機模組壓縮包",
                        "ローカル MOD アーカイブのダウンロード"
                    ),
                    exception
                );
                if (installTask is not null)
                {
                    installTask.CompletedSteps = installTask.CompletedSteps
                        .Where(step => step != "download-local-archive" && step != "extract-local-mods")
                        .ToArray();
                    installTask.CurrentStep = "download-local-archive";
                    installTask.CurrentStatus = exception.Message;
                    installTask.ArchiveBytes = File.Exists(archivePath) ? new FileInfo(archivePath).Length : 0;
                    installTask.ArchiveExpectedBytes = null;
                    ModpackInstallTaskStore.Save(packRoot, installTask);
                }
            }

                if (archiveDownloaded)
                {
                    try
                    {
                    ReportStep("extract-local-mods", OperationText.Extract(language));
                    Directory.CreateDirectory(modsRoot);
                    await Task.Run(
                        () => ExtractModsArchive(
                            archivePath,
                            modsRoot,
                            text =>
                            {
                                if (installTask is not null)
                                {
                                    installTask.CurrentStep = "extract-local-mods";
                                    installTask.CurrentStatus = text;
                                    ModpackInstallTaskStore.Save(packRoot, installTask);
                                }
                                stepChanged?.Invoke("extract-local-mods", text);
                                status?.Invoke(text);
                            },
                            language,
                            cancellationToken
                        ),
                        cancellationToken
                    );
                        status?.Invoke(OperationText.Install(language));
                if (installTask is not null)
                {
                    installTask.CompletedSteps = installTask.CompletedSteps.Append("download-local-archive").Append("extract-local-mods").Distinct().ToArray();
                    installTask.CurrentStep = "extract-local-mods";
                    installTask.CurrentStatus = OperationText.Choose(language,
                        "Extraction complete.", "本地模组解压完成。", "本機模組解壓完成。", "ローカル MOD の展開が完了しました。");
                    ModpackInstallTaskStore.Save(packRoot, installTask);
                }
                ReportStep("extract-local-mods", OperationText.Choose(language,
                    "Extraction complete.", "本地模组解压完成。", "本機模組解壓完成。", "ローカル MOD の展開が完了しました。"));
                    downloadedArchivePath = archivePath;
                    modsArchiveExtracted = true;
                }
                catch (Exception exception) when (ShouldSkip(exception))
                {
                    TryDeleteDirectory(modsRoot);
                    Directory.CreateDirectory(modsRoot);
                    if (installTask is not null)
                    {
                        installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "extract-local-mods").ToArray();
                        installTask.CurrentStep = "extract-local-mods";
                        installTask.CurrentStatus = exception.Message;
                        ModpackInstallTaskStore.Save(packRoot, installTask);
                    }
                    RecordSkipped(
                        OperationText.Choose(
                            language,
                            "Extract local mods archive",
                            "解压本地模组压缩包",
                            "解壓本機模組壓縮包",
                            "ローカル MOD アーカイブの展開"
                        ),
                        exception
                    );
                }
            }
        }

        if (!skipLocalModsDownload && (modsArchiveExtracted || reuseBase || continueOnStageFailure))
        {
            if (pack.Mods?.Any(mod => mod.Source == "local" && !string.IsNullOrWhiteSpace(mod.DownloadUrl)) == true)
                ReportStep("download-local-overlays", OperationText.Choose(language,
                    "Downloading local mod updates...", "正在下载本地模组更新包……", "正在下載本機模組更新包……", "ローカル MOD 更新をダウンロード中…"));
            var overlaySourceRoot = reuseBase ? existingModsRoot! : modsRoot;
            try
            {
                var applied = await ApplyLocalModOverlaysAsync(
                    pack,
                    overlaySourceRoot,
                    modsRoot,
                    new[] { ossArchiveUri, r2ArchiveUri },
                    downloadCacheDirectory,
                    recordedOverlays ?? new Dictionary<string, string>(),
                    reuseBase,
                    downloadedOverlayPaths,
                    replacedModFolders,
                    status,
                    language,
                    cancellationToken,
                    continueOnStageFailure ? skippedStages : null,
                    installTask is null ? null : text => ReportStep("download-local-overlays", text)
                );
                appliedOverlays = applied;
                if (installTask is not null && pack.Mods?.Any(mod => mod.Source == "local" && !string.IsNullOrWhiteSpace(mod.DownloadUrl)) == true)
                {
                    installTask.CompletedSteps = installTask.CompletedSteps.Append("download-local-overlays").Distinct().ToArray();
                    ModpackInstallTaskStore.Save(packRoot, installTask);
                }
            }
            catch (Exception exception) when (ShouldSkip(exception))
            {
                RecordSkipped(
                    OperationText.Choose(
                        language,
                        "Local mod overlays",
                        "本地模组覆盖包",
                        "本機模組覆蓋包",
                        "ローカル MOD 上書きパッケージ"
                    ),
                    exception
                );
            }
        }

        var stagingRoot = Path.GetDirectoryName(modsRoot);
        string? configSourcePath = null;
        var appliedConfigFiles = new List<string>(pack.ConfigFiles);
        if (!string.IsNullOrWhiteSpace(stagingRoot) &&
            pack.ConfigFiles.Count > 0 &&
            !string.IsNullOrWhiteSpace(pack.ConfigBaseUrl))
        {
            var candidateConfigPath = Path.Combine(stagingRoot, "Config");
            if (installTask is not null && Directory.Exists(candidateConfigPath) &&
                pack.ConfigFiles.All(file => File.Exists(Path.Combine(candidateConfigPath, Path.GetFileName(file)))) &&
                pack.ConfigFiles.All(file => IsValidConfigFile(Path.Combine(candidateConfigPath, Path.GetFileName(file)), file)))
            {
                appliedConfigFiles = pack.ConfigFiles.Select(Path.GetFileName).Where(name => !string.IsNullOrWhiteSpace(name)).ToList()!;
                configSourcePath = candidateConfigPath;
                installTask!.CompletedConfigFiles = appliedConfigFiles.ToArray();
                installTask.CompletedSteps = installTask.CompletedSteps.Append("download-config").Distinct().ToArray();
                ModpackInstallTaskStore.Save(packRoot, installTask);
            }
            else
            {
            try
            {
                ReportStep("download-config", OperationText.Choose(language,
                    "Downloading configuration files...", "正在下载配置文件……", "正在下載設定檔……", "設定ファイルをダウンロード中…"));
                appliedConfigFiles = await DownloadConfigAsync(
                    pack,
                    candidateConfigPath,
                    status,
                    cancellationToken,
                    language,
                    continueOnStageFailure ? skippedStages : null,
                    installTask is null ? null : text => ReportStep("download-config", text),
                    installTask is null ? null : Path.Combine(ModpackInstallTaskStore.GetDirectory(packRoot, pack.Id, pack.Revision), "config-download")
                );
                if (appliedConfigFiles.Count > 0)
                {
                    configSourcePath = candidateConfigPath;
                }
                if (installTask is not null)
                {
                    installTask.CompletedConfigFiles = appliedConfigFiles.ToArray();
                    if (appliedConfigFiles.Count == pack.ConfigFiles.Count)
                        installTask.CompletedSteps = installTask.CompletedSteps.Append("download-config").Distinct().ToArray();
                    ModpackInstallTaskStore.Save(packRoot, installTask);
                }
            }
            catch (Exception exception) when (ShouldSkip(exception))
            {
                appliedConfigFiles.Clear();
                TryDeleteDirectory(candidateConfigPath);
                if (installTask is not null)
                {
                    installTask.CompletedConfigFiles = Array.Empty<string>();
                    installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "download-config").ToArray();
                    installTask.CurrentStep = "download-config";
                    installTask.CurrentStatus = exception.Message;
                    ModpackInstallTaskStore.Save(packRoot, installTask);
                }
                RecordSkipped(
                    OperationText.Choose(
                        language,
                        "Download configuration files",
                        "下载配置文件",
                        "下載設定檔",
                        "設定ファイルのダウンロード"
                    ),
                    exception
                );
            }
            }
        }

        foreach (var mod in mods.Where(item => item is not null))
        {
            var source = NormalizeSource(mod);
            var packageId = NormalizePackageId(mod.PackageId);
            if (source == "github")
            {
                if (skipLocalModsDownload)
                {
                    AddPackageId(packageId, Array.Empty<string>(), packageIds, resolvedPackageIds);
                    continue;
                }

                try
                {
                    var installedIds = await InstallGithubModAsync(
                        mod,
                        modsRoot,
                        cancellationToken
                    );
                    githubCount++;
                    AddPackageId(packageId, installedIds, packageIds, resolvedPackageIds);
                }
                catch (Exception exception) when (ShouldSkip(exception))
                {
                    var label = mod.Name ?? mod.Repo ?? packageId ?? "GitHub";
                    RecordSkipped(
                        OperationText.Choose(
                            language,
                            $"GitHub mod ({label})",
                            $"下载 GitHub 模组（{label}）",
                            $"下載 GitHub 模組（{label}）",
                            $"GitHub MOD（{label}）"
                        ),
                        exception
                    );
                }
                continue;
            }

            if (source == "local")
            {
                localCount++;
                if (skipLocalModsDownload)
                {
                    AddPackageId(packageId, Array.Empty<string>(), packageIds, resolvedPackageIds);
                    continue;
                }

                if (modsArchiveExtracted || reuseBase)
                {
                    AddPackageId(
                        packageId,
                        Array.Empty<string>(),
                        packageIds,
                        resolvedPackageIds
                    );
                    continue;
                }

                try
                {
                    var installedIds = InstallLocalMod(mod, modsRoot, game, packRoot);
                    AddPackageId(packageId, installedIds, packageIds, resolvedPackageIds);
                }
                catch (Exception exception) when (ShouldSkip(exception))
                {
                    AddPackageId(packageId, Array.Empty<string>(), packageIds, resolvedPackageIds);
                    var label = mod.Name ?? packageId ?? mod.Path ?? "Local";
                    RecordSkipped(
                        OperationText.Choose(
                            language,
                            $"Local mod ({label})",
                            $"复制本地模组（{label}）",
                            $"複製本機模組（{label}）",
                            $"ローカル MOD（{label}）"
                        ),
                        exception
                    );
                }
                continue;
            }

            if (source == "workshop")
            {
                if (skipWorkshopDownload) continue;
                var id = ParseWorkshopId(mod.WorkshopId) ??
                    ParseWorkshopId(mod.WorkshopUrl);
                if (id is null)
                {
                    var missingId = new InvalidOperationException(
                        $"Workshop mod '{mod.Name ?? mod.PackageId ?? "unknown"}' has no valid id."
                    );
                    if (ShouldSkip(missingId))
                    {
                        AddPackageId(packageId, Array.Empty<string>(), packageIds, resolvedPackageIds);
                        var label = mod.Name ?? mod.PackageId ?? "unknown";
                        RecordSkipped(
                            OperationText.Choose(
                                language,
                                $"Workshop mod ({label})",
                                $"解析创意工坊模组（{label}）",
                                $"解析創意工坊模組（{label}）",
                                $"ワークショップ MOD（{label}）"
                            ),
                            missingId
                        );
                        continue;
                    }

                    throw missingId;
                }

                AddUnique(workshopIds, id.Value);
                if (!string.IsNullOrWhiteSpace(packageId))
                {
                    explicitWorkshopPackageIds[id.Value] = packageId;
                }
                continue;
            }

            if (!string.IsNullOrWhiteSpace(packageId))
            {
                AddPackageId(packageId, Array.Empty<string>(), packageIds, resolvedPackageIds);
            }
        }

        foreach (var packageId in pack.PackageIds ?? new List<string>())
        {
            AddPackageId(
                NormalizePackageId(packageId),
                Array.Empty<string>(),
                packageIds,
                resolvedPackageIds
            );
        }

        var linkId = skipWorkshopDownload ? null : ParseWorkshopId(workshopLink);
        if (!string.IsNullOrWhiteSpace(workshopLink) && linkId is null)
        {
            var invalidLink = new InvalidOperationException("Workshop link is invalid.");
            if (ShouldSkip(invalidLink))
            {
                RecordSkipped(
                    OperationText.Choose(
                        language,
                        "Workshop link",
                        "创意工坊链接",
                        "創意工坊連結",
                        "ワークショップリンク"
                    ),
                    invalidLink
                );
            }
            else
            {
                throw invalidLink;
            }
        }
        if (linkId is not null)
        {
            try
            {
                var collectionAlreadyResolved = collectionId == linkId &&
                    (installTask?.CollectionId == linkId.Value.ToString() || collectionIds.Contains(linkId.Value));
                if (!collectionAlreadyResolved)
                    ReportStep("download-workshop-collection", OperationText.ResolveCollection(language));
                if (!collectionAlreadyResolved)
                {
                    var before = workshopIds.Count;
                    await AddWorkshopTargetAsync(linkId.Value, workshopIds, collectionIds, cancellationToken);
                    var added = workshopIds.Count - before;
                    if (installTask is not null && added > 0)
                    {
                        installTask.CollectionId = linkId.Value.ToString();
                        installTask.CollectionItems = workshopIds.Select(id => id.ToString()).ToArray();
                        installTask.CollectionIsCollection = collectionIds.Contains(linkId.Value);
                        installTask.CompletedSteps = installTask.CompletedSteps.Append("download-workshop-collection").Distinct().ToArray();
                        ModpackInstallTaskStore.Save(packRoot, installTask);
                    }
                    ReportStep("download-workshop-collection", FormatCollectionResolved(language, added));
                }
                if (workshopIds.Count == 0)
                    throw new InvalidDataException("Workshop collection response contained no valid items.");
            }
            catch (Exception exception) when (ShouldSkip(exception))
            {
                RecordSkipped(
                    OperationText.Choose(
                        language,
                        $"Resolve Steam Workshop link ({linkId.Value})",
                        $"解析创意工坊链接（{linkId.Value}）",
                        $"解析創意工坊連結（{linkId.Value}）",
                        $"ワークショップリンクの解析（{linkId.Value}）"
                    ),
                    exception
                );
            }
        }

        if (workshopIds.Count > 0)
        {
            if (useSteamCmd)
            {
                string? steamCmd = null;
                try
                {
                    steamCmd = await SteamCmdClient.EnsureAsync(
                        packRoot,
                        status,
                        cancellationToken, language
                    );
                }
                catch (Exception exception) when (ShouldSkip(exception))
                {
                    RecordSkipped(
                        OperationText.Choose(
                            language,
                            "Prepare SteamCMD",
                            "准备 SteamCMD",
                            "準備 SteamCMD",
                            "SteamCMD の準備"
                        ),
                        exception
                    );
                }

                if (steamCmd is not null)
                {
                    try
                    {
                        var steamCmdFailures = continueOnStageFailure ? new List<string>() : null;
                        ReportStep("steamcmd-workshop", OperationText.Choose(language,
                            "Downloading Workshop mods with SteamCMD...", "正在用 SteamCMD 下载创意工坊模组……", "正在用 SteamCMD 下載創意工坊模組……", "SteamCMD で Workshop MOD をダウンロード中…"));
                        await SteamCmdClient.DownloadWorkshopAsync(
                            steamCmd,
                            modsRoot,
                            workshopIds,
                            status,
                            cancellationToken, language,
                            steamCmdFailures,
                            text => ReportStep("steamcmd-workshop", text)
                        );
                        if (steamCmdFailures is { Count: > 0 })
                        {
                            if (installTask is not null)
                            {
                                installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "steamcmd-workshop").ToArray();
                                installTask.CurrentStep = "steamcmd-workshop";
                                installTask.CurrentStatus = $"{steamCmdFailures.Count} item or batches failed";
                                ModpackInstallTaskStore.Save(packRoot, installTask);
                            }
                            var preview = string.Join(", ", steamCmdFailures.Take(5));
                            if (steamCmdFailures.Count > 5)
                            {
                                preview += $" (+{steamCmdFailures.Count - 5})";
                            }
                            skippedStages.Add(FormatSkippedStage(
                                language,
                                OperationText.Choose(
                                    language,
                                    $"SteamCMD Workshop download ({steamCmdFailures.Count} failed)",
                                    $"SteamCMD 下载工坊模组（{steamCmdFailures.Count} 项失败）",
                                    $"SteamCMD 下載工坊模組（{steamCmdFailures.Count} 項失敗）",
                                    $"SteamCMD ワークショップダウンロード（{steamCmdFailures.Count} 件失敗）"
                                ),
                                preview
                            ));
                        }
                        else if (installTask is not null)
                        {
                            installTask.CompletedSteps = installTask.CompletedSteps.Append("steamcmd-workshop").Distinct().ToArray();
                            ModpackInstallTaskStore.Save(packRoot, installTask);
                        }
                    }
                    catch (Exception exception) when (ShouldSkip(exception))
                    {
                        RecordSkipped(
                            OperationText.Choose(
                                language,
                                "SteamCMD Workshop download",
                                "SteamCMD 下载工坊模组",
                                "SteamCMD 下載工坊模組",
                                "SteamCMD ワークショップダウンロード"
                            ),
                            exception
                        );
                    }
                }
            }
            else
            {
                try
                {
                    var gamePath = game.GamePath;
                    var subscription = await Task.Run(
                        () => SteamWorkshopClient.SubscribeManyWithCount(gamePath, workshopIds),
                        cancellationToken);
                    if (!subscription.Success)
                    {
                        throw new InvalidOperationException(subscription.Error);
                    }
                    if (installTask is not null)
                    {
                        installTask.NewlySubscribedCount = subscription.NewlySubscribed;
                        installTask.CompletedSteps = installTask.CompletedSteps.Append("download-workshop-collection").Distinct().ToArray();
                        installTask.CurrentStep = "download-workshop-collection";
                        installTask.CurrentStatus = FormatCollectionSubscribed(language, subscription.NewlySubscribed);
                        ModpackInstallTaskStore.Save(packRoot, installTask);
                    }
                    ReportStep("download-workshop-collection", FormatCollectionSubscribed(language, subscription.NewlySubscribed));
                }
                catch (Exception exception) when (ShouldSkip(exception))
                {
                    if (installTask is not null)
                    {
                        installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "steamcmd-workshop").ToArray();
                        installTask.CurrentStep = "steamcmd-workshop";
                        installTask.CurrentStatus = exception.Message;
                        ModpackInstallTaskStore.Save(packRoot, installTask);
                    }
                    RecordSkipped(
                        OperationText.Choose(
                            language,
                            "Subscribe Steam Workshop mods",
                            "订阅 Steam 创意工坊模组",
                            "訂閱 Steam 創意工坊模組",
                            "Steam ワークショップ MOD の購読"
                        ),
                        exception
                    );
                }
            }
        }

        foreach (var id in workshopIds)
        {
            if (explicitWorkshopPackageIds.TryGetValue(id, out var explicitId))
            {
                AddPackageId(explicitId, Array.Empty<string>(), packageIds, resolvedPackageIds);
            }

            var installedId = ReadWorkshopPackageId(game.WorkshopPath, id);
            if (string.IsNullOrWhiteSpace(installedId) && useSteamCmd)
            {
                installedId = ReadWorkshopPackageId(modsRoot, id);
            }
            if (!string.IsNullOrWhiteSpace(installedId))
            {
                AddPackageId(installedId, Array.Empty<string>(), packageIds, resolvedPackageIds);
            }
        }

        var unresolvedWorkshopCount = workshopIds.Count(id =>
            !explicitWorkshopPackageIds.ContainsKey(id) &&
            string.IsNullOrWhiteSpace(ReadWorkshopPackageId(game.WorkshopPath, id)) &&
            (!useSteamCmd || string.IsNullOrWhiteSpace(
                ReadWorkshopPackageId(modsRoot, id)
            ))
        );

        if (pack.PackageIds is { Count: > 0 })
        {
            var order = pack.PackageIds
                .Select(NormalizePackageId)
                .Where(id => id is not null)
                .Select(id => id!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var orderSet = new HashSet<string>(order, StringComparer.OrdinalIgnoreCase);
            packageIds = order
                .Where(id => packageIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                .Concat(packageIds.Where(id => !orderSet.Contains(id)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (installTask is not null && useSteamCmd)
        {
            installTask.WorkshopItems = workshopIds.Select(id => id.ToString()).Distinct().ToArray();
            ModpackInstallTaskStore.Save(packRoot, installTask);
        }

        ReportStep("check", OperationText.Choose(language,
            $"Checked: {packageIds.Count} listed packages; {unresolvedWorkshopCount} Workshop items unresolved.",
            $"检查完成：清单 {packageIds.Count} 个模组，创意工坊未解析 {unresolvedWorkshopCount} 项。",
            $"檢查完成：清單 {packageIds.Count} 個模組，創意工坊未解析 {unresolvedWorkshopCount} 項。",
            $"確認完了: リスト {packageIds.Count} 件、未解決の Workshop アイテム {unresolvedWorkshopCount} 件。"));
        if (installTask is not null)
        {
            if (unresolvedWorkshopCount == 0)
                installTask.CompletedSteps = installTask.CompletedSteps.Append("check").Distinct().ToArray();
            else
                installTask.CompletedSteps = installTask.CompletedSteps.Where(step => step != "check").ToArray();
            ModpackInstallTaskStore.Save(packRoot, installTask);
        }
        else if (unresolvedWorkshopCount == 0)
        {
            stepChanged?.Invoke("check", $"{packageIds.Count} packages checked");
        }

        if (downloadedArchivePath is not null)
        {
            if (installTask is null) TryDeleteFile(downloadedArchivePath);
        }

        foreach (var overlayPath in downloadedOverlayPaths)
        {
            if (installTask is null) TryDeleteFile(overlayPath);
        }

        var name = string.IsNullOrWhiteSpace(pack.Name)
            ? "Modpack"
            : pack.Name.Trim();
        var recordedArchiveName = reuseBase
            ? installedArchiveName ?? archiveName
            : (modsArchiveExtracted ? archiveName : null);
        if (installTask is not null)
        {
            installTask.CurrentStep = "commit";
            installTask.CurrentStatus = OperationText.Choose(language,
                "Ready to create or overwrite the selected instance.",
                "下载阶段完成，等待创建或覆盖所选实例。",
                "下載階段完成，等待建立或覆蓋所選實例。",
                "ダウンロード完了。選択したインスタンスの作成または上書きを待っています。");
            ModpackInstallTaskStore.Save(packRoot, installTask);
        }
        ReportStep("commit", installTask?.CurrentStatus ?? "Ready to commit");
        return new ModpackInstallResult(
            name,
            packageIds,
            workshopIds.Count,
            githubCount,
            localCount,
            unresolvedWorkshopCount,
            modsRoot,
            configSourcePath,
            pack.Id,
            pack.ConfigBaseUrl,
            pack.ConfigFiles,
            useSteamCmd, pack.PackSource, pack.Revision, pack.Version,
            replacedModFolders,
            recordedArchiveName,
            appliedOverlays,
            reuseBase,
            skippedStages
        );
    }

    internal static string FormatSkippedStage(string? language, string stage, string? reason)
    {
        var clean = (reason ?? string.Empty).Trim();
        var newline = clean.IndexOfAny(new[] { '\r', '\n' });
        if (newline >= 0) clean = clean[..newline].Trim();
        if (clean.Length > 140) clean = clean[..140] + "...";
        if (clean.Length == 0) return stage;
        return OperationText.Choose(
            language,
            $"{stage}: {clean}",
            $"{stage}：{clean}",
            $"{stage}：{clean}",
            $"{stage}：{clean}"
        );
    }

    public static async Task<List<string>> DownloadConfigToAsync(
        string configBaseUrl,
        IReadOnlyList<string> configFiles,
        string targetConfigDirectory,
        Action<string>? status = null,
        CancellationToken cancellationToken = default,
        string? language = null,
        List<string>? skippedStages = null,
        Action<string>? progressStatus = null,
        string? persistentStagingDirectory = null
    )
    {
        if (string.IsNullOrWhiteSpace(configBaseUrl) || configFiles.Count == 0)
        {
            throw new InvalidOperationException("This instance has no config source.");
        }

        var downloaded = new List<string>();
        var staging = persistentStagingDirectory ?? Path.Combine(Path.GetTempPath(), "packframe-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var baseUrl = configBaseUrl.TrimEnd('/');
            foreach (var file in configFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                try
                {
                    if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
                        throw new InvalidDataException("Invalid config file name.");
                    var configProgress = $"{OperationText.Config(language, name)} ({downloaded.Count + 1}/{configFiles.Count})";
                    status?.Invoke(configProgress);
                    progressStatus?.Invoke(configProgress);
                    var url = baseUrl + "/" + Uri.EscapeDataString(name);
                    var destination = Path.Combine(staging, name);
                    if (File.Exists(destination) && IsValidConfigFile(destination, name))
                    {
                        downloaded.Add(name);
                        progressStatus?.Invoke($"{name} ({downloaded.Count}/{configFiles.Count})");
                        continue;
                    }
                    if (File.Exists(destination)) TryDeleteFile(destination);
                    await DownloadAsync(new Uri(url), destination, null, cancellationToken, resume: false);
                    if (Path.GetExtension(name).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                    {
                        var doc = XDocument.Load(destination);
                        if (name.Equals("ModsConfig.xml", StringComparison.OrdinalIgnoreCase) &&
                            (doc.Root?.Name.LocalName != "ModsConfigData" ||
                             !doc.Root.Elements().Any(element => element.Name.LocalName == "activeMods")))
                        {
                            throw new InvalidDataException("Invalid ModsConfig.xml structure.");
                        }
                    }
                    downloaded.Add(name);
                }
                catch (Exception exception) when (
                    skippedStages is not null && !cancellationToken.IsCancellationRequested)
                {
                    if (!string.IsNullOrWhiteSpace(name) && name is not ("." or ".."))
                    {
                        TryDeleteFile(Path.Combine(staging, name));
                    }
                    var label = string.IsNullOrWhiteSpace(name) ? (file ?? "config") : name;
                    AppLog.Error("Download config file: " + label, exception);
                    skippedStages.Add(FormatSkippedStage(
                        language,
                        OperationText.Choose(
                            language,
                            $"Config file ({label})",
                            $"下载配置文件（{label}）",
                            $"下載設定檔（{label}）",
                            $"設定ファイル（{label}）"
                        ),
                        exception.Message
                    ));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (downloaded.Count > 0)
            {
                // Once commit starts, finish or roll back rather than interrupting it.
                await Task.Run(() => FileTransactions.ApplyFiles(staging, targetConfigDirectory));
            }
            return downloaded;
        }
        finally
        {
            if (persistentStagingDirectory is null) FileTransactions.TryDeleteDirectory(staging);
        }
    }

    private static string FormatCollectionSubscribed(string? language, int count) =>
        OperationText.Choose(
            language,
            $"Subscribed; added {count} mods.",
            $"已订阅，补充订阅 {count} 个模组。",
            $"已訂閱，補充訂閱 {count} 個模組。",
            $"購読済み。{count} 個の MOD を追加購読しました。");

    private static string FormatCollectionResolved(string? language, int count) =>
        OperationText.Choose(
            language,
            $"Collection resolved: {count} mods.",
            $"已解析合集，共 {count} 个模组。",
            $"已解析合集，共 {count} 個模組。",
            $"コレクションを解析しました: {count} 個の MOD。");

    private static bool IsValidConfigFile(string path, string name)
    {
        if (!Path.GetExtension(name).Equals(".xml", StringComparison.OrdinalIgnoreCase)) return new FileInfo(path).Length > 0;
        try
        {
            var doc = XDocument.Load(path);
            return !name.Equals("ModsConfig.xml", StringComparison.OrdinalIgnoreCase) ||
                (doc.Root?.Name.LocalName == "ModsConfigData" &&
                 doc.Root.Elements().Any(element => element.Name.LocalName == "activeMods"));
        }
        catch (Exception exception) when (exception is IOException or System.Xml.XmlException)
        {
            return false;
        }
    }

    private static Task<List<string>> DownloadConfigAsync(
        ModpackDefinition pack,
        string configRoot,
        Action<string>? status,
        CancellationToken cancellationToken,
        string? language,
        List<string>? skippedStages = null,
        Action<string>? progressStatus = null,
        string? persistentStagingDirectory = null
    )
    {
        return DownloadConfigToAsync(pack.ConfigBaseUrl!, pack.ConfigFiles,
            configRoot, status, cancellationToken, language, skippedStages, progressStatus, persistentStagingDirectory);
    }

    public static ulong? ParseWorkshopId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (ulong.TryParse(text, out var direct))
        {
            return direct;
        }

        var match = WorkshopIdPattern.Match(text);
        return match.Success && ulong.TryParse(match.Groups[1].Value, out var id)
            ? id
            : null;
    }

    private static async Task AddWorkshopTargetAsync(
        ulong id,
        List<ulong> workshopIds,
        List<ulong> collectionIds,
        CancellationToken cancellationToken
    )
    {
        var children = await ResolveCollectionAsync(id, cancellationToken);
        if (children.Count == 0)
        {
            AddUnique(workshopIds, id);
            return;
        }

        AddUnique(collectionIds, id);
        foreach (var child in children)
        {
            AddUnique(workshopIds, child);
        }
    }

    private static async Task<List<ulong>> ResolveCollectionAsync(
        ulong collectionId,
        CancellationToken cancellationToken
    )
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return await ResolveCollectionOnceAsync(collectionId, cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new TimeoutException("Steam collection request timed out.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HttpRequestException or IOException or JsonException
            )
            {
                lastError = exception;
            }

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }

        throw lastError ?? new InvalidOperationException("Steam collection request failed.");
    }

    private static async Task<List<ulong>> ResolveCollectionOnceAsync(
        ulong collectionId,
        CancellationToken cancellationToken
    )
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["collectioncount"] = "1",
            ["publishedfileids[0]"] = collectionId.ToString()
        });
        using var response = await Http.PostAsync(
            "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/",
            content,
            cancellationToken
        );
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("response", out var responseElement) ||
            !responseElement.TryGetProperty("collectiondetails", out var details) ||
            details.ValueKind != JsonValueKind.Array)
        {
            return new List<ulong>();
        }

        var result = new List<ulong>();
        foreach (var detail in details.EnumerateArray())
        {
            if (!detail.TryGetProperty("result", out var resultElement) ||
                resultElement.GetInt32() != 1 ||
                !detail.TryGetProperty("children", out var children) ||
                children.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var child in children.EnumerateArray())
            {
                if (!child.TryGetProperty("publishedfileid", out var idElement))
                {
                    continue;
                }

                if (child.TryGetProperty("filetype", out var fileType) &&
                    fileType.GetInt32() != 0)
                {
                    continue;
                }

                if (ulong.TryParse(idElement.GetString(), out var childId))
                {
                    AddUnique(result, childId);
                }
            }
        }

        return result;
    }

    private static async Task<IReadOnlyList<string>> InstallGithubModAsync(
        ModpackMod mod,
        string modsRoot,
        CancellationToken cancellationToken
    )
    {
        var uri = await ResolveGithubDownloadAsync(mod, cancellationToken);
        return await InstallZipAsync(uri, modsRoot, cancellationToken);
    }

    private static async Task<Uri> ResolveGithubDownloadAsync(
        ModpackMod mod,
        CancellationToken cancellationToken
    )
    {
        if (!string.IsNullOrWhiteSpace(mod.DownloadUrl))
        {
            return new Uri(mod.DownloadUrl.Trim());
        }

        var repo = (mod.Repo ?? string.Empty).Trim();
        if (repo.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            repo = repo["https://github.com/".Length..];
        }
        repo = repo.Trim('/');
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            repo = repo[..^4];
        }
        if (repo.Length == 0 || repo.Count(character => character == '/') != 1)
        {
            throw new InvalidOperationException("GitHub mod has no valid repo.");
        }

        var releaseUrl = string.IsNullOrWhiteSpace(mod.Tag)
            ? $"https://api.github.com/repos/{repo}/releases/latest"
            : $"https://api.github.com/repos/{repo}/releases/tags/{Uri.EscapeDataString(mod.Tag.Trim())}";
        try
        {
            var json = await HttpRetry.RunAsync(
                () => Http.GetStringAsync(releaseUrl, cancellationToken),
                cancellationToken);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("assets", out var assets) &&
                assets.ValueKind == JsonValueKind.Array)
            {
                var candidates = assets.EnumerateArray()
                    .Select(asset => new
                    {
                        Name = asset.TryGetProperty("name", out var name)
                            ? name.GetString() ?? string.Empty
                            : string.Empty,
                        Url = asset.TryGetProperty("browser_download_url", out var url)
                            ? url.GetString()
                            : null
                    })
                    .Where(asset => !string.IsNullOrWhiteSpace(asset.Url))
                    .ToList();

                var selected = string.IsNullOrWhiteSpace(mod.Asset)
                    ? candidates.FirstOrDefault(candidate =>
                        candidate.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    : candidates.FirstOrDefault(candidate =>
                          candidate.Name.Equals(
                              mod.Asset.Trim(),
                              StringComparison.OrdinalIgnoreCase
                          )) ??
                      candidates.FirstOrDefault(candidate =>
                          candidate.Name.EndsWith(
                              mod.Asset.Trim(),
                              StringComparison.OrdinalIgnoreCase
                          ));

                if (selected?.Url is not null)
                {
                    return new Uri(selected.Url);
                }
            }

            if (root.TryGetProperty("zipball_url", out var zipball) &&
                zipball.GetString() is { Length: > 0 } zipballUrl)
            {
                return new Uri(zipballUrl);
            }
        }
        catch (HttpRequestException exception) when (
            exception.StatusCode == HttpStatusCode.NotFound &&
            string.IsNullOrWhiteSpace(mod.Tag)
        )
        {
            var repoJson = await HttpRetry.RunAsync(
                () => Http.GetStringAsync(
                    $"https://api.github.com/repos/{repo}",
                    cancellationToken
                ),
                cancellationToken);
            using var document = JsonDocument.Parse(repoJson);
            var branch = document.RootElement.TryGetProperty("default_branch", out var branchElement)
                ? branchElement.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(branch))
            {
                return new Uri(
                    $"https://codeload.github.com/{repo}/zip/refs/heads/{Uri.EscapeDataString(branch)}"
                );
            }
        }

        throw new InvalidOperationException($"No download asset was found for GitHub mod {repo}.");
    }

    private static async Task<IReadOnlyList<string>> InstallZipAsync(
        Uri uri,
        string modsRoot,
        CancellationToken cancellationToken
    )
    {
        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "PackFrame",
            "modpack-" + Guid.NewGuid().ToString("N")
        );
        var cacheDirectory = Path.Combine(
            Path.GetDirectoryName(modsRoot) ?? Path.GetTempPath(),
            "downloads"
        );
        var zipPath = GetDownloadCachePath(uri, null, cacheDirectory);
        var extractRoot = tempRoot + "-extract";
        try
        {
            await DownloadAsync(uri, zipPath, null, cancellationToken);
            Directory.CreateDirectory(extractRoot);
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    var destination = Path.GetFullPath(
                        Path.Combine(extractRoot, entry.FullName)
                    );
                    if (!destination.StartsWith(
                            Path.GetFullPath(extractRoot) + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase
                        ))
                    {
                        throw new InvalidOperationException("Downloaded archive is unsafe.");
                    }
                }
            }

            ZipFile.ExtractToDirectory(zipPath, extractRoot, overwriteFiles: true);
            var modRoots = Directory.EnumerateFiles(
                    extractRoot,
                    "About.xml",
                    SearchOption.AllDirectories
                )
                .Where(path => string.Equals(
                    Path.GetFileName(Path.GetDirectoryName(path)),
                    "About",
                    StringComparison.OrdinalIgnoreCase
                ))
                .Select(path => Path.GetDirectoryName(Path.GetDirectoryName(path)))
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var installedIds = new List<string>();
            foreach (var source in modRoots)
            {
                var target = GetAvailableTarget(modsRoot, Path.GetFileName(source));
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, true);
                }

                CopyDirectory(source, target);
                var packageId = ModCatalog.ReadPackageId(target);
                if (!string.IsNullOrWhiteSpace(packageId))
                {
                    installedIds.Add(packageId);
                }
            }

            if (installedIds.Count == 0)
            {
                throw new InvalidOperationException(
                    "The downloaded archive contains no RimWorld mod."
                );
            }

            return installedIds;
        }
        finally
        {
            TryDeleteDirectory(extractRoot);
            TryDelete(zipPath);
            TryDelete(zipPath + ".meta");
        }
    }

    private static IReadOnlyList<string> InstallLocalMod(
        ModpackMod mod,
        string modsRoot,
        RimWorldInstallation game,
        string packRoot
    )
    {
        if (string.IsNullOrWhiteSpace(mod.Path))
        {
            return Array.Empty<string>();
        }

        var source = Environment.ExpandEnvironmentVariables(mod.Path.Trim());
        if (!Path.IsPathRooted(source))
        {
            throw new InvalidOperationException(
                $"Local mod path must be absolute: {mod.Path}"
            );
        }

        if (!File.Exists(Path.Combine(source, "About", "About.xml")))
        {
            if (!string.IsNullOrWhiteSpace(mod.PackageId))
            {
                return Array.Empty<string>();
            }

            throw new InvalidOperationException($"Local mod was not found: {source}");
        }

        var packageId = ModCatalog.ReadPackageId(source);
        var sourceFull = Path.GetFullPath(source);
        var modsRootFull = Path.GetFullPath(modsRoot);
        var gameMods = string.IsNullOrWhiteSpace(game.GamePath)
            ? null
            : Path.GetFullPath(Path.Combine(game.GamePath, "Mods"));
        if (sourceFull.StartsWith(
                modsRootFull + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            ) ||
            (gameMods is not null &&
             sourceFull.StartsWith(
                 gameMods + Path.DirectorySeparatorChar,
                 StringComparison.OrdinalIgnoreCase
             )))
        {
            return string.IsNullOrWhiteSpace(packageId)
                ? Array.Empty<string>()
                : new[] { packageId };
        }

        var target = GetAvailableTarget(modsRoot, Path.GetFileName(sourceFull));
        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }

        CopyDirectory(sourceFull, target);
        var installedId = ModCatalog.ReadPackageId(target);
        return string.IsNullOrWhiteSpace(installedId)
            ? Array.Empty<string>()
            : new[] { installedId };
    }

    private static async Task<Dictionary<string, string>> ApplyLocalModOverlaysAsync(
        ModpackDefinition pack,
        string sourceModsRoot,
        string targetModsRoot,
        IEnumerable<Uri?> archiveUris,
        string downloadCacheDirectory,
        IReadOnlyDictionary<string, string> recordedOverlays,
        bool reuseAppliedOverlays,
        List<string> downloadedOverlayPaths,
        List<string> replacedModFolders,
        Action<string>? status,
        string? language,
        CancellationToken cancellationToken,
        List<string>? skippedStages = null,
        Action<string>? overlayStatus = null
    )
    {
        var recorded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in recordedOverlays)
        {
            recorded[pair.Key] = pair.Value;
        }
        var applied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (reuseAppliedOverlays)
        {
            foreach (var pair in recorded)
            {
                applied[pair.Key] = pair.Value;
            }
        }
        var overlayBases = archiveUris
            .Where(uri => uri is not null && IsObjectStoreUri(uri))
            .Select(uri => uri!)
            .DistinctBy(uri => uri.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (overlayBases.Count == 0)
        {
            return applied;
        }

        var packageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in (pack.Mods ?? new List<ModpackMod>())
                     .Where(mod => mod is not null && NormalizeSource(mod) == "local"))
        {
            var packageId = NormalizePackageId(mod.PackageId);
            if (!string.IsNullOrWhiteSpace(packageId))
            {
                packageIds.Add(packageId);
            }
        }
        if (Directory.Exists(sourceModsRoot))
        {
            foreach (var directory in Directory.EnumerateDirectories(sourceModsRoot))
            {
                var packageId = ModCatalog.ReadPackageId(directory);
                if (!string.IsNullOrWhiteSpace(packageId))
                {
                    packageIds.Add(packageId);
                }
            }
        }

        status?.Invoke(OperationText.CheckOverlays(language));
        foreach (var packageId in packageIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                recorded.TryGetValue(packageId, out var recordedName);
                var recordedVersion = string.IsNullOrWhiteSpace(recordedName)
                    ? 0
                    : OverlayVersion(recordedName, packageId);
                var found = await FindOverlayAsync(
                    overlayBases,
                    packageId,
                    recordedName,
                    recordedVersion,
                    cancellationToken
                );
                if (found is null)
                {
                    continue;
                }
                var overlayUri = found.Value.Uri;
                var overlayName = found.Value.Name;
                if (reuseAppliedOverlays &&
                    !string.IsNullOrWhiteSpace(recordedName) &&
                    string.Equals(recordedName, overlayName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var downloadingText = OperationText.DownloadOverlay(language, packageId);
                status?.Invoke(downloadingText);
                overlayStatus?.Invoke(downloadingText);
                var overlayPath = GetDownloadCachePath(
                    overlayUri,
                    pack.Revision,
                    downloadCacheDirectory
                );
                await DownloadAsync(
                    overlayUri,
                    overlayPath,
                    status,
                    cancellationToken,
                    language,
                    progressStatus: overlayStatus
                );
                downloadedOverlayPaths.Add(overlayPath);

                var extractRoot = Path.Combine(
                    Path.GetTempPath(),
                    "PackFrame",
                    "overlay-" + Guid.NewGuid().ToString("N")
                );
                try
                {
                    Directory.CreateDirectory(extractRoot);
                    await Task.Run(
                        () => ExtractModsArchive(
                            overlayPath,
                            extractRoot,
                            status,
                            language,
                            cancellationToken
                        ),
                        cancellationToken
                    );
                    var overlayModRoot = FindOverlayModRoot(extractRoot)
                        ?? throw new InvalidDataException(
                            $"Overlay archive for {packageId} contains no RimWorld mod."
                        );
                    var overlayPackageId = ModCatalog.ReadPackageId(overlayModRoot);
                    if (!string.IsNullOrWhiteSpace(overlayPackageId) &&
                        !string.Equals(
                            overlayPackageId,
                            packageId,
                            StringComparison.OrdinalIgnoreCase
                        ))
                    {
                        throw new InvalidDataException(
                            $"Overlay packageId {overlayPackageId} does not match {packageId}."
                        );
                    }

                    var existing = Directory.Exists(sourceModsRoot)
                        ? Directory
                            .EnumerateDirectories(sourceModsRoot)
                            .Where(directory => string.Equals(
                                ModCatalog.ReadPackageId(directory),
                                packageId,
                                StringComparison.OrdinalIgnoreCase
                            ))
                            .ToList()
                        : new List<string>();
                    var folderName = existing.Count > 0
                        ? Path.GetFileName(existing[0])
                        : Path.GetFileName(overlayModRoot);
                    if (string.IsNullOrWhiteSpace(folderName))
                    {
                        folderName = packageId;
                    }

                    var target = Path.Combine(targetModsRoot, folderName);
                    var unique = 1;
                    while ((Directory.Exists(target) || File.Exists(target)) &&
                           !existing.Any(path => string.Equals(
                               Path.GetFullPath(path),
                               Path.GetFullPath(target),
                               StringComparison.OrdinalIgnoreCase
                           )))
                    {
                        target = Path.Combine(targetModsRoot, folderName + "-" + unique);
                        unique++;
                    }

                    var sameRoot = string.Equals(
                        Path.GetFullPath(sourceModsRoot),
                        Path.GetFullPath(targetModsRoot),
                        StringComparison.OrdinalIgnoreCase
                    );
                    var temporaryTarget = target + ".overlay-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        CopyDirectory(overlayModRoot, temporaryTarget);
                        if (sameRoot)
                        {
                            foreach (var directory in existing)
                            {
                                if (Directory.Exists(directory))
                                {
                                    Directory.Delete(directory, true);
                                }
                            }
                        }
                        if (Directory.Exists(target))
                        {
                            Directory.Delete(target, true);
                        }
                        Directory.Move(temporaryTarget, target);
                    }
                    finally
                    {
                        TryDeleteDirectory(temporaryTarget);
                    }

                    applied[packageId] = overlayName;
                    var relative = "Mods/" + Path.GetFileName(target);
                    if (!replacedModFolders.Contains(relative, StringComparer.OrdinalIgnoreCase))
                    {
                        replacedModFolders.Add(relative);
                    }
                }
                finally
                {
                    TryDeleteDirectory(extractRoot);
                }
            }
            catch (Exception exception) when (
                skippedStages is not null && !cancellationToken.IsCancellationRequested)
            {
                AppLog.Error("Apply local mod overlay: " + packageId, exception);
                skippedStages.Add(FormatSkippedStage(
                    language,
                    OperationText.Choose(
                        language,
                        $"Local mod overlay ({packageId})",
                        $"本地模组覆盖包（{packageId}）",
                        $"本機模組覆蓋包（{packageId}）",
                        $"ローカル MOD 上書きパッケージ（{packageId}）"
                    ),
                    exception.Message
                ));
            }
        }

        return applied;
    }

    private static async Task<(Uri Uri, string Name)?> FindOverlayAsync(
        IReadOnlyList<Uri> overlayBases,
        string packageId,
        string? recordedName,
        int recordedVersion,
        CancellationToken cancellationToken
    )
    {
        foreach (var baseUri in overlayBases)
        {
            var start = recordedVersion + 1;
            (Uri Uri, string Name)? found = null;
            for (var version = start; version < start + 100; version++)
            {
                var candidate = await FindOverlayVersionAsync(
                    baseUri,
                    packageId,
                    version,
                    cancellationToken
                );
                if (candidate is null)
                {
                    break;
                }
                found = candidate;
            }
            if (found is not null)
            {
                return found;
            }

            if (!string.IsNullOrWhiteSpace(recordedName))
            {
                var candidate = BuildSiblingUri(baseUri, recordedName);
                if (await ObjectExistsAsync(candidate, cancellationToken))
                {
                    return (candidate, recordedName);
                }
            }

            if (recordedVersion == 0)
            {
                foreach (var extension in new[] { ".zip", ".7z" })
                {
                    var candidate = BuildOverlayUri(baseUri, packageId, extension, null);
                    if (await ObjectExistsAsync(candidate, cancellationToken))
                    {
                        return (candidate, ArchiveFileName(candidate));
                    }
                }
            }
        }

        return null;
    }

    private static async Task<(Uri Uri, string Name)?> FindOverlayVersionAsync(
        Uri baseUri,
        string packageId,
        int version,
        CancellationToken cancellationToken
    )
    {
        foreach (var extension in new[] { ".zip", ".7z" })
        {
            var candidate = BuildOverlayUri(baseUri, packageId, extension, version);
            if (await ObjectExistsAsync(candidate, cancellationToken))
            {
                return (candidate, ArchiveFileName(candidate));
            }
        }

        return null;
    }

    internal static bool ShouldReuseBaseArchive(string? archiveName, string? installedName)
    {
        if (string.IsNullOrWhiteSpace(archiveName))
        {
            return false;
        }

        return string.Equals(installedName, archiveName, StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrWhiteSpace(installedName) && ArchiveVersion(archiveName) == 0);
    }

    internal static int OverlayVersion(string fileName, string packageId)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (!stem.StartsWith(packageId, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var rest = stem[packageId.Length..];
        if (rest.Length < 2 || rest[0] != '_')
        {
            return 0;
        }

        return int.TryParse(
            rest[1..],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var version) && version > 0
            ? version
            : 0;
    }

    internal static string ArchiveFileName(Uri uri) =>
        Uri.UnescapeDataString(uri.Segments.Length > 0
            ? uri.Segments[^1]
            : Path.GetFileName(uri.LocalPath));

    internal static int ArchiveVersion(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var underscore = stem.LastIndexOf('_');
        if (underscore < 0 || underscore == stem.Length - 1)
        {
            return 0;
        }

        return int.TryParse(
            stem[(underscore + 1)..],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var version) && version > 0
            ? version
            : 0;
    }

    private static string? FindOverlayModRoot(string extractRoot)
    {
        var candidates = Directory
            .EnumerateFiles(extractRoot, "About.xml", SearchOption.AllDirectories)
            .Where(path => string.Equals(
                Path.GetFileName(Path.GetDirectoryName(path)),
                "About",
                StringComparison.OrdinalIgnoreCase
            ))
            .Select(path => Path.GetDirectoryName(Path.GetDirectoryName(path)))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count > 0)
        {
            return candidates[0];
        }

        return Directory.EnumerateDirectories(extractRoot).FirstOrDefault();
    }

    private static Uri BuildSiblingUri(Uri archiveUri, string fileName)
    {
        var builder = new UriBuilder(archiveUri);
        var path = builder.Path;
        var slash = path.LastIndexOf('/');
        builder.Path = (slash >= 0 ? path[..(slash + 1)] : "/") +
            Uri.EscapeDataString(fileName);
        builder.Query = string.Empty;
        return builder.Uri;
    }

    private static Uri BuildOverlayUri(
        Uri archiveUri,
        string packageId,
        string extension,
        int? version
    )
    {
        var builder = new UriBuilder(archiveUri);
        var path = builder.Path;
        var slash = path.LastIndexOf('/');
        var suffix = version is null
            ? string.Empty
            : "_" + version.Value.ToString(CultureInfo.InvariantCulture);
        builder.Path = (slash >= 0 ? path[..(slash + 1)] : "/") +
            Uri.EscapeDataString(packageId) + suffix + extension;
        builder.Query = string.Empty;
        return builder.Uri;
    }

    private static bool IsObjectStoreUri(Uri uri) =>
        uri.Host.EndsWith(".aliyuncs.com", StringComparison.OrdinalIgnoreCase) ||
        uri.Host.EndsWith(".r2.dev", StringComparison.OrdinalIgnoreCase) ||
        uri.Host.EndsWith(".cloudflarestorage.com", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> ObjectExistsAsync(
        Uri uri,
        CancellationToken cancellationToken
    )
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            using var response = await Http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken
            );
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static Uri? ResolveModsArchiveUri(ModpackDefinition pack) =>
        ResolveArchiveUri(pack, pack.ModsArchive);

    private static Uri? ResolveR2ArchiveUri(ModpackDefinition pack) =>
        ResolveArchiveUri(pack, pack.ModsArchiveR2);

    private static Uri? ResolveArchiveUri(ModpackDefinition pack, string? value)
    {
        var archive = value?.Trim();
        if (string.IsNullOrWhiteSpace(archive))
        {
            return null;
        }

        if (Uri.TryCreate(archive, UriKind.Absolute, out var absolute))
        {
            return absolute;
        }

        if (string.IsNullOrWhiteSpace(pack.Repo) ||
            string.IsNullOrWhiteSpace(pack.Ref))
        {
            return null;
        }

        var path = string.Join(
            "/",
            archive.TrimStart('/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString)
        );
        return new Uri(
            $"https://raw.githubusercontent.com/{pack.Repo.Trim()}/{pack.Ref.Trim()}/{path}"
        );
    }
    private static void ExtractModsArchive(
        string archivePath,
        string target,
        Action<string>? status,
        string? language,
        CancellationToken cancellationToken
    )
    {
        Directory.CreateDirectory(target);
        var root = Path.GetFullPath(target);
        var prefix = root.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar
        ) + Path.DirectorySeparatorChar;
        var stopwatch = Stopwatch.StartNew();
        var lastReport = TimeSpan.FromMilliseconds(-500);
        var completed = 0;
        long bytesWritten = 0;

        if (!IsSevenZipArchive(archivePath))
        {
            using var archive = ZipFile.OpenRead(archivePath);
            var entries = archive.Entries
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
                .ToList();
            var total = entries.Count;
            var totalBytes = entries.Sum(entry => entry.Length);

            void Report(string currentFile, bool force = false)
            {
                var elapsed = stopwatch.Elapsed;
                if (!force && elapsed - lastReport < TimeSpan.FromMilliseconds(350))
                {
                    return;
                }

                lastReport = elapsed;
                status?.Invoke(OperationText.ExtractProgress(
                    language,
                    completed,
                    total,
                    bytesWritten,
                    totalBytes,
                    currentFile,
                    elapsed
                ));
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = GetArchiveDestination(root, prefix, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (File.Exists(destination) && new FileInfo(destination).Length == entry.Length)
                {
                    completed++;
                    bytesWritten += entry.Length;
                    Report(entry.FullName);
                    continue;
                }

                using (var input = entry.Open())
                using (var output = File.Create(destination)) input.CopyTo(output);

                completed++;
                bytesWritten += entry.Length;
                Report(entry.FullName);
            }

            Report(string.Empty, true);
            return;
        }

        using var sevenZip = ArchiveFactory.OpenArchive(archivePath);
        var sevenZipEntries = sevenZip.Entries
            .Where(entry => !entry.IsDirectory)
            .ToList();
        var sevenZipTotal = sevenZipEntries.Count;
        var sevenZipTotalBytes = sevenZipEntries.Sum(entry => Math.Max(0, entry.Size));

        void ReportSevenZip(string currentFile, bool force = false)
        {
            var elapsed = stopwatch.Elapsed;
            if (!force && elapsed - lastReport < TimeSpan.FromMilliseconds(350))
            {
                return;
            }

            lastReport = elapsed;
            status?.Invoke(OperationText.ExtractProgress(
                language,
                completed,
                sevenZipTotal,
                bytesWritten,
                sevenZipTotalBytes,
                currentFile,
                elapsed
            ));
        }

        using var reader = sevenZip.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory)
            {
                continue;
            }

            var key = entry.Key?.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var destination = GetArchiveDestination(root, prefix, key);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var expectedSize = Math.Max(0, entry.Size);
            if (File.Exists(destination) && new FileInfo(destination).Length == expectedSize)
            {
                completed++;
                bytesWritten += expectedSize;
                ReportSevenZip(key);
                continue;
            }

            using (var input = reader.OpenEntryStream())
            using (var output = File.Create(destination)) input.CopyTo(output);

            completed++;
            bytesWritten += expectedSize;
            ReportSevenZip(key);
        }

        ReportSevenZip(string.Empty, true);
    }

    // Log window's connectivity test target: the Cloudflare bucket that stores the packs.
    internal static readonly Uri CloudflareArchiveHost =
        new("https://pub-3888178a2c7d45d58686f1e602e8ce0f.r2.dev/");

    // "Ping" for the archive host: a raw TCP connect says whether the network or
    // the proxy refused, which is what the download timeout hides.
    internal static async Task<string> ProbeHostAsync(Uri uri, CancellationToken cancellationToken)
    {
        const int timeoutSeconds = 3;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            await client.ConnectAsync(uri.Host, uri.Port, limit.Token);
            stopwatch.Stop();
            return $"网络检测：TCP {uri.Host}:{uri.Port} 连接成功，{stopwatch.ElapsedMilliseconds} ms";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return $"网络检测：TCP {uri.Host}:{uri.Port} 超时（{timeoutSeconds} 秒无响应）";
        }
        catch (Exception exception)
        {
            var code = exception is System.Net.Sockets.SocketException socket
                ? $"（{socket.SocketErrorCode}）"
                : string.Empty;
            return $"网络检测：TCP {uri.Host}:{uri.Port} 失败{code}：{exception.Message}";
        }
    }

    private static string GetArchiveDestination(string root, string prefix, string key)
    {
        var normalized = key.Replace('\\', '/');
        var destination = Path.GetFullPath(
            Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar))
        );
        if (!destination.StartsWith(
                prefix,
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal
            ))
        {
            throw new InvalidDataException("Archive entry escapes the target directory.");
        }

        return destination;
    }

    private static bool IsSevenZipArchive(string path)
    {
        Span<byte> signature = stackalloc byte[6];
        using var stream = File.OpenRead(path);
        return stream.Read(signature) == signature.Length &&
               signature[0] == 0x37 &&
               signature[1] == 0x7A &&
               signature[2] == 0xBC &&
               signature[3] == 0xAF &&
               signature[4] == 0x27 &&
               signature[5] == 0x1C;
    }

    private static string GetDownloadCachePath(
        Uri uri,
        long? revision,
        string? cacheDirectory = null
    )
    {
        var key = uri.AbsoluteUri + "|" + (revision?.ToString() ?? "0");
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(key))
        ).ToLowerInvariant();
        var directory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(Path.GetTempPath(), "PackFrame", "downloads")
            : cacheDirectory;
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, hash + ".part");
    }

    internal static async Task DownloadAsync(
        Uri uri,
        string path,
        Action<string>? status,
        CancellationToken cancellationToken,
        string? language = null,
        bool resume = true,
        Action<long, long?, string?>? downloadProgress = null,
        Action<string>? progressStatus = null
    )
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadOnceAsync(uri, path, progressStatus ?? status, cancellationToken, language, resume, downloadProgress);
                return;
            }
            catch (Exception exception) when (
                attempt < HttpRetry.DefaultAttempts &&
                !cancellationToken.IsCancellationRequested &&
                HttpRetry.IsTransient(exception))
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(Math.Pow(2, attempt)),
                    cancellationToken
                );
            }
        }
    }

    private static async Task DownloadOnceAsync(
        Uri uri,
        string path,
        Action<string>? status,
        CancellationToken cancellationToken,
        string? language,
        bool resume,
        Action<long, long?, string?>? downloadProgress
    )
    {
        var metaPath = path + ".meta";
        var existing = resume && File.Exists(path)
            ? new FileInfo(path).Length
            : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (existing > 0)
        {
            var etag = TryReadText(metaPath);
            if (string.IsNullOrWhiteSpace(etag))
            {
                TryDelete(path);
                existing = 0;
            }
            else
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
                if (System.Net.Http.Headers.EntityTagHeaderValue.TryParse(etag, out var tag))
                    request.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(tag);
            }
        }

        using var response = await DownloadHttp.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );
        if (existing > 0 &&
            response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // Never infer completion when the server cannot confirm the exact size.
            var remoteLength = await TryGetRemoteLengthAsync(uri, cancellationToken);
            if (remoteLength == existing)
            {
                return;
            }

            TryDelete(path);
            TryDelete(metaPath);
            throw new IOException("Cached download does not match the server file.");
        }
        response.EnsureSuccessStatusCode();
        var partial = response.StatusCode == HttpStatusCode.PartialContent;
        if (partial && response.Content.Headers.ContentRange?.From != existing)
        {
            TryDelete(path);
            TryDelete(metaPath);
            throw new InvalidDataException("Server returned an unexpected download range.");
        }
        if (existing > 0 && !partial)
        {
            existing = 0;
            TryDelete(metaPath);
        }

        var contentRange = response.Content.Headers.ContentRange;
        if (partial &&
            existing > 0 &&
            contentRange?.From is { } from &&
            from != existing)
        {
            throw new InvalidDataException("Download range does not match the partial file.");
        }

        var totalLength = partial
            ? contentRange?.Length ??
              (existing + (response.Content.Headers.ContentLength ?? 0))
            : response.Content.Headers.ContentLength ?? 0;
        if (totalLength <= 0)
        {
            var remoteLength = await TryGetRemoteLengthAsync(uri, cancellationToken);
            if (remoteLength is > 0) totalLength = remoteLength.Value;
        }
        var append = partial && existing > 0;
        var responseEtag = response.Headers.ETag?.ToString();
        if (append && !string.IsNullOrWhiteSpace(responseEtag) &&
            !string.Equals(TryReadText(metaPath), responseEtag, StringComparison.Ordinal))
        {
            TryDelete(path);
            TryDelete(metaPath);
            throw new IOException("Cached download ETag changed while resuming.");
        }
        if (!string.IsNullOrWhiteSpace(responseEtag)) TryWriteText(metaPath, responseEtag);
        if (totalLength > MaxDownloadBytes)
        {
            throw new InvalidOperationException("Downloaded file is too large.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(
            path,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None
        );
        var stopwatch = Stopwatch.StartNew();
        var lastBytes = existing;
        var lastSeconds = 0d;
        var lastTaskProgress = stopwatch.Elapsed;
        var buffer = new byte[81920];
        var total = existing;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        while (true)
        {
            idle.CancelAfter(DownloadIdleTimeout);
            int read;
            try
            {
                read = await source.ReadAsync(buffer, idle.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Download stalled for 120 seconds.");
            }

            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > MaxDownloadBytes)
            {
                throw new InvalidOperationException("Downloaded file is too large.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            var now = stopwatch.Elapsed.TotalSeconds;
            if (downloadProgress is not null &&
                (stopwatch.Elapsed - lastTaskProgress >= TimeSpan.FromMilliseconds(500) ||
                 (totalLength > 0 && total == totalLength)))
            {
                downloadProgress(total, totalLength > 0 ? totalLength : null, responseEtag);
                lastTaskProgress = stopwatch.Elapsed;
            }
            if (now - lastSeconds >= 0.5 || total == totalLength)
            {
                var speed = (total - lastBytes) / Math.Max(0.001, now - lastSeconds);
                var progress = totalLength > 0
                    ? $"{FormatBytes(total)} / {FormatBytes(totalLength)} ({total * 100d / totalLength:0.0}%)"
                    : FormatBytes(total);
                status?.Invoke($"{OperationText.Download(language)} {progress}  {FormatBytes(speed)}/s");
                lastBytes = total;
                lastSeconds = now;
            }
        }

        if (totalLength > 0 && total != totalLength)
            throw new IOException($"Download length mismatch: received {total} of {totalLength} bytes.");
    }

    private static async Task<long?> TryGetRemoteLengthAsync(
        Uri uri,
        CancellationToken cancellationToken
    )
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            using var response = await DownloadHttp.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken
            );
            return response.IsSuccessStatusCode
                ? response.Content.Headers.ContentLength
                : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private static string? TryReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryWriteText(string path, string value)
    {
        try
        {
            File.WriteAllText(path, value);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string FormatBytes(double bytes)
    {
        if (bytes >= 1024d * 1024d * 1024d)
        {
            return $"{bytes / (1024d * 1024d * 1024d):0.0} GB";
        }
        if (bytes >= 1024d * 1024d)
        {
            return $"{bytes / (1024d * 1024d):0.0} MB";
        }
        if (bytes >= 1024d)
        {
            return $"{bytes / 1024d:0.0} KB";
        }
        return $"{bytes:0} B";
    }

    private static string NormalizeSource(ModpackMod mod)
    {
        var source = (mod.Source ?? string.Empty).Trim().ToLowerInvariant();
        if (source.Length > 0)
        {
            return source;
        }

        if (!string.IsNullOrWhiteSpace(mod.WorkshopId) ||
            !string.IsNullOrWhiteSpace(mod.WorkshopUrl))
        {
            return "workshop";
        }
        if (!string.IsNullOrWhiteSpace(mod.Repo) ||
            !string.IsNullOrWhiteSpace(mod.DownloadUrl))
        {
            return "github";
        }
        if (!string.IsNullOrWhiteSpace(mod.Path))
        {
            return "local";
        }

        return "package";
    }

    private static string? NormalizePackageId(string? packageId)
    {
        return string.IsNullOrWhiteSpace(packageId) ? null : packageId.Trim();
    }

    private static void AddPackageId(
        string? explicitPackageId,
        IReadOnlyList<string> discoveredPackageIds,
        List<string> packageIds,
        HashSet<string> resolvedPackageIds
    )
    {
        if (!string.IsNullOrWhiteSpace(explicitPackageId))
        {
            AddUniquePackageId(explicitPackageId, packageIds, resolvedPackageIds);
        }

        foreach (var packageId in discoveredPackageIds)
        {
            AddUniquePackageId(packageId, packageIds, resolvedPackageIds);
        }
    }

    private static void AddUniquePackageId(
        string packageId,
        List<string> packageIds,
        HashSet<string> resolvedPackageIds
    )
    {
        var normalized = NormalizePackageId(packageId);
        if (normalized is not null && resolvedPackageIds.Add(normalized))
        {
            packageIds.Add(normalized);
        }
    }

    private static string? ReadWorkshopPackageId(string? workshopPath, ulong id)
    {
        if (string.IsNullOrWhiteSpace(workshopPath))
        {
            return null;
        }

        return ModCatalog.ReadPackageId(Path.Combine(workshopPath, id.ToString()));
    }

    private static string GetAvailableTarget(string root, string name)
    {
        var safeName = string.Concat(
            (name ?? string.Empty)
                .Select(character => Path.GetInvalidFileNameChars().Contains(character)
                    ? '_'
                    : character)
        ).Trim();
        if (safeName.Length == 0)
        {
            safeName = "mod";
        }

        var target = Path.Combine(root, safeName);
        var suffix = 2;
        while (Directory.Exists(target))
        {
            target = Path.Combine(root, $"{safeName}_{suffix}");
            suffix++;
        }

        return target;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var directory in Directory.EnumerateDirectories(
            source,
            "*",
            SearchOption.AllDirectories
        ))
        {
            Directory.CreateDirectory(Path.Combine(
                target,
                Path.GetRelativePath(source, directory)
            ));
        }

        foreach (var file in Directory.EnumerateFiles(
            source,
            "*",
            SearchOption.AllDirectories
        ))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static void AddUnique<T>(ICollection<T> target, T value)
    {
        if (!target.Contains(value))
        {
            target.Add(value);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PackFrame/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static HttpClient CreateDownloadClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PackFrame/1.0");
        return client;
    }
}





