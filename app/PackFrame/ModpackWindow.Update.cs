using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace PackFrame;

public partial class ModpackWindow
{
    private bool _committingUpdate;
    private bool _updateRunning;
    private readonly List<ModpackInstallStepRow> _updateStepRows = new();
    private static readonly Regex PercentPattern = new(@"\((\d+(?:\.\d+)?)%\)", RegexOptions.Compiled);
    private string T(string en, string zh, string hant, string ja) => OperationText.Choose(_language, en, zh, hant, ja);
    private void RefreshUpdateControls()
    {
        var valid = _currentInstance is { IsOfficial: false, IsScratch: false, IsDamaged: false };
        var match = valid && _selectedPack is not null && PackUpdateService.Matches(_currentInstance!, _selectedPack);
        var check = Find<Button>("CheckUpdateButton");
        check.Content = T("Check updates", "检查更新", "檢查更新", "更新を確認");
        check.IsVisible = match; check.IsEnabled = !_busy;
        var bind = Find<Button>("BindPackButton");
        bind.Content = T("Link this pack", "关联此合集", "關聯此合集", "このパックに関連付け");
        bind.IsVisible = valid && !match && _selectedPack?.Id is not null;
        bind.IsEnabled = !_busy;
        var restore = Find<Button>("RestoreUpdateButton");
        restore.Content = T("Restore previous update", "恢复上次更新", "還原上次更新", "前回の更新を復元");
        restore.IsVisible = valid && PackUpdateService.CanRestore(_currentInstance!);
        restore.IsEnabled = !_busy && _detailCancellation is null;
        Find<TextBlock>("UpdateVersionText").Text = match
            ? T("Installed: ", "已安装：", "已安裝：", "インストール済み: ") +
                (_currentInstance!.Metadata?.InstalledVersion ?? _currentInstance.Metadata?.InstalledRevision?.ToString() ?? "?")
            : string.Empty;
    }

    private bool CanChangeInstance()
    {
        if (_busy || _currentInstance is null || _currentInstance.IsDamaged) return false;
        if (GameLaunchService.IsRunning() || InstanceStore.HasPendingMods)
        {
            Find<TextBlock>("UpdateStatusText").IsVisible = true;
            Find<TextBlock>("UpdateStatusText").Text = InstanceStore.HasPendingMods
                ? Localization.UnsavedChanges(_language) : Localization.ModpackGameRunning(_language);
            return false;
        }
        return true;
    }

    private async void OnBindPackClick(object? sender, RoutedEventArgs e)
    {
        if (!CanChangeInstance() || _selectedPack is null) return;
        var selectedPack = _selectedPack;
        var alreadyBound = !string.IsNullOrWhiteSpace(_currentInstance?.Metadata?.PackSource);
        var confirm = new ConfirmWindow(alreadyBound
            ? T("This instance is already linked to another pack. Replace the binding? Existing files remain unowned; update conflicts will be asked.",
                "当前实例已关联其他合集。要改为关联此合集吗？现有文件不会自动归属，更新时会询问冲突。",
                "目前實例已關聯其他合集。要改為關聯此合集嗎？現有檔案不會自動歸屬，更新時會詢問衝突。",
                "このインスタンスは別のパックに関連付けられています。このパックに関連付け直しますか？既存ファイルは未所有のままで、更新時に衝突を確認します。")
            : T("Link this instance? Existing files remain unowned; conflicts will require a choice.",
                "关联当前实例？现有文件不会自动归属合集，更新时有冲突会询问。", "關聯目前實例？現有檔案不會自動歸屬合集，衝突時會詢問。",
                "このインスタンスを関連付けますか？既存ファイルの競合は確認されます。"),
            T("Link", "关联", "關聯", "関連付け"), Localization.CancelButton(_language));
        _busy = true;
        SetControls(false);
        try
        {
            if (!await confirm.ShowDialog<bool>(OwnerWindow!) || _closed) return;
            PackUpdateService.BindLegacy(_currentInstance!, selectedPack);
            ConfigApplied = true;
        }
        catch (Exception exception) { Find<TextBlock>("UpdateStatusText").Text = exception.Message; }
        finally { _busy = false; if (!_closed) SetControls(true); }
    }

    private void ResetUpdateFlow()
    {
        _updateStepRows.Clear();
        Find<ItemsControl>("UpdateStepsList").ItemsSource = null;
        Find<Border>("UpdateFlowPanel").IsVisible = false;
        var status = Find<TextBlock>("UpdateStatusText");
        status.IsVisible = false;
        status.Text = string.Empty;
        Find<TextBlock>("UpdateFlowStatus").Text = string.Empty;
        Find<ProgressBar>("UpdateProgressBar").IsVisible = false;
        Find<Button>("CancelUpdateButton").IsVisible = false;
    }

    private void InitializeUpdateSteps(ModpackDefinition pack, bool useSteamCmd)
    {
        var collectionId = ModpackService.ParseWorkshopId(pack.WorkshopCollectionId) ??
            ModpackService.ParseWorkshopId(pack.WorkshopUrl);
        var archiveValue = !string.IsNullOrWhiteSpace(pack.ModsArchiveR2) ? pack.ModsArchiveR2 : pack.ModsArchive;
        var hasArchive = false;
        var reuseBase = false;
        if (!string.IsNullOrWhiteSpace(archiveValue) && Uri.TryCreate(archiveValue, UriKind.Absolute, out var archiveUri))
        {
            var archiveName = ModpackService.ArchiveFileName(archiveUri);
            var installedName = _currentInstance?.Metadata?.ModsArchiveName;
            var existingMods = _currentInstance is null ? null : Path.Combine(_currentInstance.DirectoryPath, "Mods");
            reuseBase = !string.IsNullOrWhiteSpace(existingMods) && Directory.Exists(existingMods) &&
                ModpackService.ShouldReuseBaseArchive(archiveName, installedName);
            hasArchive = !reuseBase;
        }
        var hasOverlays = pack.Mods?.Any(mod =>
            string.Equals(mod.Source, "local", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(mod.DownloadUrl)) == true;
        var hasWorkshop = collectionId is not null || pack.Mods?.Any(mod =>
            string.Equals(mod.Source, "workshop", StringComparison.OrdinalIgnoreCase)) == true;

        var steps = new List<(string Id, string Title, bool Show)>
        {
            ("read-list", T("Read list", "读取列表", "讀取清單", "リストを読み込む"), true),
            ("download-workshop-collection", T("Download Workshop collection", "下载创意工坊合集", "下載創意工坊合集", "ワークショップコレクションをダウンロード"), collectionId is not null),
            ("download-local-archive", T("Download local mods", "下载本地模组", "下載本機模組", "ローカル MOD をダウンロード"), hasArchive),
            ("extract-local-mods", T("Extract local mods", "解压本地模组", "解壓本機模組", "ローカル MOD を展開"), hasArchive),
            ("download-local-overlays", T("Download local mod updates", "下载本地模组更新包", "下載本機模組更新包", "ローカル MOD 更新をダウンロード"), hasOverlays),
            ("steamcmd-workshop", T("SteamCMD Workshop downloads", "SteamCMD 下载创意工坊模组", "SteamCMD 下載創意工坊模組", "SteamCMD でワークショップ MOD をダウンロード"), useSteamCmd && hasWorkshop),
            ("download-config", T("Download config files", "下载配置文件", "下載設定檔", "設定ファイルをダウンロード"), pack.ConfigFiles.Count > 0),
            ("check", T("Check", "检查", "檢查", "確認"), true),
            ("commit", T("Overwrite instance", "覆盖实例", "覆蓋實例", "インスタンスを上書き"), true),
            ("complete", T("Complete", "完成", "完成", "完了"), true)
        };
        _updateStepRows.Clear();
        foreach (var (id, title, show) in steps.Where(item => item.Show))
        {
            _updateStepRows.Add(new ModpackInstallStepRow
            {
                Id = id,
                Title = title,
                Detail = string.Empty
            });
        }
        for (var i = 0; i < _updateStepRows.Count; i++)
        {
            _updateStepRows[i].HasPrevious = i > 0;
            _updateStepRows[i].ShowBottomConnector = i < _updateStepRows.Count - 1;
            _updateStepRows[i].PreviousIsDone = false;
        }
        Find<ItemsControl>("UpdateStepsList").ItemsSource = _updateStepRows.ToList();
    }

    private void UpdateUpdateStep(string step, string detail)
    {
        if (_closed) return;
        var currentIndex = _updateStepRows.FindIndex(row => row.Id == step);
        if (currentIndex >= 0)
        {
            for (var i = 0; i < _updateStepRows.Count; i++)
            {
                var row = _updateStepRows[i];
                if (i < currentIndex && !row.IsDone)
                {
                    row.IsDone = true;
                    row.IsCurrent = false;
                    if (string.IsNullOrWhiteSpace(row.Detail))
                        row.Detail = T("Done", "已完成", "已完成", "完了");
                }
                else if (i == currentIndex)
                {
                    row.IsCurrent = true;
                    row.IsDone = false;
                    row.Detail = detail;
                }
                else if (i > currentIndex)
                {
                    row.IsCurrent = false;
                }
                row.PreviousIsDone = i > 0 && _updateStepRows[i - 1].IsDone;
            }
            Find<ItemsControl>("UpdateStepsList").ItemsSource = _updateStepRows.ToList();
        }
        var progress = Find<ProgressBar>("UpdateProgressBar");
        if (step == "download-local-archive")
        {
            var match = PercentPattern.Match(detail);
            if (match.Success && double.TryParse(match.Groups[1].Value,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                progress.IsVisible = true;
                progress.Value = Math.Clamp(value, 0, 100);
            }
        }
        else if (step != "download-local-archive")
        {
            progress.IsVisible = false;
        }
        Find<TextBlock>("UpdateFlowStatus").Text = detail;
    }

    private void OnCancelUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (!_updateRunning) return;
        Find<TextBlock>("UpdateFlowStatus").Text =
            T("Cancelling...", "正在取消…", "正在取消…", "キャンセル中…");
        _operationCancellation?.Cancel();
    }

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (!CanChangeInstance() || _selectedItem is null || _indexUri is null || _game is null || _packRoot is null) return;
        _busy = true;
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        _updateRunning = true;
        SetControls(false);
        var statusText = Find<TextBlock>("UpdateStatusText");
        statusText.IsVisible = true;
        string? staging = null;
        var updateCompleted = false;
        try
        {
            Find<Border>("UpdateFlowPanel").IsVisible = false;
            statusText.Text = T("Checking updates...", "正在检查更新...", "正在檢查更新...", "更新を確認中...");
            var pack = await ModpackService.LoadPackAsync(_selectedItem.Entry, _indexUri, cancellation.Token);
            if (!PackUpdateService.Matches(_currentInstance!, pack)) throw new IOException("Pack identity changed.");
            if (pack.Revision is null || pack.Revision <= 0)
            { statusText.Text = T("No update version provided.", "此合集尚未提供更新版本。", "此合集尚未提供更新版本。", "更新バージョンがありません。"); return; }
            if (pack.Revision <= _currentInstance!.Metadata!.InstalledRevision)
            { statusText.Text = T("Up to date, or local revision is newer.", "已是最新版本，或本地版本较新。", "已是最新版本，或本機版本較新。", "最新、またはローカル版の方が新しいです。"); return; }
            var prompt = $"{pack.Name}: {pack.Version ?? pack.Revision.ToString()}\n{pack.Changelog}\n" +
                T("Download and review changes?", "下载更新并查看变更？", "下載更新並查看變更？", "更新をダウンロードして確認しますか？");
            if (!await new ConfirmWindow(prompt, T("Download", "下载", "下載", "ダウンロード"), Localization.CancelButton(_language)).ShowDialog<bool>(OwnerWindow!))
            {
                statusText.IsVisible = false;
                return;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            staging = Path.Combine(_packRoot, "runtime", StagingFolder(pack.Id));
            statusText.IsVisible = false;
            InitializeUpdateSteps(pack, _currentInstance.IsSteamCmd);
            Find<Border>("UpdateFlowPanel").IsVisible = true;
            Find<TextBlock>("UpdateFlowStatus").Text = T(
                "Downloading update...", "正在下载更新……", "正在下載更新……", "更新をダウンロード中…");
            var result = await ModpackService.InstallAsync(pack, _game, _packRoot, Path.Combine(staging, "Mods"),
                useSteamCmd: _currentInstance.IsSteamCmd,
                status: text => Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed) Find<TextBlock>("UpdateFlowStatus").Text = text;
                }),
                cancellationToken: cancellation.Token, language: _language,
                existingModsRoot: Path.Combine(_currentInstance.DirectoryPath, "Mods"),
                installedArchiveName: _currentInstance.Metadata?.ModsArchiveName,
                recordedOverlays: _currentInstance.Metadata?.AppliedOverlays,
                stepChanged: (step, text) => Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed) UpdateUpdateStep(step, text);
                }));
            cancellation.Token.ThrowIfCancellationRequested();
            UpdateUpdateStep("check", T("Checked.", "检查完成。", "檢查完成。", "確認完了。"));
            var plan = await Task.Run(() => PackUpdateService.Plan(_currentInstance, result));
            var choices = await new UpdateChoicesWindow(plan, _language).ShowDialog<UpdateChoices?>(OwnerWindow!);
            if (choices is null)
            {
                if (staging is not null) FileTransactions.TryDeleteDirectory(staging);
                ResetUpdateFlow();
                var cancelled = Find<TextBlock>("UpdateStatusText");
                cancelled.IsVisible = true;
                cancelled.Text = T("Update cancelled.", "已取消更新。", "已取消更新。", "更新をキャンセルしました。");
                return;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (GameLaunchService.IsRunning() || InstanceStore.HasPendingMods)
                throw new IOException("Game is running or unsaved changes exist.");
            Find<TextBlock>("UpdateFlowStatus").Text = T("Applying update...", "正在应用更新...", "正在套用更新...", "更新を適用中...");
            _committingUpdate = true;
            await Task.Run(() => PackUpdateService.Apply(_packRoot, _currentInstance, result, choices.KeepLocal, choices.KeepOrder));
            _committingUpdate = false;
            updateCompleted = true;
            ConfigApplied = true;
            foreach (var row in _updateStepRows)
            {
                row.IsDone = true;
                row.IsCurrent = false;
                if (string.IsNullOrWhiteSpace(row.Detail)) row.Detail = T("Done", "已完成", "已完成", "完了");
            }
            for (var i = 0; i < _updateStepRows.Count; i++)
                _updateStepRows[i].PreviousIsDone = i > 0 && _updateStepRows[i - 1].IsDone;
            Find<ItemsControl>("UpdateStepsList").ItemsSource = _updateStepRows.ToList();
            Find<ProgressBar>("UpdateProgressBar").IsVisible = false;
            Find<TextBlock>("UpdateFlowStatus").Text = T("Update complete.", "更新完成。", "更新完成。", "更新完了。");
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                var message = T("Update cancelled.", "已取消更新。", "已取消更新。", "更新をキャンセルしました。");
                if (Find<Border>("UpdateFlowPanel").IsVisible)
                    Find<TextBlock>("UpdateFlowStatus").Text = message;
                else
                {
                    statusText.IsVisible = true;
                    statusText.Text = message;
                }
            }
        }
        catch (Exception exception)
        {
            AppLog.Error("Update instance", exception);
            if (!_closed)
            {
                if (Find<Border>("UpdateFlowPanel").IsVisible)
                {
                    Find<TextBlock>("UpdateFlowStatus").Text = exception.Message;
                    var active = _updateStepRows.FirstOrDefault(row => row.IsCurrent);
                    if (active is not null)
                    {
                        active.Detail = exception.Message;
                        Find<ItemsControl>("UpdateStepsList").ItemsSource = _updateStepRows.ToList();
                    }
                }
                else
                {
                    statusText.IsVisible = true;
                    statusText.Text = exception.Message;
                }
            }
        }
        finally
        {
            _updateRunning = false;
            _committingUpdate = false;
            if (updateCompleted && staging is not null) FileTransactions.TryDeleteDirectory(staging);
            _archiveDownloadControl?.Dispose();
            _archiveDownloadControl = null;
            _operationCancellation = null; _busy = false;
            if (!_closed) SetControls(true);
        }
    }

    private async void OnRestoreUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (!CanChangeInstance()) return;
        if (!await new ConfirmWindow(T("Restore files changed by the last update? Saves and external Steam mods are not restored.",
            "恢复上次更新涉及的文件？不恢复存档或外部 Steam 模组。", "還原上次更新涉及的檔案？不還原存檔或外部 Steam 模組。",
            "前回の更新が変更したファイルを復元しますか？セーブと外部 Steam MOD は対象外です。"),
            T("Restore", "恢复", "還原", "復元"), Localization.CancelButton(_language)).ShowDialog<bool>(OwnerWindow!)) return;
        _busy = true; _committingUpdate = true; SetControls(false);
        try { await Task.Run(() => PackUpdateService.Restore(_currentInstance!)); ConfigApplied = true; }
        catch (Exception exception) { AppLog.Error("Restore update", exception); Find<TextBlock>("UpdateStatusText").IsVisible = true; Find<TextBlock>("UpdateStatusText").Text = exception.Message; }
        finally { _committingUpdate = false; _busy = false; if (!_closed) SetControls(true); }
    }
}
