using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PackFrame;

public sealed class ModpackListItem
{
    public required ModpackEntry Entry { get; init; }

    public string Name => string.IsNullOrWhiteSpace(Entry.Name)
        ? Entry.Id ?? "Modpack"
        : Entry.Name;

    public string Summary => Entry.Summary ?? string.Empty;

    public string CountText { get; init; } = string.Empty;
}

public sealed class ModpackModRow
{
    public required string Name { get; init; }
    public required string Detail { get; init; }
    public required string GameVersion { get; init; }
}

public sealed class ModpackInstallStepRow
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Detail { get; set; } = string.Empty;
    public bool IsDone { get; set; }
    public bool IsCurrent { get; set; }
    public bool ShowConnector => HasPrevious;
    public bool ShowBottomConnector { get; set; }
    public bool HasPrevious { get; set; }
    public Avalonia.Media.IBrush NodeBrush => IsDone
        ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#54C49A"))
        : Avalonia.Media.Brushes.Transparent;
    public Avalonia.Media.IBrush NodeBorderBrush => IsDone
        ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#54C49A"))
        : IsCurrent
            ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#72AFFF"))
            : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#344155"));
    public Avalonia.Media.IBrush ConnectorBrush => PreviousIsDone
        ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#54C49A"))
        : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#344155"));
    public Avalonia.Media.IBrush BottomConnectorBrush => IsDone
        ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#54C49A"))
        : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#344155"));
    public bool PreviousIsDone { get; set; }
    public Avalonia.Media.IBrush TitleBrush => IsCurrent
        ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#EAF1F8"))
        : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#9AA7B8"));
    public string Marker => IsDone ? "✓" : string.Empty;
    public Avalonia.Media.FontWeight TitleWeight => IsCurrent
        ? Avalonia.Media.FontWeight.SemiBold
        : Avalonia.Media.FontWeight.Normal;
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

public partial class ModpackWindow : UserControl
{
    private readonly TaskCompletionSource<ModpackInstallResult?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _started;

    /// <summary>Completes when the page is left; the host keeps showing the list afterwards.</summary>
    public Task<ModpackInstallResult?> Completion => _completion.Task;

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;
    private static readonly HttpClient ImageHttp = CreateImageHttpClient();

    private readonly AppConfig? _config;
    private readonly RimWorldInstallation? _game;
    private readonly string? _packRoot;
    private readonly ManagedInstance? _currentInstance;
    private readonly string _language;

    private List<ModpackListItem> _items = new();
    private Uri? _indexUri;
    private ModpackDefinition? _selectedPack;
    private string? _workshopUrl;
    private ModpackListItem? _selectedItem;
    private Bitmap? _coverBitmap;
    private MemoryStream? _coverStream;
    private bool _busy;
    private bool _canInstall;
    private bool _canApplyConfig;
    private bool _closed;
    private CancellationTokenSource? _operationCancellation;
    private ArchiveDownloadControl? _archiveDownloadControl;
    private bool _resumeDownloadRequested;
    private int _detailVersion;
    private CancellationTokenSource? _coverCancellation;
    private readonly Dictionary<string, byte[]> _coverCache = new();
    private long _coverCacheBytes;
    private bool _pendingUseSteamCmd;
    private bool _pendingSkipLocalModsDownload;
    private bool _pendingSkipWorkshopDownload;
    private bool _pendingApplyConfigOnly;
    private string? _pendingModeKey;
    private string? _selectedInstallTarget;
    private ManagedInstance? _installTargetInstance;
    private ModpackInstallTask? _installTask;
    private readonly List<ModpackInstallStepRow> _installStepRows = new();

    public ModpackWindow()
    {
        InitializeComponent();
        _language = Localization.English;
    }

    public bool ConfigApplied { get; private set; }

    public ModpackWindow(
        AppConfig config,
        RimWorldInstallation game,
        string packRoot,
        ManagedInstance? currentInstance
    )
        : this()
    {
        _config = config;
        _game = game;
        _packRoot = packRoot;
        _currentInstance = currentInstance;
        _language = config.Language ?? Localization.English;

        ApplyLocalization();
        var indexUrl = ModpackService.StartupIndexUrl(config.ModpackIndexUrl);
        RepoBox.Text = indexUrl;
        config.ModpackIndexUrl = indexUrl;
        config.Save();
        KeyDown += OnWindowKeyDown;
    }

    public async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        await LoadIndexAsync();
    }

    /// <summary>Leaves the page; refuses while a download is writing files.</summary>
    public bool TryClose(ModpackInstallResult? result = null)
    {
        if (_committingUpdate) return false;
        if (_closed) return true;
        if (_busy)
        {
            _operationCancellation?.Cancel();
            _busy = false;
            _operationCancellation = null;
        }
        _closed = true;
        _operationCancellation?.Cancel();
        _catalogVersion++;
        _catalogCancellation?.Cancel();
        CancelDetailLoad();
        _coverCancellation?.Cancel();
        DisposeCover();
        _completion.TrySetResult(result);
        return true;
    }

    private void ApplyLocalization()
    {
        var title = Localization.ModpacksTitle(_language);
        Find<TextBlock>("TitleText").Text = title;
        Find<Button>("RefreshButton").Content = Localization.Refresh(_language);
        Find<TextBlock>("RepoLabel").Text = Localization.ModpackRepoLabel(_language);
        Find<TextBox>("RepoBox").PlaceholderText =
            Localization.ModpackRepoWatermark(_language);
        Find<TextBlock>("ListHeader").Text = title;
        Find<TextBlock>("LinkLabel").Text = Localization.ModpackLinkLabel(_language);
        Find<TextBox>("LinkBox").PlaceholderText =
            Localization.ModpackLinkPlaceholder(_language);
        Find<Button>("OpenWorkshopButton").Content =
            Localization.ModpackOpenWorkshop(_language);

        SetButtonText(Find<Button>("InstallButton"), Localization.ModpackInstall(_language));
        SetButtonText(
            Find<Button>("SteamCmdButton"),
            Localization.ModpackSteamCmdInstall(_language)
        );
        SetPrimarySecondaryButtonText(
            Find<Button>("WorkshopOnlyButton"),
            Localization.ModpackWorkshopOnlyInstall(_language)
        );
        SetPrimarySecondaryButtonText(
            Find<Button>("SteamCmdWorkshopOnlyButton"),
            Localization.ModpackWorkshopOnlySteamCmd(_language)
        );
        SetPrimarySecondaryButtonText(Find<Button>("ApplyConfigButton"),
            Localization.ModpackApplyConfig(_language));
        Find<Button>("AdvancedOptionsButton").Content = T(
            "Advanced options", "高级选项", "進階選項", "詳細オプション");
        Find<Button>("CloseButton").Content = Localization.CloseButton(_language);
        Find<Button>("CancelOperationButton").Content =
            Localization.CancelButton(_language);
        Find<Button>("CancelOperationButton").IsVisible = false;
        Find<Button>("CancelUpdateButton").Content = Localization.CancelButton(_language);
        Find<Button>("CancelUpdateButton").IsVisible = false;
        Find<TextBlock>("InstallTargetLabel").Text = T(
            "Install target", "安装目标", "安裝目標", "インストール先");
        Find<Button>("StartInstallButton").Content = T(
            "Start", "开始", "開始", "開始");
        Find<ComboBox>("InstallTargetBox").SelectionChanged += OnInstallTargetChanged;
        Find<ComboBox>("InstallTargetBox").SelectionChanged -= OnInstallTargetChanged;

        var resumeDownload = Find<Button>("ResumeDownloadButton");
        Find<Button>("ResumeTaskButton").Content = T("Continue task", "继续此任务", "繼續此任務", "タスクを再開");
        Find<Button>("DeleteTaskButton").Content = Localization.DeleteButton(_language);
        resumeDownload.Content = OperationText.Choose(
            _language,
            "Refresh and resume",
            "刷新并继续下载",
            "刷新並繼續下載",
            "更新して再開"
        );
        ToolTip.SetTip(
            resumeDownload,
            OperationText.Choose(
                _language,
                "Cancel the current connection and retry from the saved partial download.",
                "取消当前连接，从已保存的断点继续下载。",
                "取消目前連線，從已儲存的斷點繼續下載。",
                "現在の接続を中止し、保存済みの途中データから再開します。"
            )
        );

        var ossFallback = Find<Button>("OssFallbackButton");
        ossFallback.Content = OperationText.Choose(
            _language,
            "Switch to Aliyun OSS (traffic is expensive)",
            "换为阿里云 OSS 下载",
            "換為阿里雲 OSS 下載",
            "Aliyun OSS に切り替え（通信量が高い）"
        );
        ToolTip.SetTip(
            ossFallback,
            OperationText.Choose(
                _language,
                "Aliyun OSS egress is 0.5 CNY/GB.",
                "阿里云 OSS 的下载流量0.5元/GB。",
                "阿里雲 OSS 的下載流量0.5元/GB。",
                "Cloudflare R2 が使えない場合を除き、Aliyun OSS は使用しないでください。通信量が高額です。"
            )
        );

        Find<TextBlock>("StatusText").Text = Localization.ModpackNoUrl(_language);
        SetControls(true);
    }

    private static void SetButtonText(Button button, string text)
    {
        SetButtonText(button, text, ThemeService.PrimaryTextBrush, ThemeService.SecondaryTextBrush);
    }

    private static void SetPrimarySecondaryButtonText(Button button, string text)
    {
        SetButtonText(button, text, ThemeService.PrimaryTextBrush, ThemeService.SecondaryTextBrush);
    }

    private static void SetButtonText(Button button, string text, IBrush primaryBrush, IBrush secondaryBrush)
    {
        var panel = new StackPanel
        {
            Spacing = 1
        };
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            panel.Children.Add(new TextBlock
            {
                Text = lines[i],
                FontSize = i == 0 ? 14 : 10,
                Foreground = i == 0 ? primaryBrush : secondaryBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
        }

        button.Content = panel;
    }

    private T Find<T>(string name) where T : Control
    {
        return this.FindControl<T>(name)
            ?? throw new InvalidOperationException($"{name} was not found.");
    }

    private async void OnPackSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_closed || _busy || _applyingCatalog || sender is not ListBox list ||
            list.SelectedItem is not ModpackListItem item ||
            _indexUri is null)
        {
            return;
        }

        await LoadPackAsync(item);
    }

    private async Task LoadPackAsync(ModpackListItem item, bool forceRefresh = false)
    {
        if (_closed || _busy || _indexUri is null)
        {
            return;
        }

        CancelDetailLoad();
        var version = _detailVersion;
        var indexUri = _indexUri;
        var key = ModpackDetailsCache.GetKey(item.Entry, indexUri);
        var saved = ModpackDetailsCache.Shared.LoadLocal(item.Entry, indexUri);
        _selectedItem = item;
        _selectedPack = null;
        if (saved is not null)
        {
            ShowSelectedPack(saved.Pack, item, version);
            SetControls(true);
            if (!forceRefresh && _checkedPackDetails.Contains(key)) return;
        }
        else
        {
            ClearDetail(T($"Loading {item.Name}...", $"正在读取 {item.Name}...",
                $"正在讀取 {item.Name}...", $"{item.Name} を読み込み中..."));
        }
        using var cancellation = new CancellationTokenSource();
        _detailCancellation = cancellation;
        SetControls(true);

        try
        {
            var snapshot = await ModpackDetailsCache.Shared.RefreshAsync(item.Entry, indexUri, cancellation.Token);
            if (_closed || _busy || version != _detailVersion ||
                !ReferenceEquals(_detailCancellation, cancellation))
            {
                return;
            }

            _checkedPackDetails.Add(key);
            if (saved is null || saved.ContentHash != snapshot.ContentHash)
                ShowSelectedPack(snapshot.Pack, item, version);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!_closed && version == _detailVersion)
            {
                if (saved is null)
                    ClearDetail(Localization.ModpackLoadFailed(_language, exception.Message));
                else
                    Find<TextBlock>("StatusText").Text = T("Using saved pack details.",
                        "正在使用本地合集详情。", "正在使用本機合集詳情。", "保存済みの詳細を表示しています。");
            }
        }
        finally
        {
            if (ReferenceEquals(_detailCancellation, cancellation))
            {
                _detailCancellation = null;
                if (!_closed) SetControls(true);
            }
        }
    }

    private void ShowPack(ModpackDefinition pack, ModpackListItem item)
    {
        var title = string.IsNullOrWhiteSpace(pack.Name) ? item.Name : pack.Name;
        Find<SelectableTextBlock>("PackTitle").Text = title;
        Find<SelectableTextBlock>("PackDescription").Text =
            string.IsNullOrWhiteSpace(pack.Description)
                ? Localization.ModpackNoDescription(_language)
                : pack.Description;

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(pack.Author))
        {
            meta.Add($"{Localization.FieldAuthor(_language)}: {pack.Author}");
        }
        if (!string.IsNullOrWhiteSpace(pack.GameVersion))
        {
            meta.Add($"{Localization.ModpackGameVersionLabel(_language)}: {pack.GameVersion}");
        }
        var collectionId = ModpackService.ParseWorkshopId(pack.WorkshopCollectionId) ??
            ModpackService.ParseWorkshopId(pack.WorkshopUrl);
        if (collectionId is not null)
        {
            meta.Add(Localization.ModpackWorkshopCollection(
                _language,
                collectionId.Value.ToString()
            ));
        }
        Find<SelectableTextBlock>("PackMeta").Text = string.Join("  ·  ", meta);

        _workshopUrl = !string.IsNullOrWhiteSpace(pack.WorkshopUrl)
            ? pack.WorkshopUrl.Trim()
            : collectionId is null
                ? null
                : $"https://steamcommunity.com/sharedfiles/filedetails/?id={collectionId}";
        if (!string.IsNullOrWhiteSpace(_workshopUrl) &&
            (!Uri.TryCreate(_workshopUrl, UriKind.Absolute, out var workshopUri) ||
             (workshopUri.Scheme != "http" && workshopUri.Scheme != "https")))
        {
            _workshopUrl = null;
        }
        Find<TextBox>("LinkBox").Text = _workshopUrl ?? string.Empty;

        var rows = BuildModRows(pack);
        Find<TextBlock>("ModsHeader").Text =
            Localization.ModpackModsHeader(_language) +
            (rows.Count > 0 ? $" ({rows.Count})" : string.Empty);
        Find<ItemsControl>("ModList").ItemsSource = rows;

        var empty = Find<TextBlock>("EmptyModsText");
        empty.IsVisible = rows.Count == 0;
        empty.Text = collectionId is not null
            ? Localization.ModpackCollectionOnly(
                _language,
                collectionId.Value.ToString()
            )
            : Localization.ModpackNoMods(_language);

        _canInstall = rows.Count > 0 ||
            (pack.PackageIds?.Count ?? 0) > 0 ||
            collectionId is not null;
        _canApplyConfig = _currentInstance is not null && !_currentInstance.IsDamaged &&
            !_currentInstance.IsScratch &&
            !_currentInstance.IsOfficial &&
            !string.IsNullOrWhiteSpace(_currentInstance.ConfigDirectoryPath) &&
            !string.IsNullOrWhiteSpace(pack.ConfigBaseUrl) &&
            (pack.ConfigFiles?.Count ?? 0) > 0;
        Find<Button>("InstallButton").IsEnabled = _canInstall && !_busy;
        Find<Button>("SteamCmdButton").IsEnabled = _canInstall && !_busy;
        Find<Button>("ApplyConfigButton").IsEnabled =
            _canApplyConfig && !_busy;
    }

    private List<ModpackModRow> BuildModRows(ModpackDefinition pack)
    {
        var rows = new List<ModpackModRow>();
        foreach (var mod in (pack.Mods ?? new List<ModpackMod>())
                     .Where(item => item is not null))
        {
            var name = mod.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = mod.PackageId;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = mod.WorkshopId;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = mod.Repo;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "Mod";
            }

            var detail = mod.PackageId;
            if (string.IsNullOrWhiteSpace(detail))
            {
                detail = mod.WorkshopId ?? mod.WorkshopUrl;
            }
            if (string.IsNullOrWhiteSpace(detail))
            {
                detail = mod.Repo ?? mod.DownloadUrl;
            }
            if (string.IsNullOrWhiteSpace(detail))
            {
                detail = mod.Path;
            }
            if (string.IsNullOrWhiteSpace(detail))
            {
                detail = Localization.ModpackPackageUnknown(_language);
            }

            rows.Add(new ModpackModRow
            {
                Name = name,
                Detail = detail,
                GameVersion = GameVersionLabel(pack.GameVersion)
            });
        }

        return rows;
    }

    private static string GameVersionLabel(string? version)
    {
        var text = (version ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        var first = text.IndexOf('.');
        if (first <= 0)
        {
            return text;
        }

        var second = text.IndexOf('.', first + 1);
        var minor = second > first + 1
            ? text[(first + 1)..second]
            : text[(first + 1)..];
        minor = new string(minor.TakeWhile(char.IsDigit).ToArray());
        return minor.Length == 0 ? text : $"{text[..first]}.{minor}";
    }

    private async Task LoadCoverAsync(string? image, int version)
    {
        _coverCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _coverCancellation = cancellation;
        if (string.IsNullOrWhiteSpace(image) || _indexUri is null)
        {
            _coverCancellation = null;
            SetCover(null);
            return;
        }

        try
        {
            var uri = new Uri(_indexUri, image);
            if (!_coverCache.TryGetValue(uri.AbsoluteUri, out var bytes))
            {
                bytes = await ImageHttp.GetByteArrayAsync(uri, cancellation.Token);
                if (bytes.Length <= 4 * 1024 * 1024)
                {
                    if (_coverCacheBytes + bytes.Length > 16 * 1024 * 1024)
                    { _coverCache.Clear(); _coverCacheBytes = 0; }
                    _coverCache[uri.AbsoluteUri] = bytes;
                    _coverCacheBytes += bytes.Length;
                }
            }
            if (_closed || version != _detailVersion || cancellation.IsCancellationRequested)
            {
                return;
            }

            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes);
                return Bitmap.DecodeToHeight(stream, 480);
            }, cancellation.Token);
            if (_closed || version != _detailVersion || cancellation.IsCancellationRequested)
            { bitmap.Dispose(); return; }
            SetCover(bitmap);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            AppLog.Error("Load pack cover: " + image, exception);
            if (!_closed && version == _detailVersion)
            {
                SetCover(null);
            }
        }
        finally
        {
            if (ReferenceEquals(_coverCancellation, cancellation)) _coverCancellation = null;
        }
    }

    private void SetCover(Bitmap? bitmap, MemoryStream? stream = null)
    {
        var image = Find<Image>("CoverImage");
        image.Source = bitmap;
        _coverBitmap?.Dispose();
        _coverStream?.Dispose();
        _coverBitmap = bitmap;
        _coverStream = stream;
    }

    private void ClearDetail(string status)
    {
        _coverCancellation?.Cancel();
        _canInstall = false;
        _canApplyConfig = false;
        _workshopUrl = null;
        Find<SelectableTextBlock>("PackTitle").Text = string.Empty;
        Find<SelectableTextBlock>("PackMeta").Text = string.Empty;
        Find<SelectableTextBlock>("PackDescription").Text = string.Empty;
        Find<TextBox>("LinkBox").Text = string.Empty;
        Find<ItemsControl>("ModList").ItemsSource = null;
        Find<TextBlock>("ModsHeader").Text =
            Localization.ModpackModsHeader(_language);
        Find<TextBlock>("EmptyModsText").IsVisible = false;
        Find<Button>("InstallButton").IsEnabled = false;
        Find<Button>("SteamCmdButton").IsEnabled = false;
        Find<TextBlock>("StatusText").Text = status;
        ResetUpdateFlow();
        SetCover(null);
    }

    private void SetControls(bool enabled)
    {
        if (_busy) CancelDetailLoad();
        else if (enabled) ApplyPendingCatalog();
        RefreshUpdateControls();
        var ready = enabled && !_busy;
        Find<Button>("RefreshButton").IsEnabled = ready;
        Find<Button>("AdvancedOptionsButton").IsEnabled = ready && _selectedPack is not null;
        Find<Button>("WorkshopOnlyButton").IsEnabled = ready && _selectedPack is not null;
        Find<TextBox>("RepoBox").IsEnabled = ready;
        Find<Button>("RepoMenuButton").IsEnabled = ready;
        Find<ListBox>("PackList").IsEnabled = ready;
        Find<Button>("CancelOperationButton").IsVisible =
            _operationCancellation is not null && !_updateRunning;
        Find<Button>("CancelUpdateButton").IsVisible =
            _operationCancellation is not null && _updateRunning;
        Find<Button>("CloseButton").IsEnabled = true;
        Find<Button>("InstallButton").IsEnabled = ready && _canInstall;
        Find<Button>("SteamCmdButton").IsEnabled = ready && _canInstall;
        Find<Button>("ApplyConfigButton").IsEnabled =
            ready && _canApplyConfig;
        Find<ComboBox>("InstallTargetBox").IsEnabled = ready;
        Find<Button>("StartInstallButton").IsEnabled = ready &&
            Find<ComboBox>("InstallTargetBox").SelectedItem is not null;
    }

    private void OnRepoMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        var flyout = new MenuFlyout();
        var githubItem = new MenuItem
        {
            Header = "github-ZX"
        };
        githubItem.Click += async (_, _) =>
        {
            if (_busy || _closed) return;
            RepoBox.Text = ModpackService.GitHubIndexUrl;
            await LoadIndexAsync(refreshDetails: true);
        };
        flyout.Items.Add(githubItem);

        var giteeItem = new MenuItem
        {
            Header = "gitee-ZX"
        };
        giteeItem.Click += async (_, _) =>
        {
            if (_busy || _closed) return;
            RepoBox.Text = ModpackService.GiteeIndexUrl;
            await LoadIndexAsync(refreshDetails: true);
        };
        flyout.Items.Add(giteeItem);
        flyout.ShowAt((Control)sender!);
    }

    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        _checkedPackDetails.Clear();
        _coverCache.Clear();
        _coverCacheBytes = 0;
        await LoadIndexAsync(refreshDetails: true);
    }

    private async void OnRepoKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LoadIndexAsync(refreshDetails: true);
        }
    }

    private async void OnInstallClick(object? sender, RoutedEventArgs e)
    {
        QueueInstall(false);
    }

    private async void OnSteamCmdInstallClick(object? sender, RoutedEventArgs e)
    {
        QueueInstall(true);
    }

    private async void OnWorkshopOnlyInstallClick(object? sender, RoutedEventArgs e)
    {
        Find<Button>("AdvancedOptionsButton").Flyout?.Hide();
        QueueInstall(false, skipLocalModsDownload: false, skipWorkshopDownload: true);
    }

    private async void OnSteamCmdWorkshopOnlyInstallClick(object? sender, RoutedEventArgs e)
    {
        Find<Button>("AdvancedOptionsButton").Flyout?.Hide();
        QueueInstall(false, skipLocalModsDownload: true, skipWorkshopDownload: false);
    }

    private void QueueInstall(bool useSteamCmd, bool skipLocalModsDownload = false,
        bool skipWorkshopDownload = false, bool applyConfigOnly = false, bool resetTarget = true)
    {
        if (_selectedPack is null || _busy) return;
        _pendingUseSteamCmd = useSteamCmd;
        _pendingSkipLocalModsDownload = skipLocalModsDownload;
        _pendingSkipWorkshopDownload = skipWorkshopDownload;
        _pendingApplyConfigOnly = applyConfigOnly;
        var modeKey = $"{useSteamCmd}:{skipLocalModsDownload}:{skipWorkshopDownload}:{applyConfigOnly}";
        var modeChanged = !string.Equals(_pendingModeKey, modeKey, StringComparison.Ordinal);
        _pendingModeKey = modeKey;
        if (resetTarget)
        {
            _selectedInstallTarget = null;
            _installTargetInstance = null;
        }
        if (modeChanged && !applyConfigOnly && _installTask is not null &&
            (_installTask.UseSteamCmd != useSteamCmd ||
             _installTask.SkipModsDownload != skipLocalModsDownload ||
             _installTask.SkipWorkshopDownload != skipWorkshopDownload))
        {
            // The saved task belongs to another download mode; start clean for this one.
            _installTask = null;
            Find<Border>("InstallFlowPanel").IsVisible = false;
            Find<Button>("ResumeTaskButton").IsVisible = false;
            Find<Button>("DeleteTaskButton").IsVisible = false;
            Find<ProgressBar>("InstallProgressBar").IsVisible = false;
            Find<TextBlock>("InstallFlowStatus").Text = string.Empty;
        }
        var targets = new List<InstallTargetItem>();
        if (!applyConfigOnly)
            targets.Add(new("new", T("Create new instance", "创建新实例", "建立新實例", "新しいインスタンスを作成")));
        var discoveredInstances = InstanceStore.Discover(_packRoot!);
        foreach (var instance in discoveredInstances)
        {
            if (instance.IsOfficial || instance.IsScratch || instance.IsDamaged) continue;
            targets.Add(new InstallTargetItem(instance.FolderName, $"{instance.DisplayName} ({instance.FolderName})"));
        }
        var targetBox = Find<ComboBox>("InstallTargetBox");
        targetBox.SelectionChanged -= OnInstallTargetChanged;
        targetBox.ItemsSource = targets;
        targetBox.SelectedIndex = _selectedInstallTarget is null
            ? (targets.Count > 0 ? 0 : -1)
            : targets.FindIndex(item => item.Id == _selectedInstallTarget);
        if (targetBox.SelectedIndex < 0 && targets.Count > 0) targetBox.SelectedIndex = 0;
        targetBox.SelectionChanged += OnInstallTargetChanged;
        if (targetBox.SelectedItem is InstallTargetItem initialTarget)
        {
            _selectedInstallTarget = initialTarget.Id;
            _installTargetInstance = initialTarget.Id == "new" ? null : InstanceStore.Discover(_packRoot!)
                .FirstOrDefault(instance => instance.FolderName == initialTarget.Id);
        }
        Find<StackPanel>("InstallTargetPanel").IsVisible = true;
        Find<TextBlock>("InstallTargetLabel").Text = applyConfigOnly
            ? T("Apply config to instance", "选择要应用配置的实例", "選擇要套用設定的實例", "設定を適用するインスタンス")
            : T("Install target", "安装目标", "安裝目標", "インストール先");
        Find<TextBlock>("InstallModeText").Text = applyConfigOnly
            ? Localization.ModpackApplyConfig(_language).Replace('\n', ' ')
            : skipWorkshopDownload
                ? Localization.ModpackWorkshopOnlyInstall(_language).Replace('\n', ' ')
                : skipLocalModsDownload
                    ? Localization.ModpackWorkshopOnlySteamCmd(_language).Replace('\n', ' ')
                    : useSteamCmd ? Localization.ModpackSteamCmdInstall(_language).Replace('\n', ' ')
                    : Localization.ModpackInstall(_language).Replace('\n', ' ');
        var startButton = Find<Button>("StartInstallButton");
        startButton.Content = applyConfigOnly
            ? T("Apply", "应用", "套用", "適用")
            : T("Start", "开始", "開始", "開始");
        if (_installTask is null) Find<Border>("InstallFlowPanel").IsVisible = false;
        Find<ComboBox>("InstallTargetBox").SelectionChanged -= OnInstallTargetChanged;
        Find<ComboBox>("InstallTargetBox").SelectionChanged += OnInstallTargetChanged;
        if (Find<ComboBox>("InstallTargetBox").SelectedItem is InstallTargetItem selected)
            _selectedInstallTarget = selected.Id;
        Find<Button>("StartInstallButton").IsEnabled = Find<ComboBox>("InstallTargetBox").SelectedItem is not null;
        SetControls(true);
    }

    internal sealed record InstallTargetItem(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private void OnInstallTargetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Find<ComboBox>("InstallTargetBox").SelectedItem is InstallTargetItem item)
        {
            _selectedInstallTarget = item.Id;
            _installTargetInstance = item.Id == "new" ? null : InstanceStore.Discover(_packRoot!)
                .FirstOrDefault(instance => instance.FolderName == item.Id);
        }
        Find<Button>("StartInstallButton").IsEnabled = !_busy &&
            Find<ComboBox>("InstallTargetBox").SelectedItem is not null;
    }

    private async void OnStartInstallClick(object? sender, RoutedEventArgs e)
    {
        if (Find<ComboBox>("InstallTargetBox").SelectedItem is not InstallTargetItem target) return;
        _selectedInstallTarget = target.Id;
        Find<StackPanel>("InstallTargetPanel").IsVisible = false;
        if (_pendingApplyConfigOnly)
            await ApplyConfigToTargetAsync(target.Id);
        else
            await InstallFromLinkAsync(_pendingUseSteamCmd, _pendingSkipLocalModsDownload,
                _pendingSkipWorkshopDownload);
    }

    private async Task ApplyConfigToTargetAsync(string targetId)
    {
        if (_busy || _packRoot is null || _selectedItem is null || _indexUri is null || _game is null)
            return;
        var target = InstanceStore.Discover(_packRoot).FirstOrDefault(instance => instance.FolderName == targetId);
        if (target is null || target.IsOfficial || target.IsScratch || target.IsDamaged)
        {
            Find<TextBlock>("StatusText").Text = T("Choose a valid instance.", "请选择有效实例。", "請選擇有效實例。", "有効なインスタンスを選択してください。");
            return;
        }
        if (GameLaunchService.IsRunning() || InstanceStore.HasPendingMods)
        {
            Find<TextBlock>("StatusText").Text = InstanceStore.HasPendingMods
                ? Localization.UnsavedChanges(_language) : Localization.ModpackGameRunning(_language);
            return;
        }

        _busy = true;
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        SetControls(false);
        Find<Border>("InstallFlowPanel").IsVisible = true;
        try
        {
            var pack = await ReadPackForOperationAsync(cancellation.Token);
            InitializeInstallSteps(pack, false, true, applyConfigOnly: true);
            UpdateInstallStep("download-config", T("Downloading configuration files...", "正在下载配置文件……", "正在下載設定檔……", "設定ファイルをダウンロード中…"));
            if (string.IsNullOrWhiteSpace(pack.ConfigBaseUrl) || pack.ConfigFiles.Count == 0)
                throw new InvalidOperationException(Localization.SyncConfigNoSource(_language));
            await ModpackService.DownloadConfigToAsync(
                pack.ConfigBaseUrl,
                pack.ConfigFiles,
                target.ConfigDirectoryPath,
                text => Dispatcher.UIThread.Post(() => { if (!_closed) UpdateInstallStep("download-config", text); }),
                cancellation.Token,
                _language);
            UpdateInstallStep("commit", T("Configuration applied.", "配置文件已应用。", "設定檔已套用。", "設定ファイルを適用しました。"));
            InstanceStore.SetPackBinding(target, pack.Id, pack.ConfigBaseUrl, pack.ConfigFiles, target.IsSteamCmd);
            ConfigApplied = true;
            TryClose();
        }
        catch (OperationCanceledException)
        {
            if (!_closed) Find<TextBlock>("InstallFlowStatus").Text = Localization.OperationCancelled(_language);
        }
        catch (Exception exception)
        {
            AppLog.Error("Apply modpack configuration to selected instance", exception);
            if (!_closed) UpdateInstallStep("download-config", exception.Message);
        }
        finally
        {
            if (ReferenceEquals(_operationCancellation, cancellation)) _operationCancellation = null;
            _busy = false;
            if (!_closed) SetControls(true);
        }
    }

    private void InitializeInstallSteps(ModpackDefinition pack, bool useSteamCmd, bool skipLocalModsDownload, bool workshopOnly = false, bool applyConfigOnly = false)
    {
        var ids = new List<(string Id, string Title, bool Show)>
        {
            ("read-list", T("Read list", "读取列表", "讀取清單", "リストを読み込む"), true),
            ("download-workshop-collection", T(workshopOnly ? "Download Workshop mods" : "Download Workshop collection", workshopOnly ? "下载工坊模组" : "下载创意工坊合集", workshopOnly ? "下載工坊模組" : "下載創意工坊合集", workshopOnly ? "ワークショップ MOD をダウンロード" : "ワークショップコレクションをダウンロード"),
                !applyConfigOnly && (workshopOnly || (!(_installTask?.SkipWorkshopDownload ?? false) &&
                    (ModpackService.ParseWorkshopId(pack.WorkshopCollectionId) is not null || ModpackService.ParseWorkshopId(pack.WorkshopUrl) is not null || ModpackService.ParseWorkshopId(_workshopUrl) is not null)))),
            ("download-local-archive", T("Download local mods", "下载本地模组", "下載本機模組", "ローカル MOD をダウンロード"), !skipLocalModsDownload && (!string.IsNullOrWhiteSpace(pack.ModsArchive) || !string.IsNullOrWhiteSpace(pack.ModsArchiveR2))),
            ("extract-local-mods", T("Extract local mods", "解压本地模组", "解壓本機模組", "ローカル MOD を展開"), !skipLocalModsDownload && (!string.IsNullOrWhiteSpace(pack.ModsArchive) || !string.IsNullOrWhiteSpace(pack.ModsArchiveR2))),
            ("download-local-overlays", T("Download local mod updates", "下载本地模组更新包", "下載本機模組更新包", "ローカル MOD 更新をダウンロード"), !skipLocalModsDownload && pack.Mods?.Any(mod => mod.Source == "local" && !string.IsNullOrWhiteSpace(mod.DownloadUrl)) == true),
            ("steamcmd-workshop", T("SteamCMD Workshop downloads", "SteamCMD 下载创意工坊模组", "SteamCMD 下載創意工坊模組", "SteamCMD でワークショップ MOD をダウンロード"), useSteamCmd && !(_installTask?.SkipWorkshopDownload ?? false)),
            ("download-config", T("Download config files", "下载配置文件", "下載設定檔", "設定ファイルをダウンロード"), pack.ConfigFiles.Count > 0 && (applyConfigOnly || !skipLocalModsDownload)),
            ("check", T("Check", "检查", "檢查", "確認"), !applyConfigOnly),
            ("commit", T(applyConfigOnly ? "Apply config" : _selectedInstallTarget == "new" ? "Create instance" : "Overwrite instance", applyConfigOnly ? "应用配置文件" : _selectedInstallTarget == "new" ? "创建实例" : "覆盖实例", applyConfigOnly ? "套用設定檔" : _selectedInstallTarget == "new" ? "建立實例" : "覆蓋實例", applyConfigOnly ? "設定ファイルを適用" : _selectedInstallTarget == "new" ? "インスタンスを作成" : "インスタンスを上書き"), true),
            ("complete", T("Complete", "完成", "完成", "完了"), !applyConfigOnly)
        };
        _installStepRows.Clear();
        if (_installTask is { } task && !string.IsNullOrWhiteSpace(task.CurrentStep) && task.CurrentStep != "read-list")
            task.CompletedSteps = task.CompletedSteps.Append("read-list").Distinct().ToArray();
        foreach (var (id, title, show) in ids.Where(item => item.Show))
        {
            var done = _installTask?.CompletedSteps.Contains(id) == true;
            _installStepRows.Add(new ModpackInstallStepRow
            {
                Id = id,
                Title = title,
                IsDone = done,
                IsCurrent = _installTask?.CurrentStep == id && !done,
                Detail = done && id == "download-workshop-collection" && _installTask?.NewlySubscribedCount is { } count
                    ? T($"Subscribed; added {count} mods.",
                        $"已订阅，补充订阅 {count} 个模组。",
                        $"已訂閱，補充訂閱 {count} 個模組。",
                        $"購読済み。{count} 個の MOD を追加購読しました。")
                    : done ? T("Done", "已完成", "已完成", "完了") : string.Empty
            });
        }
        for (var i = 0; i < _installStepRows.Count; i++)
        {
            _installStepRows[i].HasPrevious = i > 0;
            _installStepRows[i].ShowBottomConnector = i < _installStepRows.Count - 1;
            _installStepRows[i].PreviousIsDone = i > 0 && _installStepRows[i - 1].IsDone;
        }
        Find<ItemsControl>("InstallStepsList").ItemsSource = _installStepRows.ToList();
        if (_installTask is not null && !string.IsNullOrWhiteSpace(_installTask.CurrentStatus))
        {
            var displayStep = _installTask.CompletedSteps.Contains(_installTask.CurrentStep)
                ? _installStepRows.FirstOrDefault(row => row.Id != "complete" && !_installTask.CompletedSteps.Contains(row.Id))?.Id
                : _installTask.CurrentStep;
            UpdateInstallStep(displayStep ?? _installTask.CurrentStep, _installTask.CurrentStatus);
            Find<ProgressBar>("InstallProgressBar").IsVisible = _installTask.ArchiveExpectedBytes is > 0;
            if (_installTask.ArchiveExpectedBytes is > 0)
                Find<ProgressBar>("InstallProgressBar").Value = Math.Clamp(
                    _installTask.ArchiveBytes * 100d / _installTask.ArchiveExpectedBytes.Value, 0, 100);
        }
        else if (_pendingApplyConfigOnly)
        {
            UpdateInstallStep("download-config", T("Downloading configuration files...", "正在下载配置文件……", "正在下載設定檔……", "設定ファイルをダウンロード中…"));
        }
    }

    private void UpdateInstallStep(string step, string detail)
    {
        var currentIndex = _installStepRows.FindIndex(row => row.Id == step);
        for (var i = 0; i < _installStepRows.Count; i++)
        {
            var row = _installStepRows[i];
            row.IsCurrent = i == currentIndex;
            if (_installTask?.CompletedSteps.Contains(row.Id) == true)
            {
                row.IsDone = true;
                row.IsCurrent = false;
                if (row.Id == step)
                    row.Detail = detail;
                else if (string.IsNullOrWhiteSpace(row.Detail))
                    row.Detail = T("Done", "已完成", "已完成", "完了");
            }
            else if (i == currentIndex)
            {
                row.IsDone = false;
                row.Detail = detail;
            }
            else
            {
                row.IsDone = false;
                row.IsCurrent = false;
            }
            row.PreviousIsDone = i > 0 && _installStepRows[i - 1].IsDone;
        }
        var progressBar = Find<ProgressBar>("InstallProgressBar");
        if (step == "download-local-archive" && _installTask?.ArchiveExpectedBytes is > 0)
        {
            progressBar.IsVisible = true;
            progressBar.Value = Math.Clamp(_installTask.ArchiveBytes * 100d / _installTask.ArchiveExpectedBytes.Value, 0, 100);
        }
        else if (step is "extract-local-mods" or "download-local-overlays" or "steamcmd-workshop" or "download-config")
        {
            progressBar.IsVisible = false;
        }
        Find<ItemsControl>("InstallStepsList").ItemsSource = _installStepRows.ToList();
        Find<TextBlock>("InstallFlowStatus").Text = detail;
    }

    private void OnOpenWorkshopClick(object? sender, RoutedEventArgs e)
    {
        var url = Find<TextBox>("LinkBox").Text?.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            url = _workshopUrl;
        }

        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        var workshopId = ModpackService.ParseWorkshopId(url);
        var steamUrl = workshopId is { } id
            ? $"steam://url/CommunityFilePage/{id}"
            : url;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = steamUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }
    }

    private async Task InstallFromLinkAsync(bool useSteamCmd, bool skipLocalModsDownload = false,
        bool skipWorkshopDownload = false)
    {
        if (_selectedPack is null)
        {
            return;
        }

        var link = Find<TextBox>("LinkBox").Text?.Trim();
        var hasOtherSources =
            (_selectedPack.Mods?.Count ?? 0) > 0 ||
            (_selectedPack.PackageIds?.Count ?? 0) > 0 ||
            ModpackService.ParseWorkshopId(_selectedPack.WorkshopCollectionId) is not null ||
            ModpackService.ParseWorkshopId(_selectedPack.WorkshopUrl) is not null ||
            !string.IsNullOrWhiteSpace(_selectedPack.ModsArchive) ||
            !string.IsNullOrWhiteSpace(_selectedPack.ModsArchiveR2) ||
            (!string.IsNullOrWhiteSpace(_selectedPack.ConfigBaseUrl) && _selectedPack.ConfigFiles.Count > 0);
        if (ModpackService.ParseWorkshopId(link) is null && !hasOtherSources)
        {
            Find<TextBlock>("StatusText").Text =
                Localization.ModpackLinkInvalid(_language);
            return;
        }

        // An auto-filled collection must follow the fresh manifest used for installation.
        // Preserve a link the user explicitly changed as an additional source.
        var overrideLink = string.Equals(link, _workshopUrl, StringComparison.OrdinalIgnoreCase)
            ? null : link;
        await InstallAsync(overrideLink, useSteamCmd, skipLocalModsDownload, skipWorkshopDownload);
    }

    private async void OnApplyConfigClick(object? sender, RoutedEventArgs e)
    {
        Find<Button>("AdvancedOptionsButton").Flyout?.Hide();
        if (_selectedPack is not null)
        {
            QueueInstall(false, skipLocalModsDownload: true, applyConfigOnly: true, resetTarget: false);
            return;
        }
        if (_currentInstance?.IsDamaged == true)
        {
            Find<TextBlock>("StatusText").Text = _currentInstance.LoadError;
            return;
        }
        if (_busy || _selectedPack is null)
        {
            return;
        }

        if (_currentInstance is null ||
            _currentInstance.IsScratch ||
            _currentInstance.IsOfficial ||
            string.IsNullOrWhiteSpace(_currentInstance.ConfigDirectoryPath))
        {
            Find<TextBlock>("StatusText").Text =
                Localization.SyncConfigNoInstance(_language);
            return;
        }

        if (GameLaunchService.IsRunning())
        {
            Find<TextBlock>("StatusText").Text =
                Localization.ModpackGameRunning(_language);
            return;
        }

        if (InstanceStore.HasPendingMods)
        {
            Find<TextBlock>("StatusText").Text = Localization.UnsavedChanges(_language);
            return;
        }

        if (string.IsNullOrWhiteSpace(_selectedPack.ConfigBaseUrl) ||
            _selectedPack.ConfigFiles.Count == 0)
        {
            Find<TextBlock>("StatusText").Text =
                Localization.SyncConfigNoSource(_language);
            return;
        }

        _busy = true;
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        SetControls(false);
        Find<TextBlock>("StatusText").Text =
            Localization.SyncConfig(_language) + "...";
        try
        {
            var pack = await ReadPackForOperationAsync(cancellation.Token);
            if (string.IsNullOrWhiteSpace(pack.ConfigBaseUrl) || pack.ConfigFiles.Count == 0)
                throw new InvalidOperationException(Localization.SyncConfigNoSource(_language));
            await ModpackService.DownloadConfigToAsync(
                pack.ConfigBaseUrl,
                pack.ConfigFiles,
                _currentInstance.ConfigDirectoryPath,
                text => Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed) Find<TextBlock>("StatusText").Text = text;
                }), cancellation.Token, _language
            );
            ConfigApplied = true;
            InstanceStore.SetPackBinding(_currentInstance, pack.Id,
                pack.ConfigBaseUrl, pack.ConfigFiles, _currentInstance.IsSteamCmd);
            if (!_closed) TryClose();
        }
        catch (OperationCanceledException)
        {
            if (!_closed) Find<TextBlock>("StatusText").Text = Localization.OperationCancelled(_language);
        }
        catch (Exception exception)
        {
            Find<TextBlock>("StatusText").Text =
                Localization.SyncConfigFailed(_language, exception.Message);
            AppLog.Error("Apply modpack configuration", exception);
        }
        finally
        {
            if (ReferenceEquals(_operationCancellation, cancellation)) _operationCancellation = null;
            _busy = false;
            if (!_closed)
            {
                SetControls(true);
            }
        }
    }

    private async Task InstallAsync(string? workshopLink, bool useSteamCmd, bool skipLocalModsDownload = false,
        bool skipWorkshopDownload = false)
    {
        if (_busy || _selectedPack is null || _game is null || _packRoot is null)
        {
            return;
        }

        _busy = true;
        SetControls(false);
        _resumeDownloadRequested = false;


        var stagingRoot = Path.Combine(_packRoot, "runtime", StagingFolder(_selectedPack.Id));
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        SetControls(false);
        var retry = false;
        try
        {
            var initialSkippedStages = new List<string>();
            ModpackDefinition pack;
            try
            {
                pack = await ReadPackForOperationAsync(cancellation.Token);
            }
            catch (Exception exception) when (!cancellation.Token.IsCancellationRequested && _selectedPack is not null)
            {
                AppLog.Error("Refresh modpack details before install", exception);
                pack = _selectedPack;
                initialSkippedStages.Add(ModpackService.FormatSkippedStage(
                    _language,
                    T(
                        "Refresh modpack details (used cached details)",
                        "刷新合集详情（已使用本地缓存详情）",
                        "重新整理合集詳情（已使用本機快取詳情）",
                        "パック詳細の更新（キャッシュを使用）"
                    ),
                    exception.Message
                ));
            }

            stagingRoot = ModpackInstallTaskStore.GetStagingRoot(_packRoot, pack.Id, pack.Revision);
            Directory.CreateDirectory(stagingRoot);
            var modsRoot = Path.Combine(stagingRoot, "Mods");
            var recoveredTask = ModpackInstallTaskStore.Load(_packRoot, pack.Id, pack.Revision);
            _installTask = recoveredTask ?? new ModpackInstallTask
            {
                PackId = pack.Id ?? "pack",
                Revision = pack.Revision,
                PackSource = pack.PackSource,
                Target = _selectedInstallTarget ?? "new",
                UseSteamCmd = useSteamCmd,
                SkipModsDownload = skipLocalModsDownload,
                SkipWorkshopDownload = skipWorkshopDownload
            };
            if (_installTask.Revision != pack.Revision || _installTask.Target != (_selectedInstallTarget ?? "new") ||
                _installTask.UseSteamCmd != useSteamCmd || _installTask.SkipModsDownload != skipLocalModsDownload ||
                _installTask.SkipWorkshopDownload != skipWorkshopDownload)
            {
                _installTask = new ModpackInstallTask
                {
                    PackId = pack.Id ?? "pack", Revision = pack.Revision, PackSource = pack.PackSource,
                    Target = _selectedInstallTarget ?? "new", UseSteamCmd = useSteamCmd,
                    SkipModsDownload = skipLocalModsDownload,
                    SkipWorkshopDownload = skipWorkshopDownload
                };
            }
            _installTask.PackId = pack.Id ?? _installTask.PackId;
            _installTask.Revision = pack.Revision;
            _installTask.PackSource = pack.PackSource;
            _installTask.Target = _selectedInstallTarget ?? "new";
            _installTask.UseSteamCmd = useSteamCmd;
            _installTask.SkipModsDownload = skipLocalModsDownload;
            _installTask.SkipWorkshopDownload = skipWorkshopDownload;
            _installTask.CompletedSteps = _installTask.CompletedSteps
                .Where(step => !(step == "download-workshop-collection" && !_installTask.CollectionIsCollection))
                .ToArray();
            ModpackInstallTaskStore.Save(_packRoot, _installTask);
            InitializeInstallSteps(pack, useSteamCmd, skipLocalModsDownload,
                workshopOnly: !skipWorkshopDownload && skipLocalModsDownload);
            Find<Border>("InstallFlowPanel").IsVisible = true;
            Find<Button>("ResumeTaskButton").IsVisible = false;
            Find<Button>("DeleteTaskButton").IsVisible = false;
            if (_installTask.CompletedSteps.Contains("download-local-archive") && !_installTask.CompletedSteps.Contains("extract-local-mods"))
                Find<TextBlock>("InstallFlowStatus").Text = T(
                    "Archive downloaded; extraction will continue.", "压缩包已下载；待继续解压。", "壓縮包已下載；待繼續解壓。", "アーカイブをダウンロード済み。展開を再開します。");
            var collectionId = ModpackService.ParseWorkshopId(pack.WorkshopCollectionId) ??
                ModpackService.ParseWorkshopId(pack.WorkshopUrl) ??
                ModpackService.ParseWorkshopId(workshopLink);
            if (_installTask.CollectionId == collectionId?.ToString() && _installTask.CollectionIsCollection &&
                _installTask.CollectionItems.Length > 0)
            {
                _installTask.CompletedSteps = _installTask.CompletedSteps.Append("download-workshop-collection").Distinct().ToArray();
                UpdateInstallStep("download-workshop-collection", $"{_installTask.CollectionItems.Length} items restored");
            }
            if (_installTask.Target != "new" && _installTargetInstance is null)
                _installTargetInstance = InstanceStore.Discover(_packRoot)
                    .FirstOrDefault(instance => instance.FolderName == _installTask.Target);
            if (_installTask.Target != "new" && _installTargetInstance is null)
                throw new IOException("Selected target instance no longer exists.");
            if (_installTargetInstance is not null)
            {
                if (_installTargetInstance.IsOfficial || _installTargetInstance.IsDamaged ||
                    _installTargetInstance.IsScratch || GameLaunchService.IsRunning() || InstanceStore.HasPendingMods)
                    throw new IOException("The selected instance cannot be safely overwritten right now.");
            }
            _archiveDownloadControl = new ArchiveDownloadControl();
            ShowResumeDownload();
            ShowOssFallback(pack, skipLocalModsDownload);
        Find<TextBlock>("InstallFlowStatus").Text = Localization.ModpackStatusInstalling(_language);
            var result = await ModpackService.InstallAsync(
                pack,
                _game,
                _packRoot,
                modsRoot,
                workshopLink,
                useSteamCmd,
                skipLocalModsDownload,
                text => Dispatcher.UIThread.Post(() => { if (!_closed) Find<TextBlock>("InstallFlowStatus").Text = text; }),
                cancellation.Token,
                _language,
                _archiveDownloadControl,
                continueOnStageFailure: true,
                initialSkippedStages: initialSkippedStages,
                installTask: _installTask,
                stepChanged: (step, text) => Dispatcher.UIThread.Post(() => UpdateInstallStep(step, text)),
                skipWorkshopDownload: skipWorkshopDownload
            );
            if (!_closed && _installTargetInstance is not null)
            {
                var plan = PackUpdateService.Plan(_installTargetInstance, result);
                var choices = await new UpdateChoicesWindow(plan, _language)
                    .ShowDialog<UpdateChoices?>(OwnerWindow!);
                if (choices is null)
                {
                    ModpackInstallTaskStore.Delete(_packRoot, _installTask.PackId, _installTask.Revision);
                    FileTransactions.TryDeleteDirectory(
                        ModpackInstallTaskStore.GetStagingRoot(_packRoot, _installTask.PackId, _installTask.Revision));
                    _installTask = null;
                    _installStepRows.Clear();
                    Find<ItemsControl>("InstallStepsList").ItemsSource = null;
                    Find<Border>("InstallFlowPanel").IsVisible = false;
                    Find<Button>("ResumeTaskButton").IsVisible = false;
                    Find<Button>("DeleteTaskButton").IsVisible = false;
                    Find<ProgressBar>("InstallProgressBar").IsVisible = false;
                    Find<TextBlock>("InstallFlowStatus").Text = string.Empty;
                    return;
                }
                _installTask!.Target = _installTargetInstance.FolderName;
                ModpackInstallTaskStore.Save(_packRoot, _installTask);
                if (GameLaunchService.IsRunning() || InstanceStore.HasPendingMods)
                    throw new IOException("Game is running or unsaved changes exist.");
                _committingUpdate = true;
                await Task.Run(() => PackUpdateService.Apply(_packRoot, _installTargetInstance,
                    result, choices.KeepLocal, choices.KeepOrder));
                _committingUpdate = false;
                _installTask!.CompletedSteps = _installTask.CompletedSteps.Append("commit").Append("complete").Distinct().ToArray();
                _installTask.CurrentStep = "complete";
                _installTask.CurrentStatus = T("Complete", "完成", "完成", "完了");
                ModpackInstallTaskStore.Save(_packRoot, _installTask);
                UpdateInstallStep("complete", _installTask.CurrentStatus);
                _installTask.CompletedSteps = _installTask.CompletedSteps.Append("complete").Distinct().ToArray();
                ModpackInstallTaskStore.Save(_packRoot, _installTask);
                ConfigApplied = true;
                TryClose();
            }
            else if (!_closed)
            {
                _installTask!.CompletedSteps = _installTask.CompletedSteps.Append("commit").ToArray();
                _installTask.CurrentStep = "complete";
                _installTask.CurrentStatus = T("Complete", "完成", "完成", "完了");
                ModpackInstallTaskStore.Save(_packRoot, _installTask);
                UpdateInstallStep("complete", _installTask.CurrentStatus);
                _installTask.CompletedSteps = _installTask.CompletedSteps.Append("complete").Distinct().ToArray();
                ModpackInstallTaskStore.Save(_packRoot, _installTask);
                TryClose(result);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                if (_resumeDownloadRequested)
                {
                    _resumeDownloadRequested = false;
                    retry = true;
                }
                else
                {
                    Find<TextBlock>("InstallFlowStatus").Text =
                        Localization.OperationCancelled(_language);
                    if (_installTask is not null)
                    {
                        _installTask.CurrentStep = _installTask.ArchiveExpectedBytes is > 0 &&
                            _installTask.ArchiveBytes == _installTask.ArchiveExpectedBytes.Value
                                ? "extract-local-mods" : "download-local-archive";
                        _installTask.CurrentStatus = T("Paused; progress saved.", "已暂停；进度已保存。", "已暫停；進度已保存。", "一時停止しました。進捗を保存しました。");
                        ModpackInstallTaskStore.Save(_packRoot!, _installTask);
                        UpdateInstallStep(_installTask.CurrentStep, _installTask.CurrentStatus);
                        Find<Button>("ResumeTaskButton").IsVisible = true;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            AppLog.Error("Install modpack", exception);
                if (!_closed)
                {
                    Find<TextBlock>("InstallFlowStatus").Text =
                        Localization.ModpackInstallFailed(_language, exception.Message);
                    UpdateInstallStep(_installTask?.CurrentStep ?? "read-list", exception.Message);
                }
        }
        finally
        {
            if (ReferenceEquals(_operationCancellation, cancellation))
            {
                _operationCancellation = null;
            }

            _archiveDownloadControl?.Dispose();
            _archiveDownloadControl = null;
        if (!_closed)
        {
            HideOssFallback();
            HideResumeDownload();
            Find<Button>("ResumeTaskButton").IsVisible = !retry && _installTask is not null &&
                _installTask.CurrentStep != "complete";
            Find<Button>("DeleteTaskButton").IsVisible = !retry && _installTask is not null &&
                _installTask.CurrentStep != "complete";
        }
            _busy = false;
            if (!_closed && !retry)
            {
                SetControls(true);
            }
        }

        if (retry && !_closed)
        {
            await InstallAsync(workshopLink, useSteamCmd, skipLocalModsDownload, skipWorkshopDownload);
        }
    }

    private void ShowResumeDownload()
    {
        if (_closed)
        {
            return;
        }

        var button = Find<Button>("ResumeDownloadButton");
        button.IsVisible = true;
        button.IsEnabled = true;
    }

    private void HideResumeDownload()
    {
        if (_closed)
        {
            return;
        }

        Find<Button>("ResumeDownloadButton").IsVisible = false;
    }

    private void OnResumeDownloadClick(object? sender, RoutedEventArgs e)
    {
        if (_closed)
        {
            return;
        }

        if (_operationCancellation is null)
        {
            if (Find<ComboBox>("InstallTargetBox").SelectedItem is InstallTargetItem target)
            {
                _selectedInstallTarget = target.Id;
                _installTargetInstance = target.Id == "new" ? null : InstanceStore.Discover(_packRoot!)
                    .FirstOrDefault(instance => instance.FolderName == target.Id);
                if (_installTask is not null) _installTask.Target = target.Id;
            }
            _ = ResumeSavedTaskAsync();
            return;
        }

        _resumeDownloadRequested = true;
        Find<Button>("ResumeTaskButton").IsVisible = false;
        Find<Button>("DeleteTaskButton").IsVisible = false;
        if (_installTask is not null)
        {
            _installTask.CurrentStatus = T("Resuming from saved progress...", "正在从已保存进度继续……", "正在從已保存進度繼續……", "保存済みの進捗から再開しています…");
            ModpackInstallTaskStore.Save(_packRoot!, _installTask);
        }
        Find<Button>("ResumeDownloadButton").IsVisible = false;
        var resumeStatus = OperationText.Choose(
            _language,
            "Reconnecting and resuming download...",
            "正在重新连接并从断点继续下载...",
            "正在重新連線並從斷點繼續下載...",
            "再接続して途中からダウンロードを再開しています..."
        );
        Find<TextBlock>("InstallFlowStatus").Text = resumeStatus;
        if (_installTask is not null)
        {
            _installTask.CurrentStatus = resumeStatus;
            ModpackInstallTaskStore.Save(_packRoot!, _installTask);
        }
        _operationCancellation.Cancel();
    }

    private async void OnResumeSavedTaskClick(object? sender, RoutedEventArgs e)
    {
        if (Find<ComboBox>("InstallTargetBox").SelectedItem is InstallTargetItem target)
        {
            _selectedInstallTarget = target.Id;
            _installTargetInstance = target.Id == "new" ? null : InstanceStore.Discover(_packRoot!)
                .FirstOrDefault(instance => instance.FolderName == target.Id);
            if (_installTask is not null) _installTask.Target = target.Id;
        }
        await ResumeSavedTaskAsync();
    }

    private async void OnDeleteTaskClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _installTask is null || _selectedPack is null || _packRoot is null) return;

        var task = _installTask;
        var name = string.IsNullOrWhiteSpace(_selectedPack.Name) ? task.PackId : _selectedPack.Name;
        var confirm = new ConfirmWindow(
            Localization.DeleteModpackProgressConfirmMessage(_language, name),
            Localization.DeleteButton(_language),
            Localization.CancelButton(_language));
        if (!await confirm.ShowDialog<bool>(OwnerWindow!)) return;
        if (_busy || !ReferenceEquals(task, _installTask)) return;

        SteamCmdClient.DeleteWorkshopProgress(_packRoot, task.WorkshopItems);
        ModpackInstallTaskStore.Delete(_packRoot, task.PackId, task.Revision);
        FileTransactions.TryDeleteDirectory(
            ModpackInstallTaskStore.GetStagingRoot(_packRoot, task.PackId, task.Revision));
        _installTask = null;
        _installStepRows.Clear();
        Find<ItemsControl>("InstallStepsList").ItemsSource = null;
        Find<Border>("InstallFlowPanel").IsVisible = false;
        Find<StackPanel>("InstallTargetPanel").IsVisible = false;
        Find<Button>("ResumeTaskButton").IsVisible = false;
        Find<Button>("DeleteTaskButton").IsVisible = false;
        Find<ProgressBar>("InstallProgressBar").IsVisible = false;
        Find<TextBlock>("InstallFlowStatus").Text = string.Empty;
    }

    private async Task ResumeSavedTaskAsync()
    {
        if (_busy || _selectedPack is null || _installTask is null) return;
        var workshopLink = string.Equals(Find<TextBox>("LinkBox").Text?.Trim(), _workshopUrl, StringComparison.OrdinalIgnoreCase)
            ? null : Find<TextBox>("LinkBox").Text?.Trim();
        Find<StackPanel>("InstallTargetPanel").IsVisible = false;
        await InstallAsync(workshopLink, _installTask.UseSteamCmd, _installTask.SkipModsDownload,
            _installTask.SkipWorkshopDownload);
    }

    private void ShowOssFallback(ModpackDefinition pack, bool skipModsDownload)
    {
        if (_closed)
        {
            return;
        }

        var button = Find<Button>("OssFallbackButton");
        button.IsVisible = !skipModsDownload &&
            !string.IsNullOrWhiteSpace(pack.ModsArchiveR2) &&
            !string.IsNullOrWhiteSpace(pack.ModsArchive);
        button.IsEnabled = true;
    }

    private void HideOssFallback()
    {
        if (_closed)
        {
            return;
        }

        Find<Button>("OssFallbackButton").IsVisible = false;
    }

    private void OnUseOssClick(object? sender, RoutedEventArgs e)
    {
        if (_archiveDownloadControl is null || _closed)
        {
            return;
        }

        Find<Button>("OssFallbackButton").IsVisible = false;
        Find<TextBlock>("StatusText").Text = OperationText.Choose(
            _language,
            "Cancelling Cloudflare R2; switching to Aliyun OSS...",
            "正在取消 Cloudflare R2，切换为阿里云 OSS...",
            "正在取消 Cloudflare R2，切換為阿里雲 OSS...",
            "Cloudflare R2 を中止し、Aliyun OSS に切り替えています..."
        );
        _archiveDownloadControl.SwitchToOss();
    }

    private void OnCancelOperationClick(object? sender, RoutedEventArgs e)
    {
        _operationCancellation?.Cancel();
        Find<TextBlock>("StatusText").Text =
            Localization.OperationCancelled(_language);
    }
    private static string StagingFolder(string? packId)
    {
        var value = string.IsNullOrWhiteSpace(packId) ? "pack" : packId.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(value
            .Select(character => invalid.Contains(character) ? '_' : character)
            .ToArray()).Trim();
        return "install-" + (safe.Length == 0 ? "pack" : safe);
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

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_busy)
        {
            TryClose();
            e.Handled = true;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        TryClose();
    }

    private void DisposeCover()
    {
        _coverBitmap?.Dispose();
        _coverStream?.Dispose();
        _coverBitmap = null;
        _coverStream = null;
    }

    private static HttpClient CreateImageHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PackFrame/1.0");
        return client;
    }
}









