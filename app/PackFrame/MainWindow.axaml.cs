using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace PackFrame;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush TextBrush = ThemeService.PrimaryTextBrush;
    private static readonly SolidColorBrush SecondaryBorderBrush = ThemeService.SecondaryBrush;
    private static readonly SolidColorBrush FilterLinePenBrush = new(Color.Parse("#0D1117"));
    private static readonly TextDecorationCollection StrikethroughDecorations = new()
    {
        new TextDecoration
        {
            Location = TextDecorationLocation.Strikethrough,
            Stroke = FilterLinePenBrush,
            StrokeThickness = 2,
            StrokeThicknessUnit = TextDecorationUnit.Pixel
        }
    };
    private static readonly TextDecorationCollection UnderlineDecorations = new()
    {
        new TextDecoration
        {
            Location = TextDecorationLocation.Underline,
            Stroke = FilterLinePenBrush,
            StrokeThickness = 2,
            StrokeThicknessUnit = TextDecorationUnit.Pixel
        }
    };
    private static readonly DropShadowEffect TextOutlineEffect = new()
    {
        Color = Colors.Black,
        BlurRadius = 2.2,
        OffsetX = 0,
        OffsetY = 0,
        Opacity = 1
    };

    private enum ProblemFilterMode
    {
        Off,
        Hide,
        Only
    }

    private sealed class ProblemFilterState
    {
        public ProblemFilterMode Sort;
        public ProblemFilterMode Version;
        public ProblemFilterMode Duplicate;
        public ProblemFilterMode Local;
    }

    private readonly AppConfig _config;
    private readonly TextBox _pathBox;
    private readonly Border _pathField;
    private readonly Button _languageButton;
    private readonly Button _autoDetectGameButton;
    private readonly Button _browseButton;
    private readonly Button _paintModeButton;
    private readonly Button _thumbnailToggleButton;
    private readonly Button _batchCategoryButton;
    private readonly Button _modCategoryButton;
    private readonly TextBox _noteAliasBox;
    private readonly TextBox _noteCategoryBox;
    private ModInfo? _detailMod;
    private readonly Button _undoButton;
    private readonly Button _redoButton;
    private readonly Button _launchButton;
    private readonly Button _terminateGameButton;
    private readonly Button _saveButton;
    private readonly Button _refreshButton;
    private readonly Button _syncConfigButton;
    private readonly Button _githubLinkButton;
    private readonly Button _discordLinkButton;
    private readonly Button _backgroundButton;
    private readonly Button _checkUpdateButton;
    private bool _checkingUpdate;
    private readonly SelectableTextBlock _qqGroupText;
    private readonly TextBox _inactiveSearchBox;
    private readonly TextBox _activeSearchBox1;
    private readonly TextBox _activeSearchBox2;
    private readonly ComboBox _inactiveSearchField;
    private readonly ComboBox _activeSearchField1;
    private readonly ComboBox _activeSearchField2;
    private readonly Button _inactiveSourceButton;
    private readonly Button _inactiveSortButton;
    private readonly Button _inactiveCategoryModeButton;
    private readonly Button _inactiveCollapseCategoriesButton;
    private readonly HashSet<string> _collapsedCategories = new(StringComparer.OrdinalIgnoreCase);
    private CategoryHeaderRow? _pressedCategoryHeader;
    private readonly Button _activeSourceButton1;
    private readonly Button _activeSourceButton2;
    private readonly Button _inactiveViewModeButton;
    private readonly Button _activeViewModeButton1;
    private readonly Button _activeViewModeButton2;
    private readonly TextBlock _inactiveHeader;
    private readonly TextBlock _activeHeader1;
    private readonly TextBlock _activeHeader2;
    private readonly TextBlock _inactiveProblemV;
    private readonly TextBlock _inactiveProblemR;
    private readonly TextBlock _inactiveLocalCount;
    private readonly TextBlock _activeProblemS1;
    private readonly TextBlock _activeProblemV1;
    private readonly TextBlock _activeProblemR1;
    private readonly TextBlock _activeLocalCount1;
    private readonly TextBlock _activeProblemS2;
    private readonly TextBlock _activeProblemV2;
    private readonly TextBlock _activeProblemR2;
    private readonly TextBlock _activeLocalCount2;
    private readonly Button _activeMissing1;
    private readonly Button _activeMissing2;
    private readonly ComboBox _instanceCombo1;
    private readonly ComboBox _instanceCombo2;
    private readonly Button _instanceActionButton1;
    private readonly Button _instanceActionButton2;
    private readonly Button _modpackButton1;
    private readonly Button _modpackButton2;
    private readonly Button _autoSortButton1;
    private readonly Button _autoSortButton2;
    private readonly ListBox _inactiveList;
    private readonly ListBox _activeList1;
    private readonly ListBox _activeList2;
    private readonly Border _activeColumn1;
    private readonly Border _activeColumn2;
    private readonly Border _activePaneHeader1;
    private readonly Border _activePaneHeader2;
    private readonly SelectableTextBlock _nameLabel;
    private readonly SelectableTextBlock _authorLabel;
    private readonly SelectableTextBlock _pathLabel;
    private readonly SelectableTextBlock _packageLabel;
    private readonly SelectableTextBlock _descriptionLabel;
    private readonly TextBox _nameValue;
    private readonly TextBox _authorValue;
    private readonly TextBox _pathValue;
    private readonly TextBox _packageValue;
    private readonly SelectableTextBlock _descriptionValue;
    private readonly Border _prerequisitesSection;
    private readonly TextBlock _prerequisitesLabel;
    private readonly TextBlock _prerequisitesHint;
    private readonly StackPanel _prerequisitesItems;
    private readonly Image _previewImage;
    private readonly Canvas _dragOverlay;
    private readonly Border _dragGhost;
    private readonly TextBlock _dragGhostText;
    private readonly Border _insertionLine;
    private readonly Border _undoToast;
    private readonly TextBlock _undoToastText;
    private readonly DispatcherTimer _undoToastTimer;
    private IDisposable? _problemTooltipCloseTimer;
    private const int StartupRefreshDelayMs = 3000;
    private IDisposable? _problemTooltipShowTimer;
    private IDisposable? _memoryTrimTimer;
    private DateTime _lastMemoryTrim = DateTime.MinValue;
    private long _lastTrimHeap;
    private readonly DispatcherTimer _memoryMonitor = new()
    {
        Interval = TimeSpan.FromSeconds(20)
    };
    private readonly Popup _modBadgePopup;
    private Control? _problemTooltipTarget;
    private IPointer? _problemTooltipPointer;
    // Big JSON tables and mod lists leave the large object heap fragmented; compact it
    // after the refresh burst settles, but not more often than every 5 seconds.
    private void ScheduleMemoryTrim()
    {
        _memoryTrimTimer?.Dispose();
        _memoryTrimTimer = DispatcherTimer.RunOnce(TryTrimMemory, TimeSpan.FromSeconds(1.5));
    }

    private void TryTrimMemory()
    {
        var since = DateTime.UtcNow - _lastMemoryTrim;
        if (since < TimeSpan.FromSeconds(5))
        {
            _memoryTrimTimer = DispatcherTimer.RunOnce(
                TryTrimMemory, TimeSpan.FromSeconds(5) - since);
            return;
        }

        _memoryTrimTimer = null;
        _lastMemoryTrim = DateTime.UtcNow;
        Task.Run(() =>
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            _lastTrimHeap = GC.GetTotalMemory(true);
        });
    }

    // Thumbnails load only for rows that actually appear on screen.
    private async void OnModThumbnailAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_config.ShowThumbnails) return;
        if (sender is not Control control || control.DataContext is not ModInfo mod) return;
        if (mod.HasThumbnail) return;

        var path = mod.PreviewPath ?? ModCatalog.FindPreview(mod.Path);
        if (string.IsNullOrWhiteSpace(path)) return;

        var cached = ModThumbnailCache.TryGet(path);
        if (cached is not null)
        {
            mod.Thumbnail = cached;
            return;
        }

        var bitmap = await ModThumbnailCache.LoadAsync(path);
        if (bitmap is not null && !mod.HasThumbnail)
        {
            mod.Thumbnail = bitmap;
        }
    }

    // The inner scroll viewer sizes to the widest sibling (the no-wrap path), so cap the
    // description to the visible width to make it wrap inside the pane.
    private void UpdateDescriptionWidth()
    {
        if (_descriptionValue is null) return;
        var width = Find<ScrollViewer>("DetailsScroll").Bounds.Width - 20;
        if (width > 0)
        {
            _descriptionValue.MaxWidth = width;
        }
    }

    private void OnThumbnailToggleClick(object? sender, RoutedEventArgs e)
    {
        _config.ShowThumbnails = !_config.ShowThumbnails;
        _config.Save();
        ApplyThumbnailSetting();
    }

    private void ApplyThumbnailSetting()
    {
        var on = _config.ShowThumbnails;
        _thumbnailToggleButton.Content = UpdateText("Thumbnails", "缩略图", "縮圖", "サムネイル");
        // Normal look while on; faded out while off.
        _thumbnailToggleButton.Background = SecondaryBorderBrush;
        _thumbnailToggleButton.Foreground = Brushes.White;
        _thumbnailToggleButton.Opacity = on ? 1 : 0.45;
        foreach (var list in new[] { _inactiveList, _activeList1, _activeList2 })
        {
            list.Classes.Set("no-thumbs", !on);
        }

        if (!on)
        {
            ModThumbnailCache.Clear();
            _allMods = _allMods.Select(mod =>
            {
                mod.Thumbnail = null;
                return mod;
            }).ToList();
        }

        // Rebuilding the rows is what makes them (re)load pictures.
        if (_allMods.Count > 0)
        {
            RefreshManager(false);
        }
    }

    // Title follows the assembly version, so a release only bumps the csproj.
    private static string AppTitle => "Rimworld PackFrame " + UpdateService.CurrentVersion + " by ZX";

    private Control? _pathLink;
    private IBrush? _pathLinkForeground;
    private TextDecorationCollection? _pathLinkDecorations;
    private Thickness _pathLinkThickness;
    private IBrush? _pathLinkBorderBrush;
    private readonly Border _pathUnderline;
    private static readonly IBrush PathLinkBrush = new SolidColorBrush(Color.FromRgb(0x4D, 0xA6, 0xFF));

    private const string ScratchFolderName = "__scratch__";
    private List<ModInfo> _allMods = new();
    private Dictionary<string, ModInfo> _modsById = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<ModInfo>> _modsByPackage = new(StringComparer.OrdinalIgnoreCase);
    private List<ManagedInstance> _instances = new();
    private readonly List<string> _scratchActiveIds = new();
    private readonly ObservableCollection<InstanceSelectorItem> _instanceNames1 = new();
    private readonly ObservableCollection<InstanceSelectorItem> _instanceNames2 = new();
    private int _inactiveCount;
    private int _active1Count;
    private int _active2Count;
    private List<MissingModRow> _missingMods1 = new();
    private List<MissingModRow> _missingMods2 = new();
    private int _loadVersion;
    private bool _refreshing;
    private bool _loadingMods;
    private bool _updatingInstances;
    private string? _lastLoadedGamePath;
    private string? _packRoot;
    private string? _gameVersion;
    private RimWorldInstallation? _gameInstallation;
    private Bitmap? _previewBitmap;
    private ListBox? _selectionAnchorList;
    private int _selectionAnchorIndex = -1;
    private ListBox? _pressedMultiList;
    private List<ModInfo>? _pressedMultiMods;
    private ListBox? _pressedSnapshotList;
    private List<ModInfo> _pressedSnapshotMods = new();
    private ListBox? _rangeSelectionList;
    private List<ModInfo>? _rangeSelectionMods;
    private ListBox? _dragSourceList;
    private Point _dragStartPoint;
    private DragPayload? _dragPayload;
    private bool _customDragActive;
    private bool _paintMode;
    private bool _paintEraser;
    private string? _paintColorHex;
    private bool _painting;
    private ListBox? _paintList;
    private int _paintColumn;
    private ModColorData? _paintData;
    private readonly Dictionary<string, string?> _paintBeforeColors =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _paintedIds =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _autoScrollTimer;
    private ListBox? _autoScrollList;
    private int _autoScrollDirection;
    private ListBox? _lastPressList;
    private ModInfo? _lastPressMod;
    private long _lastPressTicks;
    private int _lastEnableColumn = 1;
    private int _lastInstanceIndex1 = -1;
    private int _lastInstanceIndex2 = -1;
    private readonly HashSet<Control> _instanceContainers1 = new();
    private readonly HashSet<Control> _instanceContainers2 = new();
    private ComboBox? _instanceDragCombo;
    private Control? _instanceDragContainer;
    private int _instanceDragIndex = -1;
    private int _instanceDragBoundary = 2;
    private Point _instanceDragStart;
    private bool _instanceDragActive;
    private bool _instanceDragStarted;
    private TopLevel? _instanceDragTopLevel;
    private ComboBoxItem? _instanceDropTarget;
    private bool _updatingSearch;
    private int _inactiveSortField = 6;
    private int _officialSortField = -1;   // sort to restore when leaving an official instance
    private bool _inactiveSortAscending = true;
    private int? _pendingInactiveSortField;
    private Control? _sortMenuAnchor;
    private readonly ProblemFilterState _inactiveFilter = new();
    private readonly ProblemFilterState _activeFilter1 = new();
    private readonly ProblemFilterState _activeFilter2 = new();
    private readonly ModSearchState _inactiveSearch = new();
    private readonly ModSearchState _activeSearch1 = new();
    private readonly ModSearchState _activeSearch2 = new();
    private ListBoxItem? _hoveredItem;
    private bool _instanceAddRequested;
    private ListBox? _lastHoverList;
    private Point? _lastHoverPoint;
    private readonly List<UndoEntry> _undoHistory = new();
    private readonly List<UndoEntry> _redoHistory = new();
    private ListBox? _pendingCollapseList;
    private ModInfo? _pendingCollapseMod;
    private int _pendingCollapseIndex = -1;

    public MainWindow()
        : this(AppConfig.Load())
    {
    }

    public MainWindow(AppConfig config)
    {
        _config = config;
        _inactiveSortField = 6;
        InitializeComponent();

        _pathBox = Find<TextBox>("PathBox");
        _pathField = Find<Border>("PathField");
        _languageButton = Find<Button>("LanguageButton");
        _autoDetectGameButton = Find<Button>("AutoDetectGameButton");
        _browseButton = Find<Button>("BrowseButton");
        _paintModeButton = Find<Button>("PaintModeButton");
        _thumbnailToggleButton = Find<Button>("ThumbnailToggleButton");
        _batchCategoryButton = Find<Button>("BatchCategoryButton");
        _modCategoryButton = Find<Button>("ModCategoryButton");
        _noteAliasBox = Find<TextBox>("NoteAliasBox");
        _noteCategoryBox = Find<TextBox>("NoteCategoryBox");
        _undoButton = Find<Button>("UndoButton");
        _redoButton = Find<Button>("RedoButton");
        _launchButton = Find<Button>("LaunchButton");
        _terminateGameButton = Find<Button>("TerminateGameButton");
        _launchTargetText = Find<TextBlock>("LaunchTargetText");
        _saveButton = Find<Button>("SaveButton");
        _refreshButton = Find<Button>("RefreshButton");
        _syncConfigButton = Find<Button>("SyncConfigButton");
        _githubLinkButton = Find<Button>("GithubLinkButton");
        _discordLinkButton = Find<Button>("DiscordLinkButton");
        _backgroundButton = Find<Button>("BackgroundButton");
        _checkUpdateButton = Find<Button>("CheckUpdateButton");
        _qqGroupText = Find<SelectableTextBlock>("QqGroupText");
        _inactiveSearchBox = Find<TextBox>("InactiveSearchBox");
        _activeSearchBox1 = Find<TextBox>("ActiveSearchBox1");
        _activeSearchBox2 = Find<TextBox>("ActiveSearchBox2");
        _inactiveSearchField = Find<ComboBox>("InactiveSearchField");
        _activeSearchField1 = Find<ComboBox>("ActiveSearchField1");
        _activeSearchField2 = Find<ComboBox>("ActiveSearchField2");
        _inactiveSourceButton = Find<Button>("InactiveSourceButton");
        _inactiveSortButton = Find<Button>("InactiveSortButton");
        _inactiveCategoryModeButton = Find<Button>("InactiveCategoryModeButton");
        _inactiveCollapseCategoriesButton = Find<Button>("InactiveCollapseCategoriesButton");
        foreach (var cat in _config.CollapsedCategories)
        {
            if (!string.IsNullOrWhiteSpace(cat)) _collapsedCategories.Add(cat);
        }
        _activeSourceButton1 = Find<Button>("ActiveSourceButton1");
        _activeSourceButton2 = Find<Button>("ActiveSourceButton2");
        _inactiveViewModeButton = Find<Button>("InactiveViewModeButton");
        _activeViewModeButton1 = Find<Button>("ActiveViewModeButton1");
        _activeViewModeButton2 = Find<Button>("ActiveViewModeButton2");
        _inactiveHeader = Find<TextBlock>("InactiveHeader");
        _activeHeader1 = Find<TextBlock>("ActiveHeader1");
        _activeHeader2 = Find<TextBlock>("ActiveHeader2");
        _inactiveProblemV = Find<TextBlock>("InactiveProblemV");
        _inactiveProblemR = Find<TextBlock>("InactiveProblemR");
        _inactiveLocalCount = Find<TextBlock>("InactiveLocalCount");
        _activeProblemS1 = Find<TextBlock>("ActiveProblemS1");
        _activeProblemV1 = Find<TextBlock>("ActiveProblemV1");
        _activeProblemR1 = Find<TextBlock>("ActiveProblemR1");
        _activeLocalCount1 = Find<TextBlock>("ActiveLocalCount1");
        _activeProblemS2 = Find<TextBlock>("ActiveProblemS2");
        _activeProblemV2 = Find<TextBlock>("ActiveProblemV2");
        _activeProblemR2 = Find<TextBlock>("ActiveProblemR2");
        _activeLocalCount2 = Find<TextBlock>("ActiveLocalCount2");
        _activeMissing1 = Find<Button>("ActiveMissing1");
        _activeMissing2 = Find<Button>("ActiveMissing2");
        _instanceCombo1 = Find<ComboBox>("InstanceCombo1");
        _instanceCombo2 = Find<ComboBox>("InstanceCombo2");
        _sameListBadge1 = Find<Border>("SameListBadge1");
        _sameListBadge2 = Find<Border>("SameListBadge2");
        _instanceCombo1.ItemsSource = _instanceNames1;
        _instanceCombo2.ItemsSource = _instanceNames2;
        _instanceActionButton1 = Find<Button>("InstanceActionButton1");
        _instanceActionButton2 = Find<Button>("InstanceActionButton2");
        _modpackButton1 = Find<Button>("ModpackButton1");
        _modpackButton2 = Find<Button>("ModpackButton2");
        _autoSortButton1 = Find<Button>("AutoSortButton1");
        _autoSortButton2 = Find<Button>("AutoSortButton2");
        _instanceCombo1.ContainerPrepared += (_, args) =>
            RegisterInstanceContainer(
                _instanceCombo1,
                args.Container,
                _instanceContainers1
            );
        _instanceCombo2.ContainerPrepared += (_, args) =>
            RegisterInstanceContainer(
                _instanceCombo2,
                args.Container,
                _instanceContainers2
            );
        _instanceCombo1.DropDownOpened += (_, _) =>
            AttachInstanceContainers(_instanceCombo1, _instanceContainers1);
        _instanceCombo2.DropDownOpened += (_, _) =>
            AttachInstanceContainers(_instanceCombo2, _instanceContainers2);
        _inactiveList = Find<ListBox>("InactiveList");
        _activeList1 = Find<ListBox>("ActiveList1");
        _activeList2 = Find<ListBox>("ActiveList2");
        ApplyThumbnailSetting();
        _activeColumn1 = Find<Border>("ActiveColumn1");
        _activeColumn2 = Find<Border>("ActiveColumn2");
        _activePaneHeader1 = Find<Border>("ActivePaneHeader1");
        _activePaneHeader2 = Find<Border>("ActivePaneHeader2");
        _nameLabel = Find<SelectableTextBlock>("NameLabel");
        _authorLabel = Find<SelectableTextBlock>("AuthorLabel");
        _pathLabel = Find<SelectableTextBlock>("PathLabel");
        _packageLabel = Find<SelectableTextBlock>("PackageLabel");
        _descriptionLabel = Find<SelectableTextBlock>("DescriptionLabel");
        _nameValue = Find<TextBox>("NameValue");
        _authorValue = Find<TextBox>("AuthorValue");
        _pathValue = Find<TextBox>("PathValue");
        _packageValue = Find<TextBox>("PackageValue");
        _descriptionValue = Find<SelectableTextBlock>("DescriptionValue");
        _prerequisitesSection = Find<Border>("PrerequisitesSection");
        _prerequisitesLabel = Find<TextBlock>("PrerequisitesLabel");
        _prerequisitesHint = Find<TextBlock>("PrerequisitesHint");
        _prerequisitesItems = Find<StackPanel>("PrerequisitesItems");
        _previewImage = Find<Image>("PreviewImage");
        _dragOverlay = Find<Canvas>("DragOverlay");
        _dragGhost = Find<Border>("DragGhost");
        _dragGhostText = Find<TextBlock>("DragGhostText");
        _dragGhostAction = Find<TextBlock>("DragGhostAction");
        _dropTargetOutline = Find<Border>("DropTargetOutline");
        _insertionLine = Find<Border>("InsertionLine");
        _undoToast = Find<Border>("UndoToast");
        _undoToastText = Find<TextBlock>("UndoToastText");
        _autoScrollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _autoScrollTimer.Tick += (_, _) => OnAutoScrollTick();

        _undoToastTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _undoToastTimer.Tick += (_, _) =>
        {
            _undoToastTimer.Stop();
            _undoToast.IsVisible = false;
        };

        _modBadgePopup = new Popup
        {
            IsLightDismissEnabled = false,
            Placement = PlacementMode.Top
        };
        // Inherit control themes, including visible text-selection highlights.
        LogicalChildren.Add(_modBadgePopup);
        _memoryMonitor.Tick += (_, _) =>
        {
            // Thumbnail decoding and list rebuilds leave large unreferenced arrays behind;
            // the heap only gives them back after a compacting collection.
            if (GC.GetTotalMemory(false) - _lastTrimHeap < 32L * 1024 * 1024) return;
            TryTrimMemory();
        };
        _memoryMonitor.Start();
        PointerMoved += OnProblemTooltipPointerMoved;
        foreach (var label in new[]
                 {
                     _inactiveProblemV,
                     _inactiveProblemR,
                     _activeProblemS1,
                     _activeProblemV1,
                     _activeProblemR1,
                     _activeProblemS2,
                     _activeProblemV2,
                     _activeProblemR2,
                     _inactiveLocalCount,
                     _activeLocalCount1,
                     _activeLocalCount2
                 })
        {
            // Hover the whole highlighted Border, not just the label text.
            var hover = label.Parent as Control ?? label;
            ToolTip.SetServiceEnabled(hover, false);
            hover.PointerEntered += OnProblemLabelPointerEntered;
            hover.PointerExited += OnProblemLabelPointerExited;
        }

        foreach (var list in GetModLists())
        {
            list.Focusable = true;
            list.SelectionMode = SelectionMode.Multiple;
            list.AddHandler(
                InputElement.PointerPressedEvent,
                OnModListPointerPressed,
                RoutingStrategies.Tunnel,
                true
            );

            list.PointerMoved += OnModListPointerMoved;
            list.PointerReleased += OnModListPointerReleased;
            list.PointerExited += OnModListPointerExited;
            list.AddHandler(
                InputElement.PointerWheelChangedEvent,
                OnModListWheelShiftPage,
                RoutingStrategies.Tunnel,
                true
            );
            list.PointerCaptureLost += (_, _) =>
            {
                if (_noteBatchIds.Count > 0)
                {
                    FinishNoteBatch();
                }
                if (_painting)
                {
                    FinishPaint();
                }
                if (_customDragActive)
                {
                    EndModDrag();
                }
            };
            list.AddHandler(
                InputElement.PointerWheelChangedEvent,
                OnModListPointerWheelChanged,
                RoutingStrategies.Tunnel,
                true
            );
        }

        _activeColumn1.AddHandler(
            InputElement.PointerPressedEvent,
            OnActiveColumnPointerPressed,
            RoutingStrategies.Tunnel,
            true
        );
        _activeColumn2.AddHandler(
            InputElement.PointerPressedEvent,
            OnActiveColumnPointerPressed,
            RoutingStrategies.Tunnel,
            true
        );

        _packRoot = AppPaths.FindPackRoot();
        InitializePaneSelection();
        InitializePaneNavigation();
        ApplyLocalization();
        UpdateEnableTargetBorders();
        UpdateUndoButton();
        Title = AppTitle;

        _pathBox.KeyDown += OnPathKeyDown;
        _pathBox.LostFocus += OnPathLostFocus;
        _pathBox.TextChanged += OnPathTextChanged;
        // Read-only value boxes keep their selection highlight after focus moves away.
        foreach (var valueBox in new[] { _nameValue, _authorValue, _packageValue, _pathValue })
        {
            valueBox.LostFocus += (sender, _) =>
            {
                if (sender is TextBox box)
                {
                    box.SelectionStart = 0;
                    box.SelectionEnd = 0;
                }
            };
        }
        AddHandler(
            InputElement.PointerReleasedEvent,
            OnWindowPointerReleasedDisarmPathLink,
            RoutingStrategies.Bubble,
            true
        );
        _pathValue.AddHandler(
            InputElement.PointerReleasedEvent,
            OnDetailPathReleased,
            RoutingStrategies.Tunnel,
            true
        );
        _pathUnderline = Find<Border>("PathLinkUnderline");
        var detailsScroll = Find<ScrollViewer>("DetailsScroll");
        detailsScroll.SizeChanged += (_, _) => UpdateDescriptionWidth();
        UpdateDescriptionWidth();
        // The details pane scrolls itself; a click inside the description must not ask
        // the ScrollViewer to bring the caret into view.
        Find<Grid>("DetailsPane").AddHandler(
            Control.RequestBringIntoViewEvent,
            OnDetailsRequestBringIntoView,
            RoutingStrategies.Bubble,
            true
        );
        _languageButton.Click += OnLanguageClick;
        _browseButton.Click += OnBrowseClick;
        _undoButton.Click += OnUndoClick;
        _redoButton.Click += OnRedoClick;
        _inactiveSearchBox.TextChanged += (_, _) =>
        {
            SyncSearchClear(_inactiveSearchBox, "InactiveSearchClear");
            OnSearchTextChanged(_inactiveSearch, _inactiveSearchBox.Text, _inactiveList);
        };
        _activeSearchBox1.TextChanged += (_, _) =>
        {
            SyncSearchClear(_activeSearchBox1, "ActiveSearchClear1");
            OnSearchTextChanged(_activeSearch1, _activeSearchBox1.Text, _activeList1);
        };
        _activeSearchBox2.TextChanged += (_, _) =>
        {
            SyncSearchClear(_activeSearchBox2, "ActiveSearchClear2");
            OnSearchTextChanged(_activeSearch2, _activeSearchBox2.Text, _activeList2);
        };
        _inactiveSearchField.SelectionChanged += (_, _) =>
            OnSearchFieldChanged(_inactiveSearch, _inactiveSearchField, _inactiveList);
        _activeSearchField1.SelectionChanged += (_, _) =>
            OnSearchFieldChanged(_activeSearch1, _activeSearchField1, _activeList1);
        _activeSearchField2.SelectionChanged += (_, _) =>
            OnSearchFieldChanged(_activeSearch2, _activeSearchField2, _activeList2);

        _inactiveSearchField.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnSearchFieldWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _activeSearchField1.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnSearchFieldWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _activeSearchField2.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnSearchFieldWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _inactiveSourceButton.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnSourceWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _activeSourceButton1.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnSourceWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _activeSourceButton2.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnSourceWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _inactiveSortButton.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnSortWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _instanceCombo1.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnInstanceComboWheel,
            RoutingStrategies.Tunnel,
            true
        );
        _instanceCombo2.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnInstanceComboWheel,
            RoutingStrategies.Tunnel,
            true
        );
        AddHandler(
            InputElement.KeyDownEvent,
            OnWindowKeyDown,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
            true
        );
        AddHandler(
            InputElement.PointerPressedEvent,
            OnWindowPointerPressed,
            RoutingStrategies.Tunnel,
            true
        );
        AddHandler(
            InputElement.PointerPressedEvent,
            OnScrollBarPointerPressed,
            RoutingStrategies.Tunnel,
            true
        );
        Closing += OnClosing;

        if (!string.IsNullOrWhiteSpace(_config.GamePath))
        {
            _pathBox.Text = UpperDrive(_config.GamePath);
            ValidatePath(save: false);
        }

        Opened += (_, _) =>
        {
            ShowAppUpdateResult();
            var indexUrl = ModpackService.StartupIndexUrl(_config.ModpackIndexUrl);
            _ = Task.Run(async () =>
            {
                // Let the initial mod scan finish before competing for threads and disk.
                await Task.Delay(StartupRefreshDelayMs);
                try { await ModpackCatalogCache.Shared.RefreshAsync(indexUrl); }
                catch (Exception exception) { AppLog.Error("Refresh modpack index on startup: " + indexUrl, exception); }
            });
            _ = Task.Run(async () =>
            {
                await Task.Delay(StartupRefreshDelayMs);
                try { await CommunityRulesCache.Shared.RefreshAsync(); }
                catch (Exception exception) { AppLog.Error("Refresh community rules on startup", exception); }
                try { await WorkshopMapCache.Shared.RefreshAsync(); }
                catch (Exception exception) { AppLog.Error("Refresh workshop map on startup", exception); }
                try { await ModCategoryDatabase.RefreshAsync(); }
                catch (Exception exception) { AppLog.Error("Refresh mod categories on startup", exception); }
            });
            Dispatcher.UIThread.Post(
                () => _inactiveList.Focus(),
                DispatcherPriority.Loaded
            );
            if (_gameInstallation is null)
            {
                _ = AutoDetectGameAsync();
            }
        };
    }

    private T Find<T>(string name) where T : Control
    {
        return this.FindControl<T>(name)
            ?? throw new InvalidOperationException($"{name} was not found.");
    }

    private static TextBlock CreateConfigTooltip(string text)
    {
        return new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420
        };
    }

    private void ApplyLocalization()
    {
        var language = _config.Language;
        _autoDetectGameButton.Content = Localization.AutoDetectButton(language);
        _browseButton.Content = Localization.BrowseButton(language);
        UpdatePaintButtonVisual();
        _thumbnailToggleButton.Content = UpdateText(
            "Thumbnails", "缩略图", "縮圖", "サムネイル");
        _undoButton.Content = Localization.Undo(language);
        _redoButton.Content = Localization.Redo(language);
        _githubLinkButton.Content = "GitHub";
        _discordLinkButton.Content = "Discord";
        _backgroundButton.Content = OperationText.Choose(
            language,
            "Background color",
            "背景色",
            "背景色",
            "背景色"
        );
        _checkUpdateButton.Content = OperationText.Choose(
            language,
            "Check updates",
            "检查更新",
            "檢查更新",
            "更新を確認"
        );
        Find<Button>("LogButton").Content = Localization.LogButton(language);
        _modCategoryButton.Content = UpdateText("Mod categories", "模组分类", "模組分類", "MOD分類");
        UpdateBatchCategoryButtonVisual();
        UpdateInactiveCategoryModeButton();
        _inactiveCollapseCategoriesButton.Content = UpdateText("Collapse", "折叠", "摺疊", "折りたたむ");
        ToolTip.SetTip(_inactiveCollapseCategoriesButton, UpdateText("Collapse or expand all folders", "折叠/展开全部文件夹", "摺疊/展開全部資料夾", "すべてのフォルダーを折りたたむ/展開"));
        _noteAliasBox.PlaceholderText = UpdateText("Note name", "备注名", "備註名", "メモ名");
        _noteCategoryBox.PlaceholderText = UpdateText("Category (use / to create folder levels)", "分类（用“/”分文件夹层次）", "分類（用「/」分資料夾層次）", "「/」でフォルダー階層を分ける");
        _qqGroupText.Text = OperationText.Choose(
            language,
            "QQ group: 960717872",
            "交流QQ群：960717872",
            "交流QQ群：960717872",
            "交流QQグループ：960717872"
        );
        _refreshButton.Content = Localization.Refresh(language);
        _syncConfigButton.Content = Localization.SyncConfig(language);
        _modpackButton1.Content = Localization.ModpacksButton(language);
        _modpackButton2.Content = Localization.ModpacksButton(language);
        var autoSortLabel = UpdateText("Auto sort", "自动排序", "自動排序", "自動ソート");
        _autoSortButton1.Content = autoSortLabel;
        _autoSortButton2.Content = autoSortLabel;
        _nameLabel.Text = Localization.FieldName(language);
        _authorLabel.Text = Localization.FieldAuthor(language);
        _pathLabel.Text = Localization.FieldPath(language);
        _packageLabel.Text = Localization.FieldPackageId(language);
        _descriptionLabel.Text = Localization.FieldDescription(language);
        _prerequisitesLabel.Text = UpdateText("Required mods", "前置", "前置", "必須MOD");
        UpdatePrerequisitesDetails(_detailMod);
        var searchPlaceholder = Localization.SearchMods(language);
        _inactiveSearchBox.PlaceholderText = searchPlaceholder;
        _activeSearchBox1.PlaceholderText = searchPlaceholder;
        _activeSearchBox2.PlaceholderText = searchPlaceholder;

        var searchFields = new[]
        {
            Localization.SearchByName(language),
            Localization.SearchByAuthor(language),
            Localization.SearchByPath(language),
            Localization.SearchByPackageId(language),
            Localization.SearchByGameVersion(language)
        };
        _updatingSearch = true;
        var field1 = _inactiveSearchField.SelectedIndex;
        var field2 = _activeSearchField1.SelectedIndex;
        var field3 = _activeSearchField2.SelectedIndex;
        _inactiveSearchField.ItemsSource = searchFields;
        _activeSearchField1.ItemsSource = searchFields;
        _activeSearchField2.ItemsSource = searchFields;
        _inactiveSearchField.SelectedIndex = field1 >= 0 ? field1 : 0;
        _activeSearchField1.SelectedIndex = field2 >= 0 ? field2 : 0;
        _activeSearchField2.SelectedIndex = field3 >= 0 ? field3 : 0;
        _updatingSearch = false;
        _inactiveSearch.FieldIndex = _inactiveSearchField.SelectedIndex;
        _activeSearch1.FieldIndex = _activeSearchField1.SelectedIndex;
        _activeSearch2.FieldIndex = _activeSearchField2.SelectedIndex;

        UpdateSourceButton(_inactiveSourceButton, _inactiveSearch, language);
        UpdateSourceButton(_activeSourceButton1, _activeSearch1, language);
        UpdateSourceButton(_activeSourceButton2, _activeSearch2, language);
        UpdateViewModeButton(_inactiveViewModeButton, _inactiveSearch, language);
        UpdateViewModeButton(_activeViewModeButton1, _activeSearch1, language);
        UpdateViewModeButton(_activeViewModeButton2, _activeSearch2, language);
        UpdateSortButton(language);

        UpdateHeaders();
        UpdateLaunchButton();
        UpdateSaveState();
    }

    private void ApplyLanguage(string language)
    {
        _config.Language = language;
        _config.Save();
        ApplyLocalization();
        if (_instances.Count > 0)
        {
            ReloadInstances(null, -1);
        }
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e)
    {
        UndoLastChange();
    }

    private void OnRedoClick(object? sender, RoutedEventArgs e)
    {
        RedoLastChange();
    }

    // True when the press landed on a list's scrollbar (track or thumb).
    private static bool IsScrollBarSource(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ScrollBar) return true;
            if (visual is ListBox) return false;
        }

        return false;
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed && (_paintMode || _noteBatchMode))
        {
            if (_paintMode) SetPaintMode(false);
            if (_noteBatchMode) SetNoteBatchMode(false);
            e.Handled = true;
            return;
        }

        if (props.IsLeftButtonPressed)
        {
            var list = FindModListAt(e.Source);
            _pressedSnapshotList = list;
            _pressedSnapshotMods = list is null
                ? new List<ModInfo>()
                : GetSelectedMods(list);
        }

        if (IsWithinSearchBox(e.Source))
        {
            return;
        }

        var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
        if (focusManager is null)
        {
            return;
        }

        if (!IsWithinSearchBox(focusManager.GetFocusedElement()))
        {
            return;
        }

        focusManager.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);
    }

    private void OnScrollBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {        if (e.Source is not Visual source ||
            !e.GetCurrentPoint(source).Properties.IsLeftButtonPressed)
        {
            return;
        }

        ScrollBar? scrollBar = null;
        for (var visual = source; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is Thumb)
            {
                return;
            }

            if (visual is ScrollBar bar)
            {
                scrollBar = bar;
                break;
            }
        }

        if (scrollBar is null || scrollBar.Orientation != Avalonia.Layout.Orientation.Vertical)
        {
            return;
        }

        var thumb = scrollBar.GetVisualDescendants().OfType<Thumb>().FirstOrDefault();
        if (thumb is null)
        {
            return;
        }

        var thumbOrigin = thumb.TranslatePoint(new Point(0, 0), scrollBar);
        if (thumbOrigin is null)
        {
            return;
        }

        var thumbTop = thumbOrigin.Value.Y;
        var thumbBottom = thumbTop + thumb.Bounds.Height;
        var point = e.GetPosition(scrollBar);
        if (point.Y >= thumbTop && point.Y <= thumbBottom)
        {
            return;
        }

        var track = scrollBar.GetVisualDescendants().OfType<Track>().FirstOrDefault();
        if (track is null)
        {
            return;
        }

        var thumbHeight = thumb.Bounds.Height;
        var travel = track.Bounds.Height - thumbHeight;
        if (travel <= 0)
        {
            return;
        }

        var trackPoint = e.GetPosition(track);
        var targetTop = Math.Clamp(trackPoint.Y - thumbHeight / 2, 0, travel);
        var value = scrollBar.Minimum +
                    targetTop / travel * (scrollBar.Maximum - scrollBar.Minimum);
        scrollBar.Value = value;
        e.Handled = true;
    }

    private bool IsWithinSearchBox(object? source)
    {
        var visual = source as Visual;
        while (visual is not null)
        {
            if (ReferenceEquals(visual, _inactiveSearchBox) ||
                ReferenceEquals(visual, _activeSearchBox1) ||
                ReferenceEquals(visual, _activeSearchBox2))
            {
                return true;
            }

            visual = visual.GetVisualParent();
        }

        return false;
    }
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.Key == Key.Escape && (_paintMode || _noteBatchMode))
        {
            if (_paintMode) SetPaintMode(false);
            if (_noteBatchMode) SetNoteBatchMode(false);
            e.Handled = true;
            return;
        }

        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                      e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (!control && alt &&
            (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Left || e.Key == Key.Right))
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is TextBox || focused is ComboBox)
            {
                return;
            }

            var list = GetCommandList();
            if (list is not null)
            {
                if (e.Key == Key.Up || e.Key == Key.Down)
                {
                    NudgeSelectedMods(list, e.Key == Key.Up ? -1 : 1);
                }
                else
                {
                    MoveSelectedModsHorizontal(list, e.Key == Key.Left ? -1 : 1);
                }

                e.Handled = true;
            }

            return;
        }

        if (!control && !alt && (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Left || e.Key == Key.Right))
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is TextBox || focused is ComboBox)
            {
                return;
            }

            var list = GetCommandList();
            if (list is not null)
            {
                if (e.Key == Key.Up || e.Key == Key.Down)
                {
                    MoveModSelection(
                        list,
                        e.Key == Key.Up ? -1 : 1,
                        e.KeyModifiers.HasFlag(KeyModifiers.Shift)
                    );
                }
                else
                {
                    SwitchPaneAligned(list, e.Key == Key.Left ? -1 : 1);
                }

                e.Handled = true;
            }

            return;
        }

        if (!control && e.Key == Key.Enter)
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is TextBox || focused is ComboBox || focused is Button)
            {
                return;
            }

            var list = GetCommandList();
            if (list is not null)
            {
                MoveModsOnDoubleClick(list);
                e.Handled = true;
            }

            return;
        }

        if (!control)
        {
            return;
        }

        if (e.Key == Key.Z)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                RedoLastChange();
            }
            else
            {
                UndoLastChange();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Y)
        {
            RedoLastChange();
            e.Handled = true;
        }
    }

    private void UpdateUndoButton()
    {
        _undoButton.IsEnabled = _undoHistory.Count > 0;
        _redoButton.IsEnabled = _redoHistory.Count > 0;
    }

    private void ClearUndoHistory()
    {
        _undoHistory.Clear();
        _redoHistory.Clear();
        UpdateUndoButton();
    }

    private void PushUndo(
        List<InstanceSnapshot> snapshots,
        List<string> modIds,
        int sourceColumn,
        int targetColumn
    )
    {
        if (snapshots.Count == 0)
        {
            return;
        }

        _redoHistory.Clear();
        _undoHistory.Add(new UndoEntry(snapshots, modIds, sourceColumn, targetColumn));
        while (_undoHistory.Count > 10)
        {
            _undoHistory.RemoveAt(0);
        }

        UpdateUndoButton();
    }

    private void PushColorUndo(
        IReadOnlyDictionary<string, string?> before,
        IReadOnlyDictionary<string, string?> after,
        IReadOnlyList<string> modIds,
        int column
    )
    {
        if (_packRoot is null || modIds.Count == 0 ||
            !ColorMapsDiffer(before, after))
        {
            return;
        }

        _redoHistory.Clear();
        _undoHistory.Add(new UndoEntry(
            new List<InstanceSnapshot>(),
            modIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            column,
            column,
            new Dictionary<string, string?>(
                before,
                StringComparer.OrdinalIgnoreCase
            ),
            new Dictionary<string, string?>(
                after,
                StringComparer.OrdinalIgnoreCase
            )
        ));
        while (_undoHistory.Count > 10)
        {
            _undoHistory.RemoveAt(0);
        }

        UpdateUndoButton();
    }

    private static bool ColorMapsDiffer(
        IReadOnlyDictionary<string, string?> before,
        IReadOnlyDictionary<string, string?> after
    )
    {
        if (before.Count != after.Count)
        {
            return true;
        }

        foreach (var pair in before)
        {
            if (!after.TryGetValue(pair.Key, out var value) ||
                !string.Equals(pair.Value, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private Dictionary<string, string?> CaptureColorStates(
        IEnumerable<string> packageIds
    )
    {
        var result = new Dictionary<string, string?>(
            StringComparer.OrdinalIgnoreCase
        );
        if (_packRoot is null)
        {
            return result;
        }

        var data = ModColorStore.Load(_packRoot);
        foreach (var packageId in packageIds)
        {
            if (string.IsNullOrWhiteSpace(packageId) ||
                result.ContainsKey(packageId))
            {
                continue;
            }

            result[packageId] = data.ModColors.TryGetValue(packageId, out var color)
                ? color
                : null;
        }

        return result;
    }

    private void UndoLastChange()
    {
        if (_undoHistory.Count == 0 || _packRoot is null)
        {
            return;
        }

        var entry = _undoHistory[^1];
        if (entry.CategoryBefore is not null)
        {
            try
            {
                ModNoteStore.SetCategories(_packRoot, entry.CategoryBefore);
                _undoHistory.RemoveAt(_undoHistory.Count - 1);
                _redoHistory.Add(new UndoEntry(
                    new List<InstanceSnapshot>(),
                    entry.ModIds,
                    entry.SourceColumn,
                    entry.TargetColumn,
                    CategoryBefore: entry.CategoryAfter,
                    CategoryAfter: entry.CategoryBefore
                ));
                while (_redoHistory.Count > 10)
                {
                    _redoHistory.RemoveAt(0);
                }

                UpdateUndoButton();
                ApplyNotesToLists(true);
                ShowToast(UpdateText("Categories restored", "已恢复分类", "已恢復分類", "分類を元に戻しました"));
            }
            catch
            {
                ShowUndoFailed();
            }

            return;
        }

        if (entry.ColorBefore is not null)
        {
            try
            {
                ModColorStore.SetModColors(_packRoot, entry.ColorBefore);
                _undoHistory.RemoveAt(_undoHistory.Count - 1);
                _redoHistory.Add(new UndoEntry(
                    new List<InstanceSnapshot>(),
                    entry.ModIds,
                    entry.SourceColumn,
                    entry.TargetColumn,
                    entry.ColorAfter,
                    entry.ColorBefore
                ));
                while (_redoHistory.Count > 10)
                {
                    _redoHistory.RemoveAt(0);
                }

                UpdateUndoButton();
                RefreshManager(false);
                Dispatcher.UIThread.Post(() =>
                    SelectMovedMods(entry.SourceColumn, entry.ModIds)
                );
            }
            catch
            {
                ShowUndoFailed();
            }

            return;
        }

        if (!entry.AllowMissingMods && entry.ModIds.Any(id =>
                !_modsById.TryGetValue(id, out var mod) ||
                !Directory.Exists(mod.Path)))
        {
            ShowUndoFailed();
            return;
        }

        try
        {
            var redoSnapshots = ModListOperations.Restore(entry.Instances, _instances);

            _undoHistory.RemoveAt(_undoHistory.Count - 1);
            _redoHistory.Add(new UndoEntry(
                redoSnapshots,
                entry.ModIds,
                entry.SourceColumn,
                entry.TargetColumn,
                AllowMissingMods: entry.AllowMissingMods
            ));
            while (_redoHistory.Count > 10)
            {
                _redoHistory.RemoveAt(0);
            }

            UpdateUndoButton();
            ReloadInstances(null, -1);
            Dispatcher.UIThread.Post(() =>
                SelectMovedMods(entry.SourceColumn, entry.ModIds)
            );
        }
        catch
        {
            ShowUndoFailed();
        }
    }

    private void RedoLastChange()
    {
        if (_redoHistory.Count == 0 || _packRoot is null)
        {
            return;
        }

        var entry = _redoHistory[^1];
        if (entry.CategoryBefore is not null)
        {
            try
            {
                ModNoteStore.SetCategories(_packRoot, entry.CategoryBefore);
                _redoHistory.RemoveAt(_redoHistory.Count - 1);
                _undoHistory.Add(new UndoEntry(
                    new List<InstanceSnapshot>(),
                    entry.ModIds,
                    entry.SourceColumn,
                    entry.TargetColumn,
                    CategoryBefore: entry.CategoryAfter,
                    CategoryAfter: entry.CategoryBefore
                ));
                while (_undoHistory.Count > 10)
                {
                    _undoHistory.RemoveAt(0);
                }

                UpdateUndoButton();
                ApplyNotesToLists(true);
                ShowToast(UpdateText("Categories restored", "已恢复分类", "已恢復分類", "分類を元に戻しました"));
            }
            catch
            {
                ShowRedoFailed();
            }

            return;
        }

        if (entry.ColorBefore is not null)
        {
            try
            {
                ModColorStore.SetModColors(_packRoot, entry.ColorBefore);
                _redoHistory.RemoveAt(_redoHistory.Count - 1);
                _undoHistory.Add(new UndoEntry(
                    new List<InstanceSnapshot>(),
                    entry.ModIds,
                    entry.SourceColumn,
                    entry.TargetColumn,
                    entry.ColorAfter,
                    entry.ColorBefore
                ));
                while (_undoHistory.Count > 10)
                {
                    _undoHistory.RemoveAt(0);
                }

                UpdateUndoButton();
                RefreshManager(false);
                Dispatcher.UIThread.Post(() =>
                    SelectMovedMods(entry.TargetColumn, entry.ModIds)
                );
            }
            catch
            {
                ShowRedoFailed();
            }

            return;
        }

        if (!entry.AllowMissingMods && entry.ModIds.Any(id =>
                !_modsById.TryGetValue(id, out var mod) ||
                !Directory.Exists(mod.Path)))
        {
            ShowRedoFailed();
            return;
        }

        try
        {
            var undoSnapshots = ModListOperations.Restore(entry.Instances, _instances);

            _redoHistory.RemoveAt(_redoHistory.Count - 1);
            _undoHistory.Add(new UndoEntry(
                undoSnapshots,
                entry.ModIds,
                entry.SourceColumn,
                entry.TargetColumn,
                AllowMissingMods: entry.AllowMissingMods
            ));
            while (_undoHistory.Count > 10)
            {
                _undoHistory.RemoveAt(0);
            }

            UpdateUndoButton();
            ReloadInstances(null, -1);
            Dispatcher.UIThread.Post(() =>
                SelectMovedMods(entry.TargetColumn, entry.ModIds)
            );
        }
        catch
        {
            ShowRedoFailed();
        }
    }

    private void ShowUndoFailed()
    {
        ShowHistoryFailure(Localization.UndoFailed(_config.Language));
    }

    private void ShowRedoFailed()
    {
        ShowHistoryFailure(Localization.RedoFailed(_config.Language));
    }

    private void ShowToast(string text)
    {
        _undoToastText.Text = text;
        _undoToast.IsVisible = true;
        _undoToastTimer.Stop();
        _undoToastTimer.Start();
    }

    private void ShowHistoryFailure(string text)
    {
        ShowToast(text);
    }


    private sealed record UndoEntry(
        List<InstanceSnapshot> Instances,
        List<string> ModIds,
        int SourceColumn,
        int TargetColumn,
        Dictionary<string, string?>? ColorBefore = null,
        Dictionary<string, string?>? ColorAfter = null,
        bool AllowMissingMods = false,
        Dictionary<string, string?>? CategoryBefore = null,
        Dictionary<string, string?>? CategoryAfter = null
    );
    // A faded summary of the active problem filters, right of the counts.
    private void UpdateFilterSummaries()
    {
        var language = _config.Language;
        SetFilterSummary("InactiveFilterSummary", _inactiveFilter, language);
        SetFilterSummary("ActiveFilterSummary1", _activeFilter1, language);
        SetFilterSummary("ActiveFilterSummary2", _activeFilter2, language);
    }

    private void SetFilterSummary(string name, ProblemFilterState filter, string? language)
    {
        var summary = this.FindControl<TextBlock>(name);
        if (summary is null) return;
        var hide = new List<string>();
        var only = new List<string>();
        void Add(ProblemFilterMode mode, string target)
        {
            if (mode == ProblemFilterMode.Only) only.Add(target);
            else if (mode == ProblemFilterMode.Hide) hide.Add(target);
        }

        Add(filter.Sort, UpdateText("sort errors", "错排", "錯排", "整列エラー"));
        Add(filter.Duplicate, UpdateText("duplicates", "重复", "重複", "重複"));
        Add(filter.Version, UpdateText("old versions", "旧版", "舊版", "旧版"));
        Add(filter.Local, UpdateText("local", "本地", "本機", "ローカル"));

        // Same state collapses into one phrase so the bar never gets cut off.
        var separator = UpdateText(", ", "、", "、", "・");
        var parts = new List<string>();
        if (only.Count > 0)
        {
            var joined = string.Join(separator, only);
            parts.Add(UpdateText($"only {joined}", $"仅显示{joined}", $"僅顯示{joined}", $"{joined}のみ"));
        }

        if (hide.Count > 0)
        {
            var joined = string.Join(separator, hide);
            parts.Add(UpdateText($"hide {joined}", $"隐藏{joined}", $"隱藏{joined}", $"{joined}を非表示"));
        }

        summary.Text = string.Join(UpdateText(", ", "，", "，", "、"), parts);
        summary.IsVisible = parts.Count > 0;
    }

    private void UpdateProblemSummary(
        TextBlock? sortText,
        TextBlock versionText,
        TextBlock duplicateText,
        TextBlock localText,
        IReadOnlyList<ModInfo> mods
    )
    {
        var sortMods = mods.Where(mod => mod.SortError).ToList();
        var versionMods = mods.Where(mod => mod.VersionMismatch).ToList();
        var duplicateMods = mods.Where(mod => mod.IsDuplicate).ToList();
        var language = _config.Language;

        if (sortText is not null)
        {
            sortText.Text = $"S: {sortMods.Count}";
            var applyColumn = ReferenceEquals(sortText, _activeProblemS1) ? 1 : 2;
            SetSortProblemTooltip(
                sortText,
                Localization.ProblemSortTitle(language),
                sortMods,
                applyColumn
            );
        }
        versionText.Text = $"V: {versionMods.Count}";
        duplicateText.Text = $"R: {duplicateMods.Count}";
        var localMods = mods.Where(mod => mod.IsLocal).ToList();
        localText.Text = $"L: {localMods.Count}";
        SetProblemTooltip(
            versionText,
            Localization.ProblemVersionTitle(language),
            versionMods
        );
        SetProblemTooltip(
            duplicateText,
            Localization.ProblemDuplicateTitle(language),
            duplicateMods
        );
        SetProblemTooltip(
            localText,
            Localization.ProblemLocalTitle(language),
            localMods
        );
    }

    private StackPanel CreateProblemTooltipFrame(string title)
    {
        var content = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Vertical
        };
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = TextBrush,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        content.Children.Add(new Border
        {
            Height = 1,
            Background = SecondaryBorderBrush,
            Margin = new Thickness(0, 0, 0, 6)
        });
        return content;
    }

    private void SetSortProblemTooltip(
        TextBlock target,
        string title,
        IReadOnlyList<ModInfo> mods,
        int column
    )
    {
        var content = CreateProblemTooltipFrame(title);
        var orderMods = mods
            .Where(mod => mod.SortOrderAfterNames.Count > 0)
            .ToList();
        var missingMods = mods
            .Where(mod => mod.MissingDependencyNames.Count > 0)
            .ToList();
        var hasSection = false;

        if (column > 0 && mods.Any(mod => mod.SortOrderAfterIds.Count > 0))
        {
            content.Children.Add(new Border
            {
                Height = 1,
                Background = SecondaryBorderBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            var apply = new Button
            {
                Content = Localization.ApplyButton(_config.Language),
                Background = SecondaryBorderBrush,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 3),
                MinHeight = 26,
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
            };
            apply.Click += (_, _) =>
            {
                ApplySortSuggestions(column);
                CloseProblemTooltip();
            };
            content.Children.Add(apply);
        }

        if (orderMods.Count > 0)
        {
            AddSortSection(
                content,
                Localization.SortOrderErrorCategory(_config.Language),
                orderMods,
                mod => Localization.SortAfterTooltip(
                    _config.Language,
                    string.Join(", ", mod.SortOrderAfterNames)
                ),
                first: true
            );
            hasSection = true;
        }

        if (missingMods.Count > 0)
        {
            AddSortSection(
                content,
                Localization.MissingDependencyCategory(_config.Language),
                missingMods,
                mod => Localization.MissingDependencies(
                    _config.Language,
                    string.Join(", ", mod.MissingDependencyNames)
                ),
                first: !hasSection
            );
            hasSection = true;
        }

        var conflicts = mods.Where(mod => mod.IncompatibleNames.Count > 0).ToList();
        if (conflicts.Count > 0)
        {
            AddSortSection(content, OperationText.Choose(_config.Language, "Incompatible mods", "不兼容模组", "不相容模組", "非互換 MOD"),
                conflicts, mod => Localization.IncompatibleMods(_config.Language, string.Join(", ", mod.IncompatibleNames)), !hasSection);
            hasSection = true;
        }
        if (!hasSection)
        {
            var names = GetProblemModNames(mods);
            content.Children.Add(new SelectableTextBlock
            {
                Text = names.Count == 0 ? "0" : string.Join(Environment.NewLine, names)
            });
        }

        SetSortProblemTooltipContent(target, content);
    }

    private void AddSortSection(
        StackPanel content,
        string title,
        IReadOnlyList<ModInfo> mods,
        Func<ModInfo, string> detail,
        bool first
    )
    {
        if (!first)
        {
            content.Children.Add(new Border
            {
                Height = 1,
                Background = SecondaryBorderBrush,
                Margin = new Thickness(0, 8, 0, 6)
            });
        }

        content.Children.Add(new TextBlock
        {
            Text = $"{title} ({mods.Count})",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = TextBrush,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 0, 0, 2)
        });

        foreach (var mod in mods)
        {
            var name = string.IsNullOrWhiteSpace(mod.Name)
                ? mod.PackageId
                : mod.Name;
            content.Children.Add(new SelectableTextBlock
            {
                Text = "• " + name,
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Foreground = TextBrush,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
            content.Children.Add(new SelectableTextBlock
            {
                Text = detail(mod),
                FontSize = 14,
                Foreground = TextBrush,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(14, 0, 0, 0)
            });
        }
    }

    private static List<string> GetProblemModNames(IReadOnlyList<ModInfo> mods)
    {
        return mods
            .Select(mod => string.IsNullOrWhiteSpace(mod.Name)
                ? mod.PackageId
                : mod.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
    }

    private void SetProblemTooltip(
        TextBlock target,
        string title,
        IReadOnlyList<ModInfo> mods
    )
    {
        var names = GetProblemModNames(mods);
        var content = CreateProblemTooltipFrame(title);
        if (names.Count == 0)
        {
            content.Children.Add(new SelectableTextBlock { Text = "0" });
            SetProblemTooltipContent(target, content);
            return;
        }

        const double lineHeight = 18;
        var halfHeight = Math.Max(
            180,
            (Bounds.Height > 0 ? Bounds.Height : 600) * 0.5
        );
        var maxRows = Math.Max(1, (int)(halfHeight / lineHeight));
        var columnCount = (int)Math.Ceiling((double)names.Count / maxRows);
        var rows = (int)Math.Ceiling((double)names.Count / columnCount);
        var panel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal
        };

        for (var column = 0; column < columnCount; column++)
        {
            if (column > 0)
            {
                panel.Children.Add(new Border
                {
                    Width = 1,
                    Height = rows * lineHeight,
                    Background = SecondaryBorderBrush,
                    Margin = new Thickness(10, 0)
                });
            }

            panel.Children.Add(new SelectableTextBlock
            {
                Text = string.Join(
                    Environment.NewLine,
                    names.Skip(column * rows).Take(rows)
                ),
                FontSize = 14,
                LineHeight = lineHeight,
                TextWrapping = TextWrapping.NoWrap
            });
        }

        content.Children.Add(panel);
        SetProblemTooltipContent(target, content);
    }

    private void AttachProblemTooltipHover(Control target, Control content)
    {
        content.PointerEntered += (_, _) => CancelProblemTooltipClose();
        content.PointerExited += (_, e) =>
        {
            if (ReferenceEquals(_problemTooltipTarget, target))
            {
                _problemTooltipPointer = e.Pointer;
                StartProblemTooltipCloseTimer();
            }
        };
        // A finished text selection releases the capture; re-check then.
        content.PointerCaptureLost += (_, _) =>
        {
            if (ReferenceEquals(_problemTooltipTarget, target))
            {
                StartProblemTooltipCloseTimer();
            }
        };
    }

    private void SetProblemTooltipContent(Control target, StackPanel content)
    {
        var popupContent = new Border
        {
            Background = ThemeService.BackgroundBrush,
            BorderBrush = SecondaryBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            MaxWidth = 1400,
            Child = content
        };
        Avalonia.Controls.Documents.TextElement.SetForeground(popupContent, TextBrush);
        AttachProblemTooltipHover(target, popupContent);
        SetProblemTooltipTag(target, popupContent);
    }

    private void SetSortProblemTooltipContent(TextBlock target, StackPanel content)
    {
        var popupContent = new Border
        {
            Background = ThemeService.BackgroundBrush,
            BorderBrush = SecondaryBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer
            {
                Content = content,
                MaxHeight = 520
            }
        };
        AttachProblemTooltipHover(target, popupContent);
        SetProblemTooltipTag(target, popupContent);
    }

    // The hover events sit on the highlighted Border wrapping the label, so the tag
    // has to be readable from either one.
    private static void SetProblemTooltipTag(Control target, Control content)
    {
        target.Tag = content;
        if (target.Parent is Control parent)
        {
            parent.Tag = content;
        }
    }

    private void OnProblemLabelPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Control target)
        {
            return;
        }

        ScheduleProblemTooltip(target, () =>
        {
            if (target.Tag is not Control tip)
            {
                CloseProblemTooltip();
                return;
            }

            _modBadgePopup.Child = tip;
            _modBadgePopup.PlacementTarget = target;
            _modBadgePopup.IsOpen = true;
        });
    }

    private void OnModBadgePointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Control target ||
            target.DataContext is not ModInfo mod ||
            string.IsNullOrWhiteSpace(mod.BadgeTooltip))
        {
            return;
        }

        ScheduleProblemTooltip(target, () =>
        {
            if (string.IsNullOrWhiteSpace(mod.BadgeTooltip))
            {
                CloseProblemTooltip();
                return;
            }

            var content = CreateModBadgeTooltip(mod);
            AttachProblemTooltipHover(target, content);
            _modBadgePopup.Child = content;
            _modBadgePopup.PlacementTarget = target;
            _modBadgePopup.IsOpen = true;
        });
    }

    private void ScheduleProblemTooltip(Control target, Action show)
    {
        CancelProblemTooltipClose();
        if (ReferenceEquals(_problemTooltipTarget, target) && _modBadgePopup.IsOpen)
        {
            return;
        }

        CloseProblemTooltip();
        _problemTooltipTarget = target;
        var dataContext = target.DataContext;
        _problemTooltipShowTimer = DispatcherTimer.RunOnce(() =>
        {
            _problemTooltipShowTimer = null;
            if (_windowClosed || _customDragActive || _painting ||
                !target.IsPointerOver || !target.IsEffectivelyVisible ||
                !ReferenceEquals(target.DataContext, dataContext))
            {
                CloseProblemTooltip();
                return;
            }

            show();
        }, TimeSpan.FromMilliseconds(200));
    }

    private void OnModBadgePointerExited(object? sender, PointerEventArgs e)
    {
        if (ReferenceEquals(sender, _problemTooltipTarget))
        {
            StartProblemTooltipCloseTimer();
        }
    }

    private Border CreateModBadgeTooltip(ModInfo mod)
    {
        var content = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Vertical,
            Spacing = 6
        };
        var body = new SelectableTextBlock
        {
            Text = mod.BadgeTooltip,
            FontSize = 14,
            Foreground = TextBrush,
            TextWrapping = TextWrapping.Wrap,
            Focusable = true,
            SelectionBrush = ThemeService.SelectedBrush,
            SelectionForegroundBrush = ThemeService.PrimaryTextBrush
        };
        body.PointerPressed += (_, _) => body.Focus();
        body.KeyDown += (_, keyEvent) =>
        {
            if (keyEvent.Key == Key.C &&
                (keyEvent.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                 keyEvent.KeyModifiers.HasFlag(KeyModifiers.Meta)))
            {
                body.Copy();
                keyEvent.Handled = true;
            }
        };

        var copyMenu = new ContextMenu();
        var copyItem = new MenuItem
        {
            Header = Localization.CopyButton(_config.Language)
        };
        copyItem.Click += (_, _) => body.Copy();
        copyMenu.Items.Add(copyItem);
        body.ContextMenu = copyMenu;
        content.Children.Add(body);

        var actions = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8
        };
        if (mod.SortError && mod.SortOrderAfterIds.Count > 0)
        {
            var apply = new Button
            {
                Content = Localization.ApplyButton(_config.Language),
                Background = SecondaryBorderBrush,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 3),
                MinHeight = 26
            };
            apply.Click += (_, _) =>
            {
                ApplySortSuggestion(mod);
                CloseProblemTooltip();
            };
            actions.Children.Add(apply);
        }

        if (actions.Children.Count > 0)
        {
            content.Children.Add(actions);
        }

        return new Border
        {
            Background = ThemeService.BackgroundBrush,
            BorderBrush = SecondaryBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            Child = content
        };
    }

    private void ApplySortSuggestion(ModInfo mod)
    {
        var column = mod.BadgeColumn;
        if (column < 1)
        {
            return;
        }

        var instance = GetInstanceForColumn(column);
        if (instance is null)
        {
            return;
        }

        var indices = mod.SortOrderAfterIds
            .Select(id => instance.ActivePackageIds.FindIndex(
                activeId => string.Equals(
                    activeId,
                    id,
                    StringComparison.OrdinalIgnoreCase
                )
            ))
            .Where(index => index >= 0)
            .ToList();
        if (indices.Count == 0)
        {
            return;
        }

        MoveMods(
            new DragPayload(column, new List<ModInfo> { mod }),
            column,
            indices.Max() + 1
        );
    }

    private void ApplySortSuggestions(int column, HashSet<string>? targetIds = null)
    {
        var instance = GetInstanceForColumn(column);
        if (instance is null || instance.IsDamaged)
        {
            return;
        }

        var active = ApplyOrderFlags(
            ApplySteamCmdFilter(ResolveActive(instance), instance),
            column
        );
        if (targetIds is not null)
        {
            active = active
                .Select(mod => targetIds.Contains(mod.PackageId)
                    ? mod
                    : mod with { SortOrderAfterIds = new List<string>() })
                .ToList();
        }

        var order = ModListOperations.ApplySortSuggestions(
            instance.ActivePackageIds,
            active
        );
        if (ActiveIdsEqual(instance.ActivePackageIds, order))
        {
            return;
        }

        var ids = active
            .Where(mod => mod.SortOrderAfterIds.Count > 0)
            .Select(mod => mod.PackageId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var snapshots = new List<InstanceSnapshot>
        {
            new(instance.FolderName, instance.ActivePackageIds.ToList())
        };
        try
        {
            InstanceStore.StageActiveMods(instance, order);
            PushUndo(snapshots, ids, column, column);
            RefreshManager(false);
            Dispatcher.UIThread.Post(() => SelectMovedMods(column, ids));
        }
        catch (Exception exception)
        {
            AppLog.Error("apply sort suggestions", exception);
        }
    }

    private void OnProblemLabelPointerExited(object? sender, PointerEventArgs e)
    {
        if (ReferenceEquals(sender, _problemTooltipTarget))
        {
            StartProblemTooltipCloseTimer();
        }
    }

    private void StartProblemTooltipCloseTimer()
    {
        _problemTooltipShowTimer?.Dispose();
        _problemTooltipShowTimer = null;
        CancelProblemTooltipClose();
        if (ProblemTooltipStillInUse())
        {
            return;
        }

        _problemTooltipCloseTimer = DispatcherTimer.RunOnce(() =>
        {
            _problemTooltipCloseTimer = null;
            if (!ProblemTooltipStillInUse())
            {
                CloseProblemTooltip();
            }
        }, TimeSpan.FromMilliseconds(200));
    }

    private void CancelProblemTooltipClose()
    {
        _problemTooltipCloseTimer?.Dispose();
        _problemTooltipCloseTimer = null;
    }

    // Hovering the popup, hovering its label, selecting text inside it, or an open
    // submenu all mean the tooltip is still in use.
    private bool ProblemTooltipStillInUse() =>
        _modBadgePopup.Child?.IsPointerOver == true ||
        _problemTooltipTarget?.IsPointerOver == true ||
        _modBadgePopup.OpenedPopups.Count > 0 ||
        _problemTooltipPointer?.Captured is Visual captured &&
        captured.GetSelfAndVisualAncestors().Contains(_modBadgePopup.Child);

    private void CloseProblemTooltip()
    {
        _problemTooltipShowTimer?.Dispose();
        _problemTooltipShowTimer = null;
        CancelProblemTooltipClose();
        _modBadgePopup.IsOpen = false;
        _modBadgePopup.Child = null;

        _problemTooltipTarget = null;
        _problemTooltipPointer = null;
    }

    // Popup is its own top level, so its PointerExited can be missed; re-check while
    // the pointer moves over the window instead of polling.
    private void OnProblemTooltipPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_modBadgePopup.IsOpen) return;
        if (ProblemTooltipStillInUse())
        {
            CancelProblemTooltipClose();
        }
        else if (_problemTooltipCloseTimer is null)
        {
            StartProblemTooltipCloseTimer();
        }
    }

    private List<MissingModRow> BuildMissingMods(int instanceIndex)
    {
        var result = new List<MissingModRow>();
        if (instanceIndex < 0 || instanceIndex >= _instances.Count)
        {
            return result;
        }

        var instance = _instances[instanceIndex];
        var mapping = ModFullNameList.Load(instance);
        var history = ModFullNameList.LoadHistory(instance).ToDictionary(
            entry => entry.PackageId,
            StringComparer.OrdinalIgnoreCase
        );
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var activeId in instance.ActivePackageIds)
        {
            var packageId = activeId.Trim();
            if (packageId.Length == 0 ||
                _modsById.ContainsKey(packageId) ||
                !seen.Add(packageId))
            {
                continue;
            }

            mapping.TryGetValue(packageId, out var entry);
            history.TryGetValue(packageId, out var historyEntry);
            var label = entry?.Label;
            if (string.IsNullOrWhiteSpace(label))
            {
                label = historyEntry?.Label;
            }
            if (string.IsNullOrWhiteSpace(label))
            {
                label = packageId;
            }
            var author = entry?.Author;
            if (string.IsNullOrWhiteSpace(author))
            {
                author = historyEntry?.Author;
            }
            if (string.IsNullOrWhiteSpace(author))
            {
                author = "—";
            }
            var link = entry?.Link;
            if (string.IsNullOrWhiteSpace(link))
            {
                link = historyEntry?.Link;
            }
            if (string.IsNullOrWhiteSpace(link))
            {
                link = "—";
            }

            result.Add(new MissingModRow
            {
                Label = label,
                Author = author,
                PackageId = packageId,
                Link = link
            });
        }

        return result;
    }

    private int GetHistoryCount(int instanceIndex)
    {
        if (instanceIndex < 0 || instanceIndex >= _instances.Count)
        {
            return 0;
        }

        return ModFullNameList.LoadHistory(_instances[instanceIndex]).Count;
    }

    private void UpdateMissingButton(Button button, int missingCount, int historyCount)
    {
        button.IsVisible = missingCount > 0 || historyCount > 0;
        if (missingCount > 0)
        {
            button.Content = Localization.MissingModsLabel(
                _config.Language,
                missingCount
            );
            ToolTip.SetTip(button, Localization.MissingModsTooltip(_config.Language));
            return;
        }

        button.Content = Localization.MissingHistoryLabel(
            _config.Language,
            historyCount
        );
        ToolTip.SetTip(button, Localization.MissingHistoryTooltip(_config.Language));
    }

    private async void OnMissing1Click(object? sender, RoutedEventArgs e)
    {
        await ShowMissingModsAsync(0);
    }

    private async void OnMissing2Click(object? sender, RoutedEventArgs e)
    {
        await ShowMissingModsAsync(1);
    }

    private async Task ShowMissingModsAsync(int column)
    {
        var instance = GetSelectedInstance(column);
        var rows = column == 0 ? _missingMods1 : _missingMods2;
        if (instance is null)
        {
            return;
        }

        if (rows.Count == 0)
        {
            if (ModFullNameList.LoadHistory(instance).Count == 0)
            {
                return;
            }

            var historyWindow = new MissingHistoryWindow(instance, _config.Language);
            await historyWindow.ShowDialog(this);
            return;
        }

        var window = new MissingModsWindow(
            instance,
            rows,
            _config.Language
        );
        await window.ShowDialog(this);
    }

    private void UpdateHeaders()
    {
        var language = _config.Language;
        _inactiveHeader.Text = $"{Localization.Inactive(language)} [{_inactiveCount}]";
        _activeHeader1.Text = $"{Localization.Active(language)} [{_active1Count}]";
        _activeHeader2.Text = $"{Localization.Active(language)} [{_active2Count}]";
        UpdatePaneHeaders();
        UpdateProblemFilterVisuals();
    }

    private void UpdateProblemFilterVisuals()
    {
        ApplyProblemFilterVisual(_inactiveProblemV, _inactiveFilter.Version);
        ApplyProblemFilterVisual(_inactiveProblemR, _inactiveFilter.Duplicate);
        ApplyProblemFilterVisual(_inactiveLocalCount, _inactiveFilter.Local);
        ApplyProblemFilterVisual(_activeProblemS1, _activeFilter1.Sort);
        ApplyProblemFilterVisual(_activeProblemV1, _activeFilter1.Version);
        ApplyProblemFilterVisual(_activeProblemR1, _activeFilter1.Duplicate);
        ApplyProblemFilterVisual(_activeLocalCount1, _activeFilter1.Local);
        ApplyProblemFilterVisual(_activeProblemS2, _activeFilter2.Sort);
        ApplyProblemFilterVisual(_activeProblemV2, _activeFilter2.Version);
        ApplyProblemFilterVisual(_activeProblemR2, _activeFilter2.Duplicate);
        ApplyProblemFilterVisual(_activeLocalCount2, _activeFilter2.Local);
    }

    private static void ApplyProblemFilterVisual(TextBlock label, ProblemFilterMode mode)
    {
        label.TextDecorations = ProblemDecoration(mode);
        if (label.Parent is Border pill)
        {
            pill.Background = mode == ProblemFilterMode.Off
                ? Brushes.Transparent
                : ThemeService.SelectedBrush;
        }
    }

    private static TextDecorationCollection? ProblemDecoration(ProblemFilterMode mode)
    {
        return mode switch
        {
            ProblemFilterMode.Hide => StrikethroughDecorations,
            ProblemFilterMode.Only => UnderlineDecorations,
            _ => null
        };
    }

    private static List<ModInfo> ApplyModColors(
        IEnumerable<ModInfo> mods,
        ModColorData data
    )
    {
        var result = new List<ModInfo>();
        foreach (var mod in mods)
        {
            data.ModColors.TryGetValue(mod.PackageId, out var hex);
            var visual = GetColorVisual(hex, data);
            result.Add(mod with
            {
                RowBrush = visual.RowBrush,
                NameEffect = visual.NameEffect,
                ColorLabel = visual.ColorLabel
            });
        }

        return result;
    }

    private static (
        IBrush? RowBrush,
        IEffect? NameEffect,
        string? ColorLabel
    ) GetColorVisual(string? hex, ModColorData data)
    {
        if (string.IsNullOrWhiteSpace(hex) ||
            !Color.TryParse(hex, out var color))
        {
            return (null, null, null);
        }

        var brush = new SolidColorBrush(Color.FromArgb(
            210,
            color.R,
            color.G,
            color.B
        ));
        var luminance = (
            0.299 * color.R +
            0.587 * color.G +
            0.114 * color.B
        ) / 255.0;
        data.ColorLabels.TryGetValue(hex, out var label);
        return (
            brush,
            luminance >= 0.53 ? TextOutlineEffect : null,
            string.IsNullOrWhiteSpace(label) ? null : label
        );
    }

    private static void ApplyColorToInfo(
        ModInfo mod,
        string? hex,
        ModColorData data
    )
    {
        var visual = GetColorVisual(hex, data);
        mod.RowBrush = visual.RowBrush;
        mod.NameEffect = visual.NameEffect;
        mod.ColorLabel = visual.ColorLabel;
    }

    private static List<ModInfo> ApplyProblemFilters(
        IEnumerable<ModInfo> mods,
        ProblemFilterState filter
    )
    {
        if (filter.Sort == ProblemFilterMode.Off &&
            filter.Version == ProblemFilterMode.Off &&
            filter.Duplicate == ProblemFilterMode.Off &&
            filter.Local == ProblemFilterMode.Off)
        {
            return mods as List<ModInfo> ?? mods.ToList();
        }

        return mods
            .Where(mod => PassesProblemFilter(filter.Sort, mod.SortError) &&
                          PassesProblemFilter(filter.Version, mod.VersionMismatch) &&
                          PassesProblemFilter(filter.Duplicate, mod.IsDuplicate) &&
                          PassesProblemFilter(filter.Local, mod.IsLocal))
            .ToList();
    }

    private static bool PassesProblemFilter(ProblemFilterMode mode, bool hasProblem)
    {
        return mode switch
        {
            ProblemFilterMode.Hide => !hasProblem,
            ProblemFilterMode.Only => hasProblem,
            _ => true
        };
    }

    private static ProblemFilterMode CycleProblemFilter(ProblemFilterMode mode)
    {
        return mode switch
        {
            ProblemFilterMode.Off => ProblemFilterMode.Hide,
            ProblemFilterMode.Hide => ProblemFilterMode.Only,
            _ => ProblemFilterMode.Off
        };
    }


    private void OnInactiveProblemVClick(object? sender, PointerPressedEventArgs e)
    {
        _inactiveFilter.Version = CycleProblemFilter(_inactiveFilter.Version);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnInactiveProblemRClick(object? sender, PointerPressedEventArgs e)
    {
        _inactiveFilter.Duplicate = CycleProblemFilter(_inactiveFilter.Duplicate);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnInactiveLocalCountClick(object? sender, PointerPressedEventArgs e)
    {
        _inactiveFilter.Local = CycleProblemFilter(_inactiveFilter.Local);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveProblemS1Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter1.Sort = CycleProblemFilter(_activeFilter1.Sort);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveProblemV1Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter1.Version = CycleProblemFilter(_activeFilter1.Version);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveProblemR1Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter1.Duplicate = CycleProblemFilter(_activeFilter1.Duplicate);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveLocalCount1Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter1.Local = CycleProblemFilter(_activeFilter1.Local);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveProblemS2Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter2.Sort = CycleProblemFilter(_activeFilter2.Sort);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveProblemV2Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter2.Version = CycleProblemFilter(_activeFilter2.Version);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveProblemR2Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter2.Duplicate = CycleProblemFilter(_activeFilter2.Duplicate);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnActiveLocalCount2Click(object? sender, PointerPressedEventArgs e)
    {
        _activeFilter2.Local = CycleProblemFilter(_activeFilter2.Local);
        RefreshManager(false);
        e.Handled = true;
    }

    private void OnDetailsRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (ReferenceEquals(e.TargetObject, _descriptionValue))
        {
            e.Handled = true;
        }
    }

    // Clicking the empty part of the field opens the editor; clicking the text keeps
    // the link behaviour.
    private void OnPathFieldReleased(object? sender, PointerReleasedEventArgs e)
    {
        var hint = Find<TextBlock>("PathHint");
        if (!hint.IsVisible) return;
        if (IsOnPathText(e.GetPosition(hint), hint)) return;
        ShowPathEditor();
    }

    private static bool IsOnPathText(Point position, TextBlock hint)
    {
        var width = hint.TextLayout?.Width ?? 0;
        var left = hint.Padding.Left;
        return position.X >= left && position.X <= left + width;
    }

    // First click turns the path into a link (blue + underline), a second click opens it.
    private void OnPathHintReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control hint) return;
        if (hint is TextBlock block && !IsOnPathText(e.GetPosition(block), block)) return;
        if (!ArmPathLink(hint)) return;
        DisarmPathLink();
        if (Directory.Exists(_config.GamePath))
        {
            InstanceStore.OpenFolder(_config.GamePath);
        }
    }

    private void OnDetailPathReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control target) return;
        if (!ArmPathLink(target)) return;
        DisarmPathLink();
        if (_detailMod is { } mod && Directory.Exists(mod.Path))
        {
            InstanceStore.OpenFolder(mod.Path);
        }
    }

    // Returns true when this click should open the folder (already armed).
    private bool ArmPathLink(Control target)
    {
        if (ReferenceEquals(_pathLink, target)) return true;
        DisarmPathLink();
        _pathLink = target;
        _pathLinkForeground = Avalonia.Controls.Documents.TextElement.GetForeground(target);
        Avalonia.Controls.Documents.TextElement.SetForeground(target, PathLinkBrush);
        if (target is TextBlock block)
        {
            _pathLinkDecorations = block.TextDecorations;
            block.TextDecorations = TextDecorations.Underline;
        }
        else if (target is TextBox box)
        {
            // TextBox has no text decorations; an overlay line under it reads as one.
            _pathLinkThickness = box.BorderThickness;
            _pathLinkBorderBrush = box.BorderBrush;
            if (ReferenceEquals(box, _pathValue))
            {
                _pathUnderline.IsVisible = true;
            }
        }

        return false;
    }

    private void DisarmPathLink()
    {
        if (_pathLink is null) return;
        if (_pathLinkForeground is null)
        {
            _pathLink.ClearValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty);
        }
        else
        {
            Avalonia.Controls.Documents.TextElement.SetForeground(_pathLink, _pathLinkForeground);
        }

        if (_pathLink is TextBlock block)
        {
            block.TextDecorations = _pathLinkDecorations;
        }
        else if (_pathLink is TextBox box)
        {
            box.BorderThickness = _pathLinkThickness;
            box.BorderBrush = _pathLinkBorderBrush;
            if (ReferenceEquals(box, _pathValue))
            {
                _pathUnderline.IsVisible = false;
            }
        }

        _pathLink = null;
        _pathLinkForeground = null;
        _pathLinkDecorations = null;
        _pathLinkBorderBrush = null;
    }

    private void OnWindowPointerReleasedDisarmPathLink(object? sender, PointerReleasedEventArgs e)
    {
        // A click outside the path field leaves the editor.
        if (_pathBox.IsVisible && e.Source is Visual clicked)
        {
            var field = Find<Border>("PathField");
            if (!ReferenceEquals(clicked, field) &&
                !clicked.GetSelfAndVisualAncestors().Contains(field))
            {
                if (!string.IsNullOrWhiteSpace(_pathBox.Text))
                {
                    ValidatePath(save: true);
                }

                ShowPathHint();
            }
        }

        if (_pathLink is null) return;
        if (e.Source is Visual source &&
            (ReferenceEquals(source, _pathLink) ||
             source.GetSelfAndVisualAncestors().Contains(_pathLink)))
        {
            return;
        }

        DisarmPathLink();
    }

    // The path field shows an ellipsized label until it is clicked.
    private void ShowPathEditor()
    {
        var hint = Find<TextBlock>("PathHint");
        hint.IsVisible = false;
        _pathBox.IsVisible = true;
        _pathBox.Focus();
        _pathBox.CaretIndex = _pathBox.Text?.Length ?? 0;
    }

    /// <summary>Registry paths come back with a lowercase drive; show it upper case.</summary>
    private static string UpperDrive(string path) =>
        path.Length >= 2 && path[1] == ':' ? char.ToUpperInvariant(path[0]) + path.Substring(1) : path;

    private void ShowPathHint()
    {
        var hint = Find<TextBlock>("PathHint");
        hint.Text = _pathBox.Text ?? string.Empty;
        if (!_pathBox.IsVisible) return;   // already showing the label
        _pathBox.IsVisible = false;
        hint.IsVisible = true;
    }

    private void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ValidatePath(save: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ShowPathHint();
            e.Handled = true;
        }
    }

    private void OnPathLostFocus(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_pathBox.Text))
        {
            ValidatePath(save: true);
        }

        ShowPathHint();
    }

    private void OnPathTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_pathBox.IsVisible) ShowPathHint();
        if (string.IsNullOrWhiteSpace(_pathBox.Text))
        {
            SetFieldValid(true);
            _lastLoadedGamePath = null;
            _loadVersion++;
            ResetCatalog();
        }
    }

    private async void OnLanguageClick(object? sender, RoutedEventArgs e)
    {
        var languageWindow = new LanguageWindow();
        languageWindow.LanguageSelected += (_, language) =>
        {
            ApplyLanguage(language);
            languageWindow.Close();
        };
        await languageWindow.ShowDialog(this);
    }

    private async void OnAutoDetectGameClick(object? sender, RoutedEventArgs e)
    {
        await AutoDetectGameAsync();
    }

    private async Task AutoDetectGameAsync()
    {
        if (!_autoDetectGameButton.IsEnabled)
        {
            return;
        }

        _autoDetectGameButton.IsEnabled = false;
        try
        {
            var path = await Task.Run(RimWorldLocator.FindGameDirectory);
            if (string.IsNullOrWhiteSpace(path))
            {
                ShowToast(Localization.AutoDetectGameFailed(_config.Language));
                return;
            }

            _pathBox.Text = UpperDrive(path);
            ValidatePath(save: true);
            if (!_loadingMods &&
                _allMods.Count == 0 &&
                _gameInstallation is not null)
            {
                _ = LoadModsAsync(_gameInstallation);
            }
            ShowToast(Localization.AutoDetected(_config.Language));
        }
        catch
        {
            ShowToast(Localization.AutoDetectGameFailed(_config.Language));
        }
        finally
        {
            _autoDetectGameButton.IsEnabled = true;
        }
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                return;
            }

            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false
            });

            if (folders.Count == 0)
            {
                return;
            }

            var path = folders[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            _pathBox.Text = UpperDrive(path);
            ValidatePath(save: true);
        }
        catch
        {
        }
    }

    private void ValidatePath(bool save)
    {
        var result = RimWorldLocator.Detect(_pathBox.Text);
        _gameInstallation = result.IsValid ? result : null;
        SetFieldValid(result.IsValid);
        UpdateLaunchButton();

        if (save)
        {
            _config.GamePath = _pathBox.Text ?? string.Empty;
            _config.Save();
        }

        if (!result.IsValid)
        {
            _lastLoadedGamePath = null;
            _loadVersion++;
            ResetCatalog();
            return;
        }

        if (!string.Equals(_lastLoadedGamePath, result.GamePath, StringComparison.OrdinalIgnoreCase))
        {
            _ = LoadModsAsync(result);
        }
    }

    private async Task LoadModsAsync(RimWorldInstallation game)
    {

        var version = ++_loadVersion;
        _loadingMods = true;
        _lastLoadedGamePath = game.GamePath;
        ResetCatalog();
        ClearUndoHistory();
        _refreshButton.Content = Localization.LoadingMods(_config.Language);
        _refreshButton.IsEnabled = false;

        try
        {
            _packRoot = AppPaths.FindPackRoot();
            var mods = await ModCatalog.LoadAsync(game, _packRoot);
            if (version != _loadVersion)
            {
                return;
            }

            var instances = _packRoot is null
                ? new List<ManagedInstance>()
                : InstanceStore.Discover(_packRoot);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (version != _loadVersion)
                {
                    return;
                }

                _allMods = mods;
                var initialNotes = ModNoteStore.Load(_packRoot);
                foreach (var mod in _allMods)
                {
                    ApplyNote(mod, initialNotes);
                }
                _modsByPackage = mods
                    .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        group => group.Key,
                        group => group.ToList(),
                        StringComparer.OrdinalIgnoreCase
                    );
                _modsById = _modsByPackage.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value[0],
                    StringComparer.OrdinalIgnoreCase
                );
                _instances = BuildInstances(instances);
                _gameVersion = game.Version;
                InitializeInstanceSelectors();
                RefreshManager(true);

            });
        }
        catch (Exception exception)
        {
            AppLog.Error("Load mods and instances: " + game.GamePath, exception);
            if (version == _loadVersion)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (version == _loadVersion)
                    {
                        ResetCatalog();
                        ShowToast(Localization.RefreshFailed(_config.Language));
                    }
                });
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                _loadingMods = false;
                _refreshButton.Content = Localization.Refresh(_config.Language);
                _refreshButton.IsEnabled = true;
            }
        }
    }

    private List<ManagedInstance> BuildInstances(IEnumerable<ManagedInstance> instances)
    {
        var result = new List<ManagedInstance>
        {
            new ManagedInstance
            {
                FolderName = ScratchFolderName,
                DirectoryPath = string.Empty,
                IsScratch = true,
                ActivePackageIds = _scratchActiveIds
            },
            InstanceStore.LoadOfficial(
                _config.OfficialConfigPath,
                Localization.OfficialPath(_config.Language)
            )
        };
        var normalInstances = instances
            .Where(instance => !instance.IsOfficial && !instance.IsScratch)
            .ToList();
        if (_config.ProfileOrder.Count > 0)
        {
            normalInstances = normalInstances
                .OrderBy(instance =>
                {
                    var index = _config.ProfileOrder.FindIndex(folder =>
                        string.Equals(
                            folder,
                            instance.FolderName,
                            StringComparison.OrdinalIgnoreCase
                        ));
                    return index < 0 ? int.MaxValue : index;
                })
                .ToList();
        }

        result.AddRange(normalInstances);
        return result;
    }

    private int FindFirstNormalIndex()
    {
        return _instances.FindIndex(instance =>
            !instance.IsOfficial && !instance.IsScratch);
    }

    private static int FindInstanceFolderIndex(
        IReadOnlyList<string> folders,
        string? folderName
    )
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return -1;
        }

        for (var i = 0; i < folders.Count; i++)
        {
            if (string.Equals(
                folders[i],
                folderName,
                StringComparison.OrdinalIgnoreCase
            ))
            {
                return i;
            }
        }

        return -1;
    }

    private void SetInstanceNames(IReadOnlyList<string> names)
    {
        var items = names.Select(name => new InstanceSelectorItem(name, false))
            .Append(new InstanceSelectorItem("+", true)).ToList();
        UpdateInstanceNames(_instanceNames1, items);
        UpdateInstanceNames(_instanceNames2, items);
    }

    private static void UpdateInstanceNames(
        ObservableCollection<InstanceSelectorItem> target,
        IReadOnlyList<InstanceSelectorItem> names
    )
    {
        if (target.Count == names.Count &&
            target.SequenceEqual(names))
        {
            return;
        }

        if (target.Count == names.Count)
        {
            for (var i = 0; i < names.Count; i++)
            {
                target[i] = names[i];
            }

            return;
        }

        target.Clear();
        foreach (var name in names)
        {
            target.Add(name);
        }
    }

    private void InitializeInstanceSelectors()
    {
        var names = _instances.Select(instance => instance.DisplayName).ToList();
        var folders = _instances
            .Select(instance => instance.FolderName)
            .ToList();
        var firstNormal = FindFirstNormalIndex();
        var index1 = FindInstanceFolderIndex(folders, _config.ProfileFolder1);
        if (index1 < 0 && firstNormal >= 0)
        {
            index1 = firstNormal;
        }
        else if (index1 < 0)
        {
            index1 = FindInstanceFolderIndex(folders, ScratchFolderName);
        }

        var index2 = FindInstanceFolderIndex(folders, _config.ProfileFolder2);
        if (index2 < 0 && firstNormal >= 0)
        {
            index2 = firstNormal + 1 < _instances.Count
                ? firstNormal + 1
                : index1;
        }

        _updatingInstances = true;
        SetInstanceNames(names);
        _instanceCombo1.SelectedIndex = index1;
        _instanceCombo2.SelectedIndex = index2;
        _updatingInstances = false;
        _lastInstanceIndex1 = _instanceCombo1.SelectedIndex;
        _lastInstanceIndex2 = _instanceCombo2.SelectedIndex;
        // Startup restores the selection without going through OnInstanceSelectionChanged.
        _lastEnableColumn = Math.Max(1, _lastEnableColumn);
        ApplyOfficialSortAdjustment();
    }

    private void ResetCatalog()
    {
        _paneScopes.Clear();
        _paneAnchors.Clear();
        _paneRangeEnds.Clear();
        _paneRestoreVersions.Clear();
        _selectionAnchorList = null;
        _selectionAnchorIndex = -1;
        _activeSelectionList = null;
        foreach (var timer in _searchTimers.Values) timer.Stop();
        _searchSources.Clear();
        _allMods = new List<ModInfo>();
        _modsById = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        _modsByPackage = new Dictionary<string, List<ModInfo>>(StringComparer.OrdinalIgnoreCase);
        _instances = new List<ManagedInstance>();
        _updatingInstances = true;
        _instanceNames1.Clear();
        _instanceNames2.Clear();
        _instanceCombo1.SelectedIndex = -1;
        _instanceCombo2.SelectedIndex = -1;
        _updatingInstances = false;
        _lastInstanceIndex1 = -1;
        _lastInstanceIndex2 = -1;
        _refreshing = true;
        _inactiveList.ItemsSource = null;
        _activeList1.ItemsSource = null;
        _activeList2.ItemsSource = null;
        _refreshing = false;
        _inactiveCount = 0;
        _active1Count = 0;
        _active2Count = 0;
        _missingMods1 = new List<MissingModRow>();
        _missingMods2 = new List<MissingModRow>();
        _activeMissing1.IsVisible = false;
        _activeMissing2.IsVisible = false;
        UpdateHeaders();
        ShowDetails(null);
        UpdateLaunchButton();
        UpdateSaveState();
        var empty = new List<ModInfo>();
        UpdateProblemSummary(null, _inactiveProblemV, _inactiveProblemR, _inactiveLocalCount, empty);
        UpdateProblemSummary(_activeProblemS1, _activeProblemV1, _activeProblemR1, _activeLocalCount1, empty);
        UpdateProblemSummary(_activeProblemS2, _activeProblemV2, _activeProblemR2, _activeLocalCount2, empty);
    }

    private readonly Dictionary<ListBox, List<ModInfo>> _searchSources = new();
    private readonly Dictionary<ListBox, DispatcherTimer> _searchTimers = new();

    private void RefreshManager(bool selectFirst)
    {
        ClearListHover();
        UpdateFilterSummaries();
        ScheduleMemoryTrim();
        foreach (var timer in _searchTimers.Values) timer.Stop();
        _searchSources.Clear();
        if (_allMods.Count == 0)
        {
            ResetCatalog();
            return;
        }

        var index1 = GetInstanceIndex(_instanceCombo1, 0);
        var index2 = GetInstanceIndex(_instanceCombo2, 1);
        var instance1 = GetInstanceAt(index1);
        var instance2 = GetInstanceAt(index2);
        var active1 = ApplyOrderFlags(
            ApplySteamCmdFilter(ResolveActive(instance1), instance1),
            1
        );
        var active2 = ApplyOrderFlags(
            ApplySteamCmdFilter(ResolveActive(instance2), instance2),
            2
        );
        _missingMods1 = BuildMissingMods(index1);
        _missingMods2 = BuildMissingMods(index2);

        var language = _config.Language;
        foreach (var mod in _allMods)
        {
            mod.BadgeTooltip = BuildBadgeTooltip(mod, language, _gameVersion);
        }

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetIndex = _lastEnableColumn == 1 ? index1 : index2;
        if (targetIndex >= 0 && targetIndex < _instances.Count)
        {
            foreach (var id in _instances[targetIndex].ActivePackageIds)
            {
                activeIds.Add(id);
            }
        }

        var targetInstance = GetInstanceAt(targetIndex);
        ReconcileInactiveOrder(targetInstance);
        var inactiveSource = DeduplicateModsForInstance(
            ApplySteamCmdFilter(
                _allMods.Where(mod => !activeIds.Contains(mod.PackageId)),
                targetInstance
            ),
            targetInstance
        );
        _searchSources[_inactiveList] = inactiveSource.ToList();
        _searchSources[_activeList1] = active1;
        _searchSources[_activeList2] = active2;
        var inactive = PrepareSearchList(_searchSources[_inactiveList], _inactiveSearch);
        if (!_config.InactiveCategoryMode) inactive = SortInactive(inactive);
        active1 = PrepareSearchList(active1, _activeSearch1);
        active2 = PrepareSearchList(active2, _activeSearch2);
        // Duplicates are per instance: copies another profile owns do not count here.
        inactive = ApplyDuplicateFlags(inactive, DuplicateIdsFor(targetInstance));
        active1 = ApplyDuplicateFlags(active1, DuplicateIdsFor(instance1));
        active2 = ApplyDuplicateFlags(active2, DuplicateIdsFor(instance2));
        // Badge tooltips embed the per-instance badges, so they follow the flags above.
        foreach (var mod in inactive) mod.BadgeTooltip = BuildBadgeTooltip(mod, language, _gameVersion);
        foreach (var mod in active1) mod.BadgeTooltip = BuildBadgeTooltip(mod, language, _gameVersion);
        foreach (var mod in active2) mod.BadgeTooltip = BuildBadgeTooltip(mod, language, _gameVersion);
        var inactiveForSummary = inactive;
        var active1ForSummary = active1;
        var active2ForSummary = active2;
        inactive = ApplyProblemFilters(inactive, _inactiveFilter);
        active1 = ApplyProblemFilters(active1, _activeFilter1);
        active2 = ApplyProblemFilters(active2, _activeFilter2);
        var colorData = ModColorStore.Load(_packRoot);
        inactive = ApplyModNotes(ApplyModColors(inactive, colorData), showCategoryBadge: !_config.InactiveCategoryMode);
        active1 = ApplyModNotes(ApplyModColors(active1, colorData), showCategoryBadge: true);
        active2 = ApplyModNotes(ApplyModColors(active2, colorData), showCategoryBadge: true);
        var inactiveRows = BuildInactiveDisplayRows(inactive);
        var inactiveVisibleMods = inactiveRows.OfType<ModInfo>().ToList();

        _refreshing = true;
        ReplacePaneItems(_inactiveList, inactiveRows, PaneInstanceScope(targetInstance));
        ReplacePaneItems(_activeList1, active1, PaneInstanceScope(instance1));
        ReplacePaneItems(_activeList2, active2, PaneInstanceScope(instance2));
        _refreshing = false;

        _inactiveCount = inactive.Count;
        _active1Count = active1.Count;
        _active2Count = active2.Count;
        UpdateHeaders();
        UpdateLaunchButton();
        UpdateSaveState();
        UpdateProblemSummary(
            null,
            _inactiveProblemV,
            _inactiveProblemR,
            _inactiveLocalCount,
            inactiveForSummary
        );
        UpdateProblemSummary(
            _activeProblemS1,
            _activeProblemV1,
            _activeProblemR1,
            _activeLocalCount1,
            active1ForSummary
        );
        UpdateProblemSummary(
            _activeProblemS2,
            _activeProblemV2,
            _activeProblemR2,
            _activeLocalCount2,
            active2ForSummary
        );
        UpdateMissingButton(
            _activeMissing1,
            _missingMods1.Count,
            _missingMods1.Count > 0 ? 0 : GetHistoryCount(index1)
        );
        UpdateMissingButton(
            _activeMissing2,
            _missingMods2.Count,
            _missingMods2.Count > 0 ? 0 : GetHistoryCount(index2)
        );

        if (!selectFirst)
        {
            return;
        }

        if (GetCommandList()?.SelectedItem is ModInfo retained)
        {
            ShowDetails(retained);
            return;
        }

        var first = inactiveVisibleMods.FirstOrDefault()
            ?? active1.FirstOrDefault()
            ?? active2.FirstOrDefault();
        if (first is null)
        {
            ShowDetails(null);
            return;
        }

        _refreshing = true;
        if (inactiveVisibleMods.Contains(first))
        {
            _inactiveList.SelectedItem = first;
        }
        else if (active1.Contains(first))
        {
            _activeList1.SelectedItem = first;
        }
        else
        {
            _activeList2.SelectedItem = first;
        }
        _refreshing = false;
        var selectedList = inactiveVisibleMods.Contains(first) ? _inactiveList : active1.Contains(first) ? _activeList1 : _activeList2;
        SetPaneInteractionContext(selectedList);
        SetPaneAnchor(selectedList, selectedList.SelectedIndex);
        ShowDetails(first);
    }

    private void SyncSearchClear(TextBox box, string buttonName)
    {
        if (this.FindControl<Button>(buttonName) is { } button)
            button.IsVisible = !string.IsNullOrEmpty(box.Text);
    }

    private void ClearSearchBox(TextBox box)
    {
        box.Text = string.Empty;
        box.Focus();
    }

    private void OnInactiveSearchClearClick(object? sender, RoutedEventArgs e) =>
        ClearSearchBox(_inactiveSearchBox);

    private void OnActiveSearchClear1Click(object? sender, RoutedEventArgs e) =>
        ClearSearchBox(_activeSearchBox1);

    private void OnActiveSearchClear2Click(object? sender, RoutedEventArgs e) =>
        ClearSearchBox(_activeSearchBox2);

    private void OnSearchTextChanged(ModSearchState state, string? text, ListBox list)
    {
        SetPaneInteractionContext(list);
        state.Query = text ?? string.Empty;
        if (_allMods.Count == 0)
        {
            return;
        }

        if (!_searchTimers.TryGetValue(list, out var timer))
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (_, _) => { timer.Stop(); RefreshSearch(list); };
            _searchTimers[list] = timer;
        }
        timer.Stop();
        timer.Start();
    }

    private void OnSearchFieldChanged(
        ModSearchState state,
        ComboBox comboBox,
        ListBox list
    )
    {
        if (_updatingSearch)
        {
            return;
        }

        state.FieldIndex = comboBox.SelectedIndex >= 0 ? comboBox.SelectedIndex : 0;
        if (_allMods.Count > 0)
        {
            RefreshSearch(list);
        }
    }

    private void RefreshSearch(ListBox list)
    {
        if (!list.IsEffectivelyVisible) return;
        var ownsContext = ReferenceEquals(_activeSelectionList, list) || list.IsKeyboardFocusWithin;
        if (ownsContext) SetPaneInteractionContext(list);
        if (_searchTimers.TryGetValue(list, out var timer)) timer.Stop();
        if (!_searchSources.TryGetValue(list, out var source))
        {
            RefreshManager(false);
            return;
        }
        var inactive = ReferenceEquals(list, _inactiveList);
        var firstColumn = ReferenceEquals(list, _activeList1);
        var state = inactive ? _inactiveSearch : firstColumn ? _activeSearch1 : _activeSearch2;
        var filter = inactive ? _inactiveFilter : firstColumn ? _activeFilter1 : _activeFilter2;
        var matches = PrepareSearchList(source, state);
        if (inactive && !_config.InactiveCategoryMode) matches = SortInactive(matches);
        var visible = ApplyModNotes(ApplyModColors(ApplyProblemFilters(matches, filter), ModColorStore.Load(_packRoot)), showCategoryBadge: !inactive || !_config.InactiveCategoryMode);
        var displayRows = inactive ? BuildInactiveDisplayRows(visible) : visible;
        _refreshing = true;
        var selectedId = (list.SelectedItem as ModInfo)?.PackageId;
        var keepSelected = selectedId is not null && displayRows.OfType<ModInfo>()
            .Any(mod => string.Equals(mod.PackageId, selectedId, StringComparison.OrdinalIgnoreCase));
        ReplacePaneItems(list, displayRows, _paneScopes.GetValueOrDefault(list),
            selectFirst: true, restoreScroll: !keepSelected);
        var first = list.SelectedItem as ModInfo;
        if (keepSelected && first is not null)
        {
            // Keep the selected mod pinned to the middle while the query grows/shrinks,
            // so typing or deleting characters never makes the list jump.
            Dispatcher.UIThread.Post(() =>
            {
                list.ScrollIntoView(first);
                Dispatcher.UIThread.Post(() => CenterListOn(list, first), DispatcherPriority.Background);
            }, DispatcherPriority.Background);
        }
        _refreshing = false;
        if (inactive) _inactiveCount = visible.Count;
        else if (firstColumn) _active1Count = visible.Count;
        else _active2Count = visible.Count;
        UpdateHeaders();
        UpdateProblemSummary(
            inactive ? null : firstColumn ? _activeProblemS1 : _activeProblemS2,
            inactive ? _inactiveProblemV : firstColumn ? _activeProblemV1 : _activeProblemV2,
            inactive ? _inactiveProblemR : firstColumn ? _activeProblemR1 : _activeProblemR2,
            inactive ? _inactiveLocalCount : firstColumn ? _activeLocalCount1 : _activeLocalCount2, matches);
        if (ownsContext) ShowDetails(first);
    }

    private void OnInactiveSourceClick(object? sender, RoutedEventArgs e)
    {
        CycleSource(_inactiveSearch, _inactiveSourceButton, _inactiveList);
    }

    private void OnActiveSource1Click(object? sender, RoutedEventArgs e)
    {
        CycleSource(_activeSearch1, _activeSourceButton1, _activeList1);
    }

    private void OnActiveSource2Click(object? sender, RoutedEventArgs e)
    {
        CycleSource(_activeSearch2, _activeSourceButton2, _activeList2);
    }

    private void CycleSource(
        ModSearchState state,
        Button button,
        ListBox list,
        int step = 1
    )
    {
        state.SourceIndex = (state.SourceIndex + step + 3) % 3;
        UpdateSourceButton(button, state, _config.Language);
        if (_allMods.Count > 0)
        {
            RefreshSearch(list);
        }
    }

    private void OnInactiveViewModeClick(object? sender, RoutedEventArgs e)
    {
        ToggleSearchViewMode(
            _inactiveSearch,
            _inactiveViewModeButton,
            _inactiveList
        );
    }

    private void OnActiveViewMode1Click(object? sender, RoutedEventArgs e)
    {
        ToggleSearchViewMode(
            _activeSearch1,
            _activeViewModeButton1,
            _activeList1
        );
    }

    private void OnActiveViewMode2Click(object? sender, RoutedEventArgs e)
    {
        ToggleSearchViewMode(
            _activeSearch2,
            _activeViewModeButton2,
            _activeList2
        );
    }

    private void ToggleSearchViewMode(
        ModSearchState state,
        Button button,
        ListBox list
    )
    {
        state.HideUnmatched = !state.HideUnmatched;
        UpdateViewModeButton(button, state, _config.Language);
        if (_allMods.Count == 0)
        {
            return;
        }

        RefreshSearch(list);
    }

    private void UpdateViewModeButton(
        Button button,
        ModSearchState state,
        string? language
    )
    {
        button.Content = CreateEyeContent(state.HideUnmatched);
        ToolTip.SetTip(
            button,
            state.HideUnmatched
                ? Localization.SearchVisibilityHidden(language)
                : Localization.SearchVisibilityDimmed(language)
        );
    }

    private static Control CreateEyeContent(bool hidden)
    {
        var grid = new Grid
        {
            Width = 16,
            Height = 16
        };
        grid.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(
                "M 1,8 C 3,4 5.5,2 8,2 C 10.5,2 13,4 15,8 " +
                "C 13,12 10.5,14 8,14 C 5.5,14 3,12 1,8 Z"
            ),
            Stroke = TextBrush,
            StrokeThickness = 1,
            Fill = Brushes.Transparent
        });
        grid.Children.Add(new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 4,
            Height = 4,
            Fill = TextBrush,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        });
        if (hidden)
        {
            grid.Children.Add(new Avalonia.Controls.Shapes.Line
            {
                StartPoint = new Point(1, 15),
                EndPoint = new Point(15, 1),
                Stroke = TextBrush,
                StrokeThickness = 1.5
            });
        }

        return grid;
    }
    private void OnInactiveSortClick(object? sender, RoutedEventArgs e)
    {
        if (_config.InactiveCategoryMode) return;
        var language = _config.Language;
        var flyout = new MenuFlyout();
        // Official instances do not persist a manual order, so offer no "unordered" row.
        if (GetSelectedInstance(_lastEnableColumn - 1) is not { IsOfficial: true })
        {
            flyout.Items.Add(CreateUnorderedSortRow(flyout, language));
            flyout.Items.Add(new Separator());
        }
        for (var i = 0; i < 6; i++)
        {
            var field = i;
            flyout.Items.Add(CreateMenuItem((_inactiveSortField == field ? "✓ " : "   ") + SortFieldName(field, language), true, () =>
            {
                _inactiveSortField = field;
                if (field == 5) _inactiveSortAscending = false;
                _officialSortField = -1;   // an explicit pick wins over the restore
                UpdateSortButton(language);
                RefreshInactivePreservingScroll();
            }));
        }
        flyout.Items.Add(new Separator());
        flyout.Items.Add(CreateMenuItem((_inactiveSortAscending ? "✓ " : "   ") + Localization.Ascending(language), true, () =>
        {
            _inactiveSortAscending = true;
            UpdateSortButton(language);
            RefreshInactivePreservingScroll();
        }));
        flyout.Items.Add(CreateMenuItem((!_inactiveSortAscending ? "✓ " : "   ") + Localization.Descending(language), true, () =>
        {
            _inactiveSortAscending = false;
            UpdateSortButton(language);
            RefreshInactivePreservingScroll();
        }));
        flyout.ShowAt(_inactiveSortButton);
    }

    // "✓ Unordered" with the one-shot sort button tucked on its right.
    private MenuItem CreateUnorderedSortRow(MenuFlyout flyout, string? language)
    {
        var label = new TextBlock
        {
            Text = (_inactiveSortField == 6 ? "✓ " : "   ") + SortFieldName(6, language),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var hit = new Border
        {
            Child = label,
            Background = Brushes.Transparent,
            Padding = new Thickness(4, 0, 4, 0),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        hit.PointerPressed += (_, _) =>
        {
            _inactiveSortField = 6;
            UpdateSortButton(language);
            RefreshInactivePreservingScroll();
            flyout.Hide();
        };

        var action = new Button
        {
            Content = UpdateText("Sort", "排序", "排序", "並べ替え"),
            Theme = Application.Current?.FindResource("FlatButton") as Avalonia.Styling.ControlTheme,
            Height = 18,
            MinHeight = 18,
            MinWidth = 0,
            FontSize = 10,
            Padding = new Thickness(5, 0),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            Foreground = ThemeService.PrimaryTextBrush,
            Margin = new Thickness(4, 0, 2, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
        };
        action.Click += (_, _) => ShowInactiveSortFieldMenu(action);

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            MinHeight = 26
        };
        row.Children.Add(hit);
        Grid.SetColumn(action, 1);
        row.Children.Add(action);

        return new MenuItem
        {
            Header = row,
            StaysOpenOnClick = true
        };
    }

    private void ShowInactiveSortFieldMenu(Control anchor)
    {
        if (_config.InactiveCategoryMode) return;
        var language = _config.Language;
        var flyout = new MenuFlyout();
        for (var i = 0; i < 6; i++)
        {
            var field = i;
            flyout.Items.Add(CreateMenuItem(SortFieldName(field, language), true, () =>
            {
                _pendingInactiveSortField = field;
                ShowInactiveSortDirectionMenu();
            }));
        }
        _sortMenuAnchor = anchor;
        flyout.ShowAt(anchor);
    }

    private void ShowInactiveSortDirectionMenu()
    {
        var language = _config.Language;
        var flyout = new MenuFlyout();
        flyout.Items.Add(CreateMenuItem(Localization.Ascending(language), true, () =>
        {
            ApplySortToUnorderedList(_pendingInactiveSortField ?? 0, ascending: true);
            _pendingInactiveSortField = null;
        }));
        flyout.Items.Add(CreateMenuItem(Localization.Descending(language), true, () =>
        {
            ApplySortToUnorderedList(_pendingInactiveSortField ?? 0, ascending: false);
            _pendingInactiveSortField = null;
        }));
        flyout.ShowAt(_sortMenuAnchor ?? _inactiveSortButton);
    }

    private void ApplySortToUnorderedList(int field, bool ascending)
    {
        var instance = GetSelectedInstance(_lastEnableColumn - 1);
        if (instance is null || instance.IsDamaged) return;
        ReconcileInactiveOrder(instance);
        var byId = _allMods.GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var ordered = instance.InactiveModOrder
            .Where(byId.ContainsKey)
            .Select(id => byId[id])
            .Where(mod => !instance.ActivePackageIds.Contains(mod.PackageId, StringComparer.OrdinalIgnoreCase))
            .ToList();
        var sorted = SortInactiveByField(ordered, field, ascending);
        var sortedIds = sorted.Select(mod => mod.PackageId).ToList();
        var inactiveIds = new HashSet<string>(sortedIds, StringComparer.OrdinalIgnoreCase);
        var order = instance.InactiveModOrder.Where(id => !inactiveIds.Contains(id)).Concat(sortedIds).ToList();
        SaveInactiveModOrder(instance, order);
        _inactiveSortField = 6;
        // The order was just written in this direction; show it forwards.
        _inactiveSortAscending = true;
        UpdateSortButton(_config.Language);
        RefreshInactivePreservingScroll();
    }

    private void OnInactiveCategoryModeClick(object? sender, RoutedEventArgs e)
    {
        _config.InactiveCategoryMode = !_config.InactiveCategoryMode;
        _config.Save();
        UpdateInactiveCategoryModeButton();
        if (_allMods.Count > 0)
        {
            RefreshInactivePreservingScroll();
        }
    }

    private void UpdateInactiveCategoryModeButton()
    {
        var active = _config.InactiveCategoryMode;
        _inactiveList.Classes.Set("category-mode", active);
        _inactiveCategoryModeButton.Content = active
            ? UpdateText("Category mode", "分类模式", "分類模式", "分類モード")
            : UpdateText("List mode", "列表模式", "清單模式", "リストモード");
        _inactiveCategoryModeButton.Background = active ? TextBrush : SecondaryBorderBrush;
        _inactiveCategoryModeButton.Foreground = active ? ThemeService.BackgroundBrush : Brushes.White;
        _inactiveCategoryModeButton.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
        _modCategoryButton.IsVisible = active;
        _inactiveCollapseCategoriesButton.IsVisible = active;
        _inactiveSortButton.IsVisible = !active;
    }

    private void ToggleCategoryCollapse(string pathKey)
    {
        if (!_collapsedCategories.Add(pathKey))
        {
            _collapsedCategories.Remove(pathKey);
        }

        _config.CollapsedCategories = _collapsedCategories.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        _config.Save();
        RefreshInactivePreservingScroll();
    }

    private void CollapseOrExpandAllCategories(bool collapse)
    {
        _collapsedCategories.Clear();
        if (collapse)
        {
            foreach (var row in _inactiveList.Items.OfType<CategoryHeaderRow>())
            {
                _collapsedCategories.Add(row.PathKey);
            }
            foreach (var cat in ModNoteStore.Categories(_packRoot))
            {
                _collapsedCategories.Add(cat);
            }
            _collapsedCategories.Add(CategoryTree.UncategorizedKey);
        }

        _config.CollapsedCategories = _collapsedCategories.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        _config.Save();
        RefreshInactivePreservingScroll();
    }

    private void CollapseOrExpandCategorySubtree(CategoryHeaderRow header, bool collapse)
    {
        var root = header.PathKey;
        if (string.IsNullOrEmpty(root)) return;

        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        foreach (var category in ModNoteStore.Categories(_packRoot))
        {
            if (category.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
            {
                affected.Add(category);
            }
        }

        foreach (var path in affected)
        {
            if (collapse) _collapsedCategories.Add(path);
            else _collapsedCategories.Remove(path);
        }

        _config.CollapsedCategories = _collapsedCategories
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _config.Save();
        RefreshInactivePreservingScroll();
    }

    private void OnInactiveCollapseCategoriesClick(object? sender, RoutedEventArgs e)
    {
        var headers = _inactiveList.Items.OfType<CategoryHeaderRow>().ToList();
        if (headers.Count == 0) return;
        CollapseOrExpandAllCategories(headers.Any(row => row.IsExpanded));
    }

    private IReadOnlyList<object> BuildInactiveDisplayRows(List<ModInfo> mods)
    {
        if (!_config.InactiveCategoryMode)
        {
            return mods;
        }

        var notes = ModNoteStore.Load(_packRoot);
        var autoExpand = !string.IsNullOrWhiteSpace(_inactiveSearch.Query);
        var uncategorized = UpdateText("Uncategorized", "未分类", "未分類", "未分類");
        return CategoryTree.BuildRows(mods, _collapsedCategories, autoExpand, uncategorized, notes.CategoryOrder, notes.ModOrder);
    }

    private void UpdateSortButton(string? language)
    {
        _inactiveSortButton.Content =
            $"{SortFieldName(_inactiveSortField, language)} " + (_inactiveSortAscending ? "↑" : "↓");
    }

    private void SaveInactiveModOrder(ManagedInstance instance, List<string> order)
    {
        instance.InactiveModOrder = order;
        if (instance.IsScratch || instance.IsOfficial) return;
        var metadata = instance.Metadata ?? new InstanceMetadata();
        if (metadata.InactiveModOrderInitialized && metadata.InactiveModOrder.SequenceEqual(order, StringComparer.OrdinalIgnoreCase)) return;
        metadata.InactiveModOrder = order;
        metadata.InactiveModOrderInitialized = true;
        InstanceStore.SaveMetadata(instance, metadata);
    }

    private void ReconcileInactiveOrder(ManagedInstance? instance)
    {
        if (instance is null || instance.IsDamaged) return;
        var initialized = instance.IsScratch
            ? instance.InactiveModOrder.Count > 0
            : instance.Metadata?.InactiveModOrderInitialized == true;
        var order = ModListOperations.ReconcileInactiveOrder(instance.InactiveModOrder, _allMods, !initialized);
        SaveInactiveModOrder(instance, order);
    }

    private static string SortFieldName(int field, string? language)
    {
        return field switch
        {
            1 => Localization.SearchByAuthor(language),
            2 => Localization.SearchByPath(language),
            3 => Localization.SearchByPackageId(language),
            4 => Localization.SearchByGameVersion(language),
            5 => Localization.SearchByLastModifiedTime(language),
            6 => OperationText.Choose(language, "Unordered", "无序", "無序", "未整列"),
            _ => Localization.SearchByName(language)
        };
    }

    private List<ModInfo> SortInactive(List<ModInfo> mods)
    {
        if (_inactiveSortField == 6)
        {
            var instance = GetSelectedInstance(_lastEnableColumn - 1);
            if (instance is null) return mods.OrderBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var order = ModListOperations.ReconcileInactiveOrder(instance.InactiveModOrder, _allMods,
                instance.IsScratch ? instance.InactiveModOrder.Count == 0 : instance.Metadata?.InactiveModOrderInitialized != true);
            SaveInactiveModOrder(instance, order);
            return ModListOperations.OrderBySavedPosition(mods, order, !_inactiveSortAscending);
        }
        return SortInactiveByField(mods, _inactiveSortField, _inactiveSortAscending);
    }

    private static List<ModInfo> SortInactiveByField(List<ModInfo> mods, int field, bool ascending)
    {
        if (field == 5)
        {
            var dated = ascending
                ? mods.OrderBy(mod => mod.LastModifiedAt == DateTime.MinValue
                    ? DateTime.MaxValue
                    : mod.LastModifiedAt)
                : mods.OrderByDescending(mod => mod.LastModifiedAt == DateTime.MinValue
                    ? DateTime.MinValue
                    : mod.LastModifiedAt);
            return dated
                .ThenBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        Func<ModInfo, string> selector = field switch
        {
            1 => mod => mod.Author,
            2 => mod => mod.Path,
            3 => mod => mod.PackageId,
            4 => mod => mod.GameVersions,
            _ => mod => mod.Name
        };

        var ordered = ascending
            ? mods.OrderBy(selector, StringComparer.CurrentCultureIgnoreCase)
            : mods.OrderByDescending(selector, StringComparer.CurrentCultureIgnoreCase);
        return ordered
            .ThenBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private void OnSearchFieldWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0)
        {
            return;
        }

        var step = e.Delta.Y > 0 ? -1 : 1;
        if (ReferenceEquals(sender, _inactiveSearchField))
        {
            StepSearchField(_inactiveSearchField, _inactiveSearch, _inactiveList, step);
        }
        else if (ReferenceEquals(sender, _activeSearchField1))
        {
            StepSearchField(_activeSearchField1, _activeSearch1, _activeList1, step);
        }
        else if (ReferenceEquals(sender, _activeSearchField2))
        {
            StepSearchField(_activeSearchField2, _activeSearch2, _activeList2, step);
        }

        e.Handled = true;
    }

    private void StepSearchField(
        ComboBox comboBox,
        ModSearchState state,
        ListBox list,
        int step
    )
    {
        var count = comboBox.ItemCount;
        if (count == 0)
        {
            return;
        }

        _updatingSearch = true;
        comboBox.SelectedIndex =
            (comboBox.SelectedIndex + step + count) % count;
        _updatingSearch = false;
        state.FieldIndex = comboBox.SelectedIndex;
        if (_allMods.Count > 0)
        {
            RefreshSearch(list);
        }
    }

    private void OnSourceWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0)
        {
            return;
        }

        var step = e.Delta.Y > 0 ? -1 : 1;
        if (ReferenceEquals(sender, _inactiveSourceButton))
        {
            CycleSource(_inactiveSearch, _inactiveSourceButton, _inactiveList, step);
        }
        else if (ReferenceEquals(sender, _activeSourceButton1))
        {
            CycleSource(_activeSearch1, _activeSourceButton1, _activeList1, step);
        }
        else if (ReferenceEquals(sender, _activeSourceButton2))
        {
            CycleSource(_activeSearch2, _activeSourceButton2, _activeList2, step);
        }

        e.Handled = true;
    }

    private void AttachInstanceContainers(
        ComboBox combo,
        HashSet<Control> registered
    )
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var container in combo.GetRealizedContainers())
            {
                RegisterInstanceContainer(combo, container, registered);
            }
        }, DispatcherPriority.Loaded);
    }

    private void RegisterInstanceContainer(
        ComboBox combo,
        Control container,
        HashSet<Control> registered
    )
    {
        if (!registered.Add(container))
        {
            return;
        }

        container.AddHandler(
            InputElement.PointerPressedEvent,
            (_, e) => OnInstanceDragPressed(combo, container, e),
            RoutingStrategies.Tunnel,
            true
        );
        // Only a real click on "+" may create an instance; the wheel and the keyboard
        // move the selection too, which used to spawn profiles by accident.
        container.AddHandler(
            InputElement.PointerReleasedEvent,
            (_, e) =>
            {
                if (container.DataContext is InstanceSelectorItem { IsAdd: true } &&
                    e.GetCurrentPoint(container).Properties.PointerUpdateKind ==
                    Avalonia.Input.PointerUpdateKind.LeftButtonReleased)
                {
                    _instanceAddRequested = true;
                }
            },
            RoutingStrategies.Tunnel,
            true
        );
        container.AddHandler(
            InputElement.PointerMovedEvent,
            (_, e) => OnInstanceDragMoved(combo, container, e),
            RoutingStrategies.Tunnel,
            true
        );
        container.AddHandler(
            InputElement.PointerReleasedEvent,
            (_, e) => OnInstanceDragReleased(combo, container, e),
            RoutingStrategies.Tunnel,
            true
        );
    }

    private void OnInstanceDragPressed(
        ComboBox combo,
        Control container,
        PointerPressedEventArgs e
    )
    {
        if (!e.GetCurrentPoint(container).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var index = combo.IndexFromContainer(container);
        if (index < 2 || index >= _instances.Count)
        {
            return;
        }

        ResetInstanceDrag();
        _instanceDragCombo = combo;
        _instanceDragContainer = container;
        _instanceDragIndex = index;
        _instanceDragTopLevel = TopLevel.GetTopLevel(container);
        _instanceDragStart = _instanceDragTopLevel is null
            ? e.GetPosition(container)
            : e.GetPosition(_instanceDragTopLevel);
        _instanceDragActive = true;
        _instanceDragStarted = false;
        e.Pointer.Capture(container);
        e.Handled = true;
    }

    private void OnInstanceDragMoved(
        ComboBox combo,
        Control container,
        PointerEventArgs e
    )
    {
        if (!_instanceDragActive ||
            !ReferenceEquals(combo, _instanceDragCombo) ||
            !ReferenceEquals(container, _instanceDragContainer))
        {
            return;
        }

        var position = _instanceDragTopLevel is null
            ? e.GetPosition(container)
            : e.GetPosition(_instanceDragTopLevel);
        if (!_instanceDragStarted)
        {
            if (Math.Abs(position.X - _instanceDragStart.X) < 4 &&
                Math.Abs(position.Y - _instanceDragStart.Y) < 4)
            {
                return;
            }

            _instanceDragStarted = true;
            container.Opacity = 0.65;
            container.ZIndex = 1000;
        }

        container.RenderTransform = new TranslateTransform(
            position.X - _instanceDragStart.X,
            position.Y - _instanceDragStart.Y
        );
        _instanceDragBoundary = GetInstanceDropBoundary(combo, container, e);
        UpdateInstanceDropIndicator(combo, _instanceDragBoundary);
        e.Handled = true;
    }

    private void UpdateInstanceDropIndicator(ComboBox combo, int boundary)
    {
        ClearInstanceDropIndicator();
        var items = combo.GetRealizedContainers()
            .OfType<ComboBoxItem>()
            .Select(item => new
            {
                Container = item,
                Index = combo.IndexFromContainer(item)
            })
            .Where(item => item.Index >= 2 &&
                           item.Index < combo.ItemCount &&
                           !ReferenceEquals(item.Container, _instanceDragContainer))
            .OrderBy(item => item.Index)
            .ToList();
        if (items.Count == 0)
        {
            return;
        }

        var target = boundary >= combo.ItemCount
            ? items[^1]
            : items.FirstOrDefault(item => item.Index == boundary);
        if (target is null)
        {
            return;
        }

        _instanceDropTarget = target.Container;
        target.Container.BorderBrush = TextBrush;
        target.Container.BorderThickness = boundary >= combo.ItemCount
            ? new Thickness(0, 0, 0, 2)
            : new Thickness(0, 2, 0, 0);
    }

    private void ClearInstanceDropIndicator()
    {
        if (_instanceDropTarget is not null)
        {
            _instanceDropTarget.BorderThickness = default;
            _instanceDropTarget = null;
        }
    }
    private void OnInstanceDragReleased(
        ComboBox combo,
        Control container,
        PointerReleasedEventArgs e
    )
    {
        if (!_instanceDragActive ||
            !ReferenceEquals(combo, _instanceDragCombo) ||
            !ReferenceEquals(container, _instanceDragContainer))
        {
            return;
        }

        var sourceIndex = _instanceDragIndex;
        var started = _instanceDragStarted;
        var boundary = started
            ? _instanceDragBoundary
            : sourceIndex;
        e.Pointer.Capture(null);
        ResetInstanceDrag();
        if (started)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    MoveNormalInstance(sourceIndex, boundary);
                    combo.IsDropDownOpen = true;
                }
                catch
                {
                }
            }, DispatcherPriority.Background);
        }
        else
        {
            combo.SelectedIndex = sourceIndex;
            combo.IsDropDownOpen = false;
        }

        e.Handled = true;
    }

    private int GetInstanceDropBoundary(
        ComboBox combo,
        Control source,
        PointerEventArgs e
    )
    {
        var top = TopLevel.GetTopLevel(source);
        if (top is null)
        {
            return 2;
        }

        var position = e.GetPosition(top);
        var boundary = 2;
        var containers = combo.GetRealizedContainers()
            .OfType<Control>()
            .Select(container => new
            {
                Container = container,
                Index = combo.IndexFromContainer(container),
                Origin = container.TranslatePoint(new Point(0, 0), top)
            })
            .Where(item => item.Index >= 0 &&
                           item.Origin is not null &&
                           !ReferenceEquals(item.Container, _instanceDragContainer))
            .OrderBy(item => item.Index)
            .ToList();
        foreach (var item in containers)
        {
            var origin = item.Origin!.Value;
            var height = item.Container.Bounds.Height;
            if (position.Y < origin.Y)
            {
                return Math.Clamp(item.Index, 2, combo.ItemCount);
            }

            if (position.Y <= origin.Y + height)
            {
                var after = position.Y > origin.Y + height / 2;
                return Math.Clamp(
                    item.Index + (after ? 1 : 0),
                    2,
                    combo.ItemCount
                );
            }

            boundary = Math.Clamp(item.Index + 1, 2, combo.ItemCount);
        }

        return boundary;
    }

    private void MoveNormalInstance(int sourceIndex, int boundary)
    {
        if (sourceIndex < 2 || sourceIndex >= _instances.Count ||
            boundary == sourceIndex || boundary == sourceIndex + 1)
        {
            return;
        }

        var normal = _instances
            .Where(instance => !instance.IsOfficial && !instance.IsScratch)
            .ToList();
        var folder1 = GetSelectedInstanceFolder(0);
        var folder2 = GetSelectedInstanceFolder(1);
        var sourceFolder = _instances[sourceIndex].FolderName;
        var sourceNormal = normal.FindIndex(instance => string.Equals(
            instance.FolderName,
            sourceFolder,
            StringComparison.OrdinalIgnoreCase
        ));
        if (sourceNormal < 0)
        {
            return;
        }

        var insert = boundary - 2;
        if (sourceIndex < boundary)
        {
            insert--;
        }

        var moved = normal[sourceNormal];
        normal.RemoveAt(sourceNormal);
        insert = Math.Clamp(insert, 0, normal.Count);
        normal.Insert(insert, moved);

        var reordered = new List<ManagedInstance>
        {
            _instances[0],
            _instances[1]
        };
        reordered.AddRange(normal);
        _instances = reordered;
        _config.ProfileOrder = normal
            .Select(instance => instance.FolderName)
            .ToList();
        _config.Save();

        var folders = _instances
            .Select(instance => instance.FolderName)
            .ToList();
        var names = _instances
            .Select(instance => instance.DisplayName)
            .ToList();
        var index1 = FindInstanceFolderIndex(folders, folder1);
        var index2 = FindInstanceFolderIndex(folders, folder2);
        _updatingInstances = true;
        SetInstanceNames(names);
        _instanceCombo1.SelectedIndex = index1;
        _instanceCombo2.SelectedIndex = index2;
        _updatingInstances = false;
        _lastInstanceIndex1 = index1;
        _lastInstanceIndex2 = index2;
    }

    private void ResetInstanceDrag()
    {
        if (_instanceDragContainer is not null)
        {
            _instanceDragContainer.Opacity = 1;
            _instanceDragContainer.RenderTransform = null;
            _instanceDragContainer.ZIndex = 0;
        }

        ClearInstanceDropIndicator();
        _instanceDragTopLevel = null;
        _instanceDragCombo = null;
        _instanceDragContainer = null;
        _instanceDragIndex = -1;
        _instanceDragBoundary = 2;
        _instanceDragActive = false;
        _instanceDragStarted = false;
    }

    private void OnInstanceComboWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0 ||
            sender is not ComboBox combo ||
            combo.IsDropDownOpen ||
            combo.ItemCount <= 1 ||
            _customDragActive)
        {
            return;
        }

        var step = e.Delta.Y > 0 ? -1 : 1;
        // The trailing "+" row must not join the wheel cycle: landing on it would
        // create a new profile just by scrolling.
        var source = combo.ItemsSource?.Cast<object>().ToList() ?? new List<object>();
        var count = source.Count;
        if (count > 0 && source[^1] is InstanceSelectorItem { IsAdd: true }) count--;
        if (count <= 0) return;
        var current = combo.SelectedIndex;
        if (current < 0 || current >= count) current = step > 0 ? -1 : 0;
        combo.SelectedIndex = (current + step + count) % count;
        e.Handled = true;
    }

    private void OnSortWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_config.InactiveCategoryMode || e.Delta.Y == 0)
        {
            return;
        }

        var step = e.Delta.Y > 0 ? -1 : 1;
        _inactiveSortField = (_inactiveSortField + step + 7) % 7;
        if (_inactiveSortField == 5) _inactiveSortAscending = false;
        UpdateSortButton(_config.Language);
        RefreshInactivePreservingScroll();
        e.Handled = true;
    }

    private void RefreshInactivePreservingScroll()
    {
        var inactiveOffset = GetListScrollOffset(_inactiveList);
        var activeOffset1 = GetListScrollOffset(_activeList1);
        var activeOffset2 = GetListScrollOffset(_activeList2);
        RefreshManager(false);
        RestoreListScrollOffsets(inactiveOffset, activeOffset1, activeOffset2);
    }

    private void RestoreListScrollOffsets(
        Vector inactiveOffset,
        Vector activeOffset1,
        Vector activeOffset2
    )
    {
        QueuePaneScrollRestore(_inactiveList, inactiveOffset);
        QueuePaneScrollRestore(_activeList1, activeOffset1);
        QueuePaneScrollRestore(_activeList2, activeOffset2);
    }

    private static Vector GetListScrollOffset(ListBox list)
    {
        return list.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault()
            ?.Offset ?? default;
    }

    private static void CenterListOn(ListBox list, object item)
    {
        var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (viewer is null || list.ContainerFromItem(item) is not Control container) return;
        var top = container.TranslatePoint(new Point(0, 0), viewer);
        if (top is null) return;
        var target = viewer.Offset.Y + top.Value.Y + container.Bounds.Height / 2 - viewer.Viewport.Height / 2;
        var maximum = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        viewer.Offset = new Vector(viewer.Offset.X, Math.Clamp(target, 0, maximum));
    }

    private static void SetListScrollOffset(ListBox list, Vector offset)
    {
        var viewer = list.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (viewer is null)
        {
            return;
        }

        var maximum = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        viewer.Offset = new Vector(
            Math.Clamp(offset.X, 0, Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width)),
            Math.Clamp(offset.Y, 0, maximum)
        );
    }

    private void UpdateSourceButton(
        Button button,
        ModSearchState state,
        string? language
    )
    {
        button.Content = state.SourceIndex switch
        {
            1 => Localization.WorkshopMods(language),
            2 => Localization.LocalMods(language),
            _ => Localization.AllSources(language)
        };
    }
    private static string? BuildBadgeTooltip(
        ModInfo mod,
        string? language,
        string? currentVersion
    )
    {
        var parts = new List<string>();
        if (mod.SortError)
        {
            var sortText = string.IsNullOrWhiteSpace(mod.SortAfter)
                ? Localization.BadgeSortError(language)
                : mod.SortAfter;
            parts.Add($"S: {sortText}");
        }
        if (mod.VersionMismatch)
        {
            parts.Add("V: " + Localization.BadgeVersionMismatch(
                language,
                mod.GameVersions,
                currentVersion
            ));
        }
        if (mod.IsDuplicate)
        {
            parts.Add("R: " + Localization.BadgeDuplicate(language));
        }
        if (mod.IsLocal)
        {
            parts.Add("L: " + Localization.BadgeLocal(language));
        }

        return parts.Count > 0 ? string.Join(Environment.NewLine, parts) : null;
    }
    private void RefreshInactiveForTarget()
    {
        var index = _lastEnableColumn == 1
            ? GetInstanceIndex(_instanceCombo1, 0)
            : GetInstanceIndex(_instanceCombo2, 1);
        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (index >= 0 && index < _instances.Count)
        {
            foreach (var id in _instances[index].ActivePackageIds)
            {
                activeIds.Add(id);
            }
        }

        var targetInstance = GetInstanceAt(index);
        ReconcileInactiveOrder(targetInstance);
        var inactiveSource = DeduplicateModsForInstance(
            ApplySteamCmdFilter(
                _allMods.Where(mod => !activeIds.Contains(mod.PackageId)),
                targetInstance
            ),
            targetInstance
        );
        _searchSources[_inactiveList] = inactiveSource.ToList();
        var inactive = PrepareSearchList(_searchSources[_inactiveList], _inactiveSearch);
        if (!_config.InactiveCategoryMode) inactive = SortInactive(inactive);
        var inactiveForSummary = inactive;
        inactive = ApplyProblemFilters(inactive, _inactiveFilter);
        inactive = ApplyModNotes(ApplyModColors(inactive, ModColorStore.Load(_packRoot)), showCategoryBadge: !_config.InactiveCategoryMode);
        var inactiveRows = BuildInactiveDisplayRows(inactive);

        _refreshing = true;
        ReplacePaneItems(_inactiveList, inactiveRows, PaneInstanceScope(targetInstance));
        _refreshing = false;
        _inactiveCount = inactive.Count;
        UpdateHeaders();
        UpdateLaunchButton();
        UpdateSaveState();
        UpdateProblemSummary(
            null,
            _inactiveProblemV,
            _inactiveProblemR,
            _inactiveLocalCount,
            inactiveForSummary
        );
    }
    private int GetInstanceIndex(ComboBox comboBox, int fallback)
    {
        var index = comboBox.SelectedIndex;
        return index >= 0 && index < _instances.Count ? index : -1;
    }

    private List<ModInfo> DeduplicateModsForInstance(
        IEnumerable<ModInfo> mods,
        ManagedInstance? instance
    )
    {
        return mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
                SelectModForInstance(group.Key, instance) ?? group.First()
            )
            .ToList();
    }

    // Duplicates are per instance: only copies that instance can actually use count.
    private HashSet<string> DuplicateIdsFor(ManagedInstance? instance) =>
        ModVisibility.DuplicateIds(_allMods.Where(mod => ModVisibility.IsVisible(mod, instance)));

    private static List<ModInfo> ApplyDuplicateFlags(
        IEnumerable<ModInfo> rows,
        HashSet<string> duplicateIds) =>
        rows.Select(mod =>
        {
            var duplicate = duplicateIds.Contains(mod.PackageId);
            return mod.IsDuplicate == duplicate ? mod : mod with { IsDuplicate = duplicate };
        }).ToList();

    private ManagedInstance? GetInstanceAt(int index)
    {
        return index >= 0 && index < _instances.Count ? _instances[index] : null;
    }

    private static List<ModInfo> ApplySteamCmdFilter(
        IEnumerable<ModInfo> mods,
        ManagedInstance? instance
    )
    {
        return mods.Where(mod => ModVisibility.IsVisible(mod, instance)).ToList();
    }

    private List<ModInfo> UnavailableForInstance(DragPayload payload, ManagedInstance instance)
    {
        var activeIds = instance.IsScratch ? _scratchActiveIds : instance.ActivePackageIds;
        var officialMods = Path.Combine(_config.GamePath ?? string.Empty, "Mods");
        return payload.Mods
            .Where(mod => !CanTargetInstanceUse(mod, instance, activeIds, officialMods))
            .ToList();
    }

    // Local mods stay inside their own profile, unless the target can already use them:
    // it has the same package id in its list, has its own copy, or the folder also lives
    // in the game's Mods directory.
    private bool CanTargetInstanceUse(
        ModInfo mod,
        ManagedInstance instance,
        IReadOnlyList<string> activeIds,
        string officialMods)
    {
        if (_modsByPackage.TryGetValue(mod.PackageId, out var candidates) &&
            candidates.Any(candidate => ModVisibility.IsVisible(candidate, instance)))
        {
            return true;
        }

        if (activeIds.Any(id => string.Equals(id, mod.PackageId, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (mod.Source == ModSource.Local && !string.IsNullOrWhiteSpace(_config.GamePath))
        {
            var folder = Path.GetFileName(mod.Path);
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(Path.Combine(officialMods, folder)))
            {
                return true;
            }
        }

        return false;
    }

    private static string DescribeMods(IReadOnlyList<ModInfo> mods)
    {
        var names = string.Join(", ", mods.Take(3).Select(mod => mod.Name));
        return mods.Count > 3 ? $"{names} +{mods.Count - 3}" : names;
    }

    private string BlockedText(IReadOnlyList<ModInfo> mods) =>
        mods.Any(mod => mod.IsProfileMods)
            ? Localization.DragBlockedLocalMods(_config.Language)
            : Localization.DragBlockedMissing(_config.Language, DescribeMods(mods));

    private List<ModInfo> ResolveActive(ManagedInstance? instance)
    {
        if (instance is null)
        {
            return new List<ModInfo>();
        }

        var active = new List<ModInfo>();
        foreach (var id in instance.ActivePackageIds)
        {
            var mod = SelectModForInstance(id, instance);
            if (mod is not null)
            {
                active.Add(mod);
            }
        }

        return ModListOperations.WithLoadOrder(active, instance.ActivePackageIds);
    }

    private ModInfo? SelectModForInstance(string packageId, ManagedInstance? instance)
    {
        if (!_modsByPackage.TryGetValue(packageId, out var candidates) ||
            candidates.Count == 0)
        {
            return null;
        }

        var official = candidates.FirstOrDefault(mod =>
            mod.Source == ModSource.Official
        );
        if (official is not null)
        {
            return official;
        }

        var workshop = candidates.FirstOrDefault(mod =>
            mod.Source == ModSource.Workshop
        );
        if (workshop is not null)
        {
            return workshop;
        }

        if (instance is null || instance.IsOfficial || instance.IsScratch)
        {
            return candidates.FirstOrDefault(mod => !mod.IsProfileMods) ??
                candidates[0];
        }

        if (instance.IsSteamCmd)
        {
            return candidates.FirstOrDefault(mod =>
                       mod.IsProfileMods &&
                       string.Equals(
                           mod.ProfileFolder,
                           instance.FolderName,
                           StringComparison.OrdinalIgnoreCase
                       )) ??
                   candidates.FirstOrDefault(mod => mod.Source == ModSource.Official) ??
                   candidates[0];
        }

        return candidates.FirstOrDefault(mod =>
                   !mod.IsProfileMods ||
                   string.Equals(
                       mod.ProfileFolder,
                       instance.FolderName,
                       StringComparison.OrdinalIgnoreCase
                   )) ??
               candidates[0];
    }

    private ModInfo? SelectModForExport(string packageId, ManagedInstance? instance)
    {
        if (!_modsByPackage.TryGetValue(packageId, out var candidates) ||
            candidates.Count == 0)
        {
            return null;
        }

        var instanceLocal = candidates.FirstOrDefault(mod =>
            mod.Source == ModSource.Local &&
            mod.IsProfileMods &&
            (instance is null ||
             string.Equals(
                 mod.ProfileFolder,
                 instance.FolderName,
                 StringComparison.OrdinalIgnoreCase
             )));
        if (instanceLocal is not null)
        {
            return instanceLocal;
        }

        var workshop = candidates.FirstOrDefault(mod =>
            mod.Source == ModSource.Workshop
        );
        if (workshop is not null)
        {
            return workshop;
        }

        return candidates.FirstOrDefault(mod =>
            mod.Source == ModSource.Local && !mod.IsProfileMods
        );
    }

    // Unordered needs a saved order; official instances keep none.
    private void ApplyOfficialSortAdjustment()
    {
        if (_inactiveSortButton is null) return;   // called before the pane is built
        var official = GetSelectedInstance(_lastEnableColumn - 1) is { IsOfficial: true };
        if (official)
        {
            if (_inactiveSortField != 6) return;
            _officialSortField = _inactiveSortField;
            _inactiveSortField = 0;
        }
        else if (_officialSortField >= 0)
        {
            _inactiveSortField = _officialSortField;
            _officialSortField = -1;
        }
        else
        {
            return;
        }

        UpdateSortButton(_config.Language);
    }

    private async void OnInstanceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingInstances || sender is not ComboBox comboBox)
        {
            return;
        }

        var column = ReferenceEquals(comboBox, _instanceCombo1) ? 0 : 1;
        var index = comboBox.SelectedIndex;
        if (index == _instances.Count)
        {
            _updatingInstances = true;
            comboBox.SelectedIndex = column == 0 ? _lastInstanceIndex1 : _lastInstanceIndex2;
            _updatingInstances = false;
            var requested = _instanceAddRequested;
            _instanceAddRequested = false;
            if (!requested) return;
            _ = CreateInstanceAsync(column);
            return;
        }
        if (index < 0 || index >= _instances.Count)
        {
            return;
        }

        var instance = _instances[index];
        _lastEnableColumn = column + 1;
        UpdateEnableTargetBorders();

        if (instance.IsOfficial && !HasOfficialConfigPath())
        {
            var previous = column == 0 ? _lastInstanceIndex1 : _lastInstanceIndex2;
            await EnsureOfficialConfigAsync(column, previous);
            return;
        }

        SetLastInstanceIndex(column, index);
        SaveProfileSelection();
        RefreshManager(true);
    }

    private void SaveProfileSelection()
    {
        var folder1 = GetSelectedInstanceFolder(0);
        var folder2 = GetSelectedInstanceFolder(1);
        if (string.Equals(
                _config.ProfileFolder1,
                folder1,
                StringComparison.OrdinalIgnoreCase
            ) &&
            string.Equals(
                _config.ProfileFolder2,
                folder2,
                StringComparison.OrdinalIgnoreCase
            ))
        {
            return;
        }

        _config.ProfileFolder1 = folder1;
        _config.ProfileFolder2 = folder2;
        _config.Save();
    }

    private bool HasOfficialConfigPath()
    {
        return !string.IsNullOrWhiteSpace(_config.OfficialConfigPath) &&
               Directory.Exists(_config.OfficialConfigPath);
    }

    private void SetLastInstanceIndex(int column, int index)
    {
        if (column == 0)
        {
            _lastInstanceIndex1 = index;
        }
        else
        {
            _lastInstanceIndex2 = index;
        }
    }

    private async Task EnsureOfficialConfigAsync(int column, int previousIndex)
    {
        var language = _config.Language;
        var dialog = new ConfigFolderWindow(
            _config.OfficialConfigPath,
            Localization.ConfigFolderTooltip(language),
            Localization.BrowseButton(language),
            Localization.ConfirmButton(language),
            Localization.CancelButton(language),
            Localization.ConfigFolderWatermark(language),
            Localization.AutoDetectButton(language),
            Localization.AutoDetectConfigFailed(language)
        );
        var path = await dialog.ShowDialog<string?>(this);
        var comboBox = column == 0 ? _instanceCombo1 : _instanceCombo2;

        if (string.IsNullOrWhiteSpace(path))
        {
            var fallback = previousIndex;
            if (fallback < 0 ||
                fallback >= _instances.Count ||
                (_instances[fallback].IsOfficial && !HasOfficialConfigPath()))
            {
                fallback = FindFirstNormalIndex();
            }

            _updatingInstances = true;
            comboBox.SelectedIndex = fallback;
            _updatingInstances = false;
            SetLastInstanceIndex(column, fallback);
            RefreshManager(true);
            return;
        }

        _config.OfficialConfigPath = path;
        _config.Save();
        _instances = BuildInstances(_instances.Where(instance => !instance.IsOfficial));
        var officialIndex = _instances.FindIndex(instance => instance.IsOfficial);
        if (officialIndex < 0)
        {
            officialIndex = 0;
        }

        _updatingInstances = true;
        comboBox.SelectedIndex = officialIndex;
        _updatingInstances = false;
        SetLastInstanceIndex(column, officialIndex);
        ClearUndoHistory();
        RefreshManager(true);
    }

    private async Task ChangeOfficialConfigFolderAsync(int column)
    {
        var selected = GetSelectedInstance(column);
        if (selected?.IsOfficial != true)
        {
            return;
        }

        var language = _config.Language;
        var dialog = new ConfigFolderWindow(
            _config.OfficialConfigPath,
            Localization.ConfigFolderTooltip(language),
            Localization.BrowseButton(language),
            Localization.ConfirmButton(language),
            Localization.CancelButton(language),
            Localization.ConfigFolderWatermark(language),
            Localization.AutoDetectButton(language),
            Localization.AutoDetectConfigFailed(language)
        );
        var path = await dialog.ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        _config.OfficialConfigPath = path;
        _config.Save();
        _instances = BuildInstances(_instances.Where(instance => !instance.IsOfficial));
        ClearUndoHistory();
        RefreshManager(true);
    }

    private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || sender is not ListBox list)
        {
            return;
        }

        SetPaneInteractionContext(list);
        var mod = list.SelectedItems!.OfType<ModInfo>().LastOrDefault();
        if (mod is not null)
        {
            ShowDetails(mod);
        }
    }

    private ListBox[] GetModLists()
    {
        return new[] { _inactiveList, _activeList1, _activeList2 };
    }

    private ListBox? GetModListForColumn(int column)
    {
        return column switch
        {
            0 => _inactiveList,
            1 => _activeList1,
            2 => _activeList2,
            _ => null
        };
    }

    private ListBox? FindModListAt(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ListBox list &&
                (ReferenceEquals(list, _inactiveList) ||
                 ReferenceEquals(list, _activeList1) ||
                 ReferenceEquals(list, _activeList2)))
            {
                return list;
            }
        }

        return null;
    }

    private void SelectMovedMods(int targetColumn, IReadOnlyCollection<string> selectedIds, Vector? preserveOffset = null)
    {
        var list = GetModListForColumn(targetColumn);
        if (list is null || !list.IsEffectivelyVisible)
        {
            return;
        }

        if (preserveOffset is null)
        {
            InvalidatePaneScrollRestore(list);
        }

        var selectedSet = new HashSet<string>(selectedIds, StringComparer.OrdinalIgnoreCase);
        var movedIndices = new List<int>();
        var movedMods = new List<ModInfo>();
        for (var i = 0; i < list.ItemCount; i++)
        {
            if (list.Items[i] is ModInfo m && selectedSet.Contains(m.PackageId))
            {
                movedIndices.Add(i);
                movedMods.Add(m);
            }
        }
        if (movedMods.Count == 0)
        {
            return;
        }

        SetPaneInteractionContext(list);

        var autoScroll = list.AutoScrollToSelectedItem;
        if (preserveOffset is not null)
        {
            list.AutoScrollToSelectedItem = false;
        }

        _refreshing = true;
        list.SelectedItems!.Clear();

        var selection = list.Selection;
        selection.BeginBatchUpdate();
        try
        {
            foreach (var index in movedIndices)
            {
                selection.Select(index);
            }
        }
        finally
        {
            selection.EndBatchUpdate();
            if (preserveOffset is { } saved)
            {
                list.AutoScrollToSelectedItem = autoScroll;
                SetListScrollOffset(list, saved);
            }
        }

        SetPaneAnchor(list, movedIndices[0]);
        _lastPressList = list;
        _refreshing = false;
        list.Focus();
        ShowDetails(movedMods[0]);
    }

    private int GetListColumn(ListBox list)
    {
        if (ReferenceEquals(list, _inactiveList))
        {
            return 0;
        }
        if (ReferenceEquals(list, _activeList1))
        {
            return 1;
        }
        return 2;
    }

    private static ListBoxItem? FindListItem(ListBox list, object? source)
    {
        var visual = source as Visual;
        while (visual is not null)
        {
            if (visual is ListBoxItem item &&
                ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), list))
            {
                return item;
            }

            visual = visual.GetVisualParent();
        }

        return null;
    }

    private static List<ModInfo> GetSelectedMods(ListBox list)
    {
        var selected = new HashSet<ModInfo>(list.SelectedItems!.OfType<ModInfo>());
        return list.Items.OfType<ModInfo>().Where(selected.Contains).ToList();
    }

    private void RestorePressedMultiSelection(ListBox list)
    {
        if (!ReferenceEquals(_pressedMultiList, list) || _pressedMultiMods is null)
        {
            return;
        }

        var autoScroll = list.AutoScrollToSelectedItem;
        list.AutoScrollToSelectedItem = false;
        _refreshing = true;
        try
        {
            list.SelectedItems!.Clear();
            foreach (var mod in _pressedMultiMods)
            {
                if (list.Items.Contains(mod))
                {
                    list.SelectedItems!.Add(mod);
                }
            }
        }
        finally
        {
            _refreshing = false;
            list.AutoScrollToSelectedItem = autoScroll;
        }
    }

    private void OnActiveColumnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border border ||
            !e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var column = ReferenceEquals(border, _activeColumn1) ? 1 : 2;
        SetPaneInteractionContext(column == 1 ? _activeList1 : _activeList2);
        if (column == 1 && GetSelectedInstance(0)?.IsScratch == true)
        {
            var officialIndex = _instances.FindIndex(instance =>
                instance.IsOfficial &&
                Directory.Exists(instance.ConfigDirectoryPath));
            if (officialIndex < 0)
            {
                var detected = RimWorldLocator.FindConfigDirectory();
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    _config.OfficialConfigPath = detected;
                    _config.Save();
                    _instances = BuildInstances(_instances.Where(instance =>
                        !instance.IsOfficial && !instance.IsScratch));
                    InitializeInstanceSelectors();
                    officialIndex = _instances.FindIndex(instance =>
                        instance.IsOfficial &&
                        Directory.Exists(instance.ConfigDirectoryPath));
                }
            }

            _lastEnableColumn = column;
            UpdateEnableTargetBorders();
            if (officialIndex >= 0)
            {
                _instanceCombo1.SelectedIndex = officialIndex;
            }
            else
            {
                var scratchIndex = _instances.FindIndex(instance => instance.IsScratch);
                if (scratchIndex >= 0)
                {
                    _instanceCombo1.SelectedIndex = scratchIndex;
                }
            }

            return;
        }

        if (_lastEnableColumn == column)
        {
            return;
        }

        _lastEnableColumn = column;
        UpdateEnableTargetBorders();
        if (_allMods.Count > 0)
        {
            RefreshInactiveForTarget();
        }
    }

    private void UpdateEnableTargetBorders()
    {
        if (!_config.ShowSecondaryPane && _lastEnableColumn == 2) _lastEnableColumn = 1;
        _activeColumn1.BorderBrush = _lastEnableColumn == 1
            ? TextBrush
            : SecondaryBorderBrush;
        _activeColumn2.BorderBrush = _lastEnableColumn == 2
            ? TextBrush
            : SecondaryBorderBrush;
        foreach (var (header, active) in new[]
                 { (_activePaneHeader1, _lastEnableColumn == 1), (_activePaneHeader2, _lastEnableColumn == 2) })
        {
            if (active) header.Classes.Add("enable-target");
            else header.Classes.Remove("enable-target");
        }
        UpdateLaunchButton();
        ApplyOfficialSortAdjustment();
    }

    private void UpdateLaunchButton()
    {
        var instance = GetSelectedInstance(_lastEnableColumn - 1);
        UpdateLaunchTarget(instance);
        if (_launchInProgress)
        {
            _launchTargetText.Text = UpdateText(
                _gameStartedByThisLaunch ? "RimWorld is running..." : "Starting RimWorld...",
                _gameStartedByThisLaunch ? "游戏运行中……" : "正在启动游戏……",
                _gameStartedByThisLaunch ? "遊戲執行中……" : "正在啟動遊戲……",
                _gameStartedByThisLaunch ? "RimWorld 実行中..." : "RimWorld 起動中...");
            _launchButton.IsEnabled = false;
            _terminateGameButton.Content = UpdateText("Terminate", "终止", "終止", "終了");
            _terminateGameButton.IsVisible = true;
            _terminateGameButton.IsEnabled = true;
            return;
        }
        _terminateGameButton.IsVisible = false;
        var executable = _gameInstallation?.ExecutablePath;
        var executableExists = !string.IsNullOrWhiteSpace(executable) &&
            (File.Exists(executable) || Directory.Exists(executable));
        var configExists = instance is not null && !instance.IsDamaged &&
            Directory.Exists(instance.ConfigDirectoryPath);
        _launchButton.IsEnabled = executableExists && configExists;
    }

    private void UpdateSaveState()
    {
        var hasPending = InstanceStore.HasPendingMods;
        var hasMissing = _missingMods1.Count > 0 || (_config.ShowSecondaryPane && _missingMods2.Count > 0);
        _saveButton.IsEnabled = hasPending || hasMissing;
        _saveButton.Content = hasPending
            ? Localization.Save(_config.Language) + " *"
            : Localization.Save(_config.Language);
    }
    private void SaveModFullNameLists()
    {
        if (_allMods.Count == 0)
        {
            return;
        }

        var installedIds = new HashSet<string>(
            _allMods.Select(mod => mod.PackageId),
            StringComparer.OrdinalIgnoreCase
        );
        var savedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var maxColumn = _config.ShowSecondaryPane ? 2 : 1;
        for (var column = 0; column < maxColumn; column++)
        {
            var instance = GetSelectedInstance(column);
            if (instance is null || instance.IsDamaged || string.IsNullOrWhiteSpace(instance.DirectoryPath))
            {
                continue;
            }

            var directory = Path.GetFullPath(instance.DirectoryPath);
            if (!savedDirectories.Add(directory))
            {
                continue;
            }

            var missingIds = instance.ActivePackageIds
                .Where(id => !installedIds.Contains(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            ModFullNameList.Save(instance, _allMods, missingIds);
        }
    }

    private void PruneMissingActiveModsWithUndo()
    {
        if (_modsById.Count == 0)
        {
            return;
        }

        var snapshots = new List<InstanceSnapshot>();
        var prunedIds = new List<string>();
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var primaryColumn = _lastEnableColumn;
        var columns = _config.ShowSecondaryPane ? new[] { 0, 1 } : new[] { 0 };
        foreach (var col in columns)
        {
            var instance = GetSelectedInstance(col);
            if (instance is null || instance.IsDamaged || instance.IsScratch ||
                !seenFolders.Add(instance.FolderName))
            {
                continue;
            }

            var original = instance.ActivePackageIds.ToList();
            var active = original
                .Where(id => _modsById.ContainsKey(id.Trim()))
                .ToList();
            if (ActiveIdsEqual(original, active))
            {
                continue;
            }

            snapshots.Add(new InstanceSnapshot(instance.FolderName, original));
            foreach (var removed in original.Where(id => !_modsById.ContainsKey(id.Trim())))
            {
                prunedIds.Add(removed);
            }

            primaryColumn = col + 1;
            InstanceStore.StageActiveMods(instance, active);
        }

        if (snapshots.Count == 0)
        {
            return;
        }

        _redoHistory.Clear();
        _undoHistory.Add(new UndoEntry(
            snapshots,
            prunedIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            primaryColumn,
            primaryColumn,
            AllowMissingMods: true
        ));
        while (_undoHistory.Count > 10)
        {
            _undoHistory.RemoveAt(0);
        }

        UpdateUndoButton();
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        SaveChanges();
    }

    private bool SaveChanges()
    {
        try
        {
            SaveModFullNameLists();
            PruneMissingActiveModsWithUndo();
            InstanceStore.SavePendingMods();
            RefreshManager(false);
            ShowToast(Localization.Saved(_config.Language));
            return true;
        }
        catch (Exception exception)
        {
            AppLog.Error("Save mod lists", exception);
            ShowToast(Localization.SaveFailed(_config.Language));
            return false;
        }
    }

    private bool _pendingChangesPromptOpen;
    private bool _closeApproved;
    private CancellationTokenSource? _launchCancellation;
    private bool _launchInProgress;
    private bool _gameStartedByThisLaunch;

    private async Task<bool> ResolvePendingChangesAsync()
    {
        if (!InstanceStore.HasPendingMods) return true;
        if (_pendingChangesPromptOpen) return false;
        _pendingChangesPromptOpen = true;
        try
        {
            var choice = await new PendingChangesWindow(_config.Language)
                .ShowDialog<PendingChangesChoice>(this);
            if (choice == PendingChangesChoice.Save) return SaveChanges();
            if (choice != PendingChangesChoice.Discard) return false;
            InstanceStore.DiscardPendingMods();
            return true;
        }
        finally { _pendingChangesPromptOpen = false; }
    }

    private async void OnSyncConfigClick(object? sender, RoutedEventArgs e)
    {
        var column = _lastEnableColumn - 1;
        var instance = GetSelectedInstance(column);
        if (instance?.IsDamaged == true) { ShowToast(instance.LoadError!); return; }
        if (instance is null || instance.IsScratch ||
            string.IsNullOrWhiteSpace(instance.ConfigDirectoryPath))
        {
            ShowToast(Localization.SyncConfigNoInstance(_config.Language));
            return;
        }

        if (GameLaunchService.IsRunning())
        {
            ShowToast(Localization.ModpackGameRunning(_config.Language));
            return;
        }

        if (InstanceStore.HasPendingMods)
        {
            ShowToast(Localization.UnsavedChanges(_config.Language));
            return;
        }

        var metadata = instance.Metadata;
        if (metadata is null ||
            string.IsNullOrWhiteSpace(metadata.ConfigBaseUrl) ||
            metadata.ConfigFiles.Count == 0)
        {
            ShowToast(Localization.SyncConfigNoSource(_config.Language));
            return;
        }

        _syncConfigButton.IsEnabled = false;
        try
        {
            await ModpackService.DownloadConfigToAsync(
                metadata.ConfigBaseUrl,
                metadata.ConfigFiles,
                instance.ConfigDirectoryPath
            );
            if (_gameInstallation is not null)
            {
                await LoadModsAsync(_gameInstallation);
            }

            ReloadInstances(instance.FolderName, column);
            ShowToast(Localization.SyncConfigDone(_config.Language));
        }
        catch (Exception exception)
        {
            ShowToast(Localization.SyncConfigFailed(
                _config.Language,
                exception.Message
            ));
        }
        finally
        {
            _syncConfigButton.IsEnabled = true;
        }
    }

    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (!_refreshButton.IsEnabled)
        {
            return;
        }

        if (!await ResolvePendingChangesAsync()) return;
        ModColorStore.Invalidate();
        ModNoteStore.Invalidate();
        UpdateSaveState();
        var inactiveOffset = GetListScrollOffset(_inactiveList);
        var activeOffset1 = GetListScrollOffset(_activeList1);
        var activeOffset2 = GetListScrollOffset(_activeList2);
        _refreshButton.IsEnabled = false;
        try
        {
            var result = RimWorldLocator.Detect(_pathBox.Text);
            _gameInstallation = result.IsValid ? result : null;
            SetFieldValid(result.IsValid);
            if (!result.IsValid)
            {
                ShowToast(Localization.RefreshFailed(_config.Language));
                return;
            }

            var folder1 = GetSelectedInstanceFolder(0);
            var folder2 = GetSelectedInstanceFolder(1);
            await LoadModsAsync(result);
            if (_instances.Count == 0)
            {
                ShowToast(Localization.RefreshFailed(_config.Language));
                return;
            }

            RestoreInstanceSelection(folder1, folder2);
            RestoreListScrollOffsets(inactiveOffset, activeOffset1, activeOffset2);
            ShowToast(Localization.Refreshed(_config.Language));
        }
        catch (Exception exception)
        {
            AppLog.Error("Refresh mod catalog", exception);
            ShowToast(Localization.RefreshFailed(_config.Language));
        }
        finally
        {
            _refreshButton.IsEnabled = true;
        }
    }

    private void RestoreInstanceSelection(string? folder1, string? folder2)
    {
        var folders = _instances
            .Select(instance => instance.FolderName)
            .ToList();

        var index1 = folder1 is null
            ? -1
            : folders.FindIndex(folder => string.Equals(
                folder,
                folder1,
                StringComparison.OrdinalIgnoreCase
            ));
        if (index1 < 0)
        {
            index1 = _instances.FindIndex(instance =>
                !instance.IsOfficial && !instance.IsScratch);
        }

        var index2 = folder2 is null
            ? -1
            : folders.FindIndex(folder => string.Equals(
                folder,
                folder2,
                StringComparison.OrdinalIgnoreCase
            ));
        if (index2 < 0 && folder2 is not null && index1 >= 0)
        {
            index2 = index1 + 1 < _instances.Count ? index1 + 1 : index1;
        }

        _updatingInstances = true;
        _instanceCombo1.SelectedIndex = index1;
        _instanceCombo2.SelectedIndex = index2;
        _updatingInstances = false;
        _lastInstanceIndex1 = index1;
        _lastInstanceIndex2 = index2;
        RefreshManager(true);
    }
    private void OnLaunchClick(object? sender, RoutedEventArgs e)
    {
        if (_launchInProgress) return;
        var instance = GetSelectedInstance(_lastEnableColumn - 1);
        if (instance?.IsDamaged == true) { ShowToast(instance.LoadError!); return; }
        var executable = _gameInstallation?.ExecutablePath;
        if (instance is null || string.IsNullOrWhiteSpace(executable))
        {
            UpdateLaunchButton();
            return;
        }

        var saveDataFolder = GameLaunchService.GetSaveDataFolder(instance);

        if (string.IsNullOrWhiteSpace(saveDataFolder))
        {
            UpdateLaunchButton();
            return;
        }

        if (InstanceStore.HasPendingMods)
        {
            ShowToast(Localization.UnsavedChanges(_config.Language));
            return;
        }

        if (GameLaunchService.IsRunning())
        {
            ShowToast(Localization.ModpackGameRunning(_config.Language));
            return;
        }

        if (_gameInstallation?.GamePath is { } gamePath)
        {
            try
            {
                ModLinkService.Prepare(gamePath, instance, _packRoot);
            }
            catch (Exception exception)
            {
                AppLog.Error("Prepare game launch: " + gamePath, exception);
                ShowToast(Localization.ModpackLinkPrepareFailed(_config.Language));
                return;
            }
        }

        _launchCancellation?.Cancel();
        _launchCancellation?.Dispose();
        var launchCancellation = new CancellationTokenSource();
        _launchCancellation = launchCancellation;
        _launchInProgress = true;
        _gameStartedByThisLaunch = false;
        UpdateLaunchButton();
        try
        {
            _ = ObserveLaunchAsync(_gameInstallation!, instance, saveDataFolder, launchCancellation);
        }
        catch (Exception exception)
        {
            launchCancellation.Cancel();
            launchCancellation.Dispose();
            _launchCancellation = null;
            _launchInProgress = false;
            UpdateLaunchButton();
            AppLog.Error("Launch game: " + executable, exception);
            ShowHistoryFailure(Localization.LaunchFailed(_config.Language));
        }
    }

    private async Task ObserveLaunchAsync(RimWorldInstallation game, ManagedInstance instance,
        string saveDataFolder, CancellationTokenSource cancellation)
    {
        try
        {
            await GameLaunchService.Start(game, instance, saveDataFolder, cancellation.Token, running =>
            {
                if (running)
                {
                    // RimWorld hogging memory makes our own heap worth trimming once it settled.
                    Dispatcher.UIThread.Post(() =>
                        DispatcherTimer.RunOnce(() =>
                        {
                            _lastMemoryTrim = DateTime.MinValue;
                            TryTrimMemory();
                        }, TimeSpan.FromSeconds(5)));
                }

                Dispatcher.UIThread.Post(() =>
                {
                    if (!ReferenceEquals(_launchCancellation, cancellation)) return;
                    _gameStartedByThisLaunch = running;
                    UpdateLaunchButton();
                });
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            AppLog.Error("Launch game", exception);
            if (!_windowClosed) ShowHistoryFailure(Localization.LaunchFailed(_config.Language));
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_launchCancellation, cancellation)) return;
                _launchCancellation = null;
                _launchInProgress = false;
                _gameStartedByThisLaunch = false;
                cancellation.Dispose();
                if (!_windowClosed) UpdateLaunchButton();
            });
        }
    }

    private void OnTerminateGameClick(object? sender, RoutedEventArgs e)
    {
        _launchCancellation?.Cancel();
        _terminateGameButton.IsEnabled = false;
        _launchTargetText.Text = UpdateText("Terminating RimWorld...", "正在终止游戏……", "正在終止遊戲……", "RimWorld 終了中...");
    }

    private void MoveModSelection(ListBox list, int direction, bool shift)
    {
        InvalidatePaneScrollRestore(list);
        SetPaneInteractionContext(list);
        if (list.ItemCount == 0)
        {
            return;
        }

        var current = GetPaneRangeEnd(list);
        if (current < 0 && ReferenceEquals(_selectionAnchorList, list))
        {
            current = _selectionAnchorIndex;
        }

        _refreshing = true;
        var extend = shift && ReferenceEquals(_selectionAnchorList, list) && _selectionAnchorIndex >= 0;
        var next = PaneSelectionRange.Move(list, direction, extend, _selectionAnchorIndex, current);
        if (next < 0)
        {
            _refreshing = false;
            return;
        }
        var nextItem = list.Items[next]!;
        if (extend) SetPaneRangeEnd(list, next);
        else SetPaneAnchor(list, next);

        _lastPressList = list;
        _refreshing = false;
        list.ScrollIntoView(nextItem);
        list.Focus();
        if (nextItem is ModInfo mod)
        {
            ShowDetails(mod);
        }

    }

    private void OnModListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox list)
        {
            return;
        }

        InvalidatePaneScrollRestore(list);
        SetPaneInteractionContext(list);

        CloseProblemTooltip();
        var point = e.GetCurrentPoint(list);
        // Scrollbar drags need the press; brush modes must not swallow it.
        if (IsScrollBarSource(e.Source))
        {
            return;
        }

        if (_paintMode && point.Properties.IsLeftButtonPressed)
        {
            var paintItem = FindListItem(list, e.Source);
            if (paintItem?.DataContext is ModInfo paintMod)
            {
                BeginPaint(list, paintMod, e);
            }
            e.Handled = true;
            return;
        }

        if (_noteBatchMode && point.Properties.IsLeftButtonPressed)
        {
            var batchItem = FindListItem(list, e.Source);
            if (batchItem?.DataContext is ModInfo batchMod)
            {
                BeginNoteBatch(list, batchMod, e);
            }
            e.Handled = true;
            return;
        }

        if (point.Properties.IsRightButtonPressed)
        {
            var contextItem = FindListItem(list, e.Source);
            if (contextItem?.DataContext is CategoryHeaderRow contextHeader)
            {
                ShowCategoryHeaderContextMenu(list, contextHeader);
                e.Handled = true;
                return;
            }
            if (contextItem?.DataContext is ModInfo contextMod)
            {
                var contextIndex = list.IndexFromContainer(contextItem);
                SelectForContextMenu(list, contextMod, contextIndex);
                ShowModContextMenu(list, contextMod);
                e.Handled = true;
            }
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var item = FindListItem(list, e.Source);
        if (item?.DataContext is CategoryHeaderRow headerRow)
        {
            _pressedCategoryHeader = headerRow;
            _dragSourceList = list;
            _dragStartPoint = e.GetPosition(list);
            e.Pointer.Capture(list);
            e.Handled = true;
            return;
        }

        _pressedCategoryHeader = null;
        if (item is null || item.DataContext is not ModInfo mod)
        {
            return;
        }

        var index = list.IndexFromContainer(item);
        var selectionBefore = GetSelectedMods(list);
        var rangeMatch = ReferenceEquals(_rangeSelectionList, list) &&
            _rangeSelectionMods is not null &&
            _rangeSelectionMods.Any(selected =>
                string.Equals(selected.PackageId, mod.PackageId, StringComparison.OrdinalIgnoreCase));
        if (selectionBefore.Count <= 1 && rangeMatch)
        {
            selectionBefore = _rangeSelectionMods!.ToList();
        }
        else if (selectionBefore.Count <= 1 &&
                 ReferenceEquals(_pressedSnapshotList, list) &&
                 _pressedSnapshotMods.Count > 1)
        {
            selectionBefore = _pressedSnapshotMods.ToList();
        }

        if (!rangeMatch)
        {
            _rangeSelectionList = null;
            _rangeSelectionMods = null;
        }

        var pressedWasMulti = selectionBefore.Count > 1 &&
            selectionBefore.Any(selected =>
                string.Equals(selected.PackageId, mod.PackageId, StringComparison.OrdinalIgnoreCase));
        _pressedMultiList = pressedWasMulti ? list : null;
        _pressedMultiMods = pressedWasMulti ? selectionBefore : null;
        var now = Environment.TickCount64;
        var isDoubleClick = ReferenceEquals(_lastPressList, list) &&
                            ReferenceEquals(_lastPressMod, mod) &&
                            now - _lastPressTicks <= 350 &&
                            !(list.SelectedItems!.Count > 1 &&
                              list.SelectedItems!.Contains(mod));
        _lastPressList = list;
        _lastPressMod = mod;
        _lastPressTicks = now;

        if (isDoubleClick)
        {
            _lastPressList = null;
            _lastPressMod = null;
            _lastPressTicks = 0;
            _pendingCollapseList = null;
            _pendingCollapseMod = null;
            _pendingCollapseIndex = -1;
            SelectForDoubleClick(list, index, mod);
            MoveModsOnDoubleClick(list);
            e.Handled = true;
            return;
        }

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        _pendingCollapseList = null;
        _pendingCollapseMod = null;
        _pendingCollapseIndex = -1;

        _refreshing = true;
        if (shift && ReferenceEquals(_selectionAnchorList, list) && _selectionAnchorIndex >= 0)
        {
            PaneSelectionRange.Select(list, _selectionAnchorIndex, index, additive: ctrl);
            SetPaneRangeEnd(list, index);
            _rangeSelectionList = list;
            _rangeSelectionMods = GetSelectedMods(list);
        }
        else if (ctrl)
        {
            if (list.SelectedItems!.Contains(mod))
            {
                list.SelectedItems!.Remove(mod);
            }
            else
            {
                list.SelectedItems!.Add(mod);
            }

            SetPaneAnchor(list, index);
        }
        else
        {
            var isSelected = pressedWasMulti || list.SelectedItems!.Contains(mod);
            if (isSelected && list.SelectedItems!.Count > 1)
            {
                _pendingCollapseList = list;
                _pendingCollapseMod = mod;
                _pendingCollapseIndex = index;
            }
            else
            {
                list.SelectedItems!.Clear();
                list.SelectedItems!.Add(mod);
            }

            SetPaneAnchor(list, index);
        }

        if (pressedWasMulti && !shift && !ctrl)
        {
            RestorePressedMultiSelection(list);
            Dispatcher.UIThread.Post(() => RestorePressedMultiSelection(list));
        }

        _refreshing = false;
        list.Focus();
        ShowDetails(mod);

        _dragSourceList = list;
        _dragStartPoint = e.GetPosition(list);
        e.Pointer.Capture(list);
        e.Handled = true;
    }

    private void SelectForContextMenu(ListBox list, ModInfo mod, int index)
    {
        SetPaneInteractionContext(list);
        if (list.SelectedItems!.Contains(mod))
        {
            SetPaneAnchor(list, index);
            ShowDetails(mod);
            return;
        }

        _refreshing = true;
        list.SelectedItems!.Clear();
        list.SelectedItems!.Add(mod);
        _refreshing = false;
        SetPaneAnchor(list, index);
        ShowDetails(mod);
    }

    private void ShowModContextMenu(ListBox list, ModInfo mod)
    {
        var language = _config.Language;
        var flyout = new MenuFlyout();
        var steamUrl = GetSteamOpenUrl(mod);
        flyout.Items.Add(CreateMenuItem(
            Localization.OpenInSteam(language),
            steamUrl is not null,
            () => OpenUrl(steamUrl)
        ));
        flyout.Items.Add(CreateMenuItem(
            Localization.OpenInFolder(language),
            Directory.Exists(mod.Path),
            () => InstanceStore.OpenFolder(mod.Path)
        ));
        flyout.Items.Add(new Separator());

        var selectedMods = GetSelectedMods(list);
        if (selectedMods.Count == 0)
        {
            selectedMods.Add(mod);
        }

        var workshopMods = selectedMods
            .Where(selected => selected.Source == ModSource.Workshop)
            .ToList();
        var localMods = selectedMods
            .Where(selected => selected.Source == ModSource.Local)
            .ToList();
        var hasDestructiveItem = false;
        if (workshopMods.Count > 0)
        {
            flyout.Items.Add(CreateMenuItem(
                Localization.UnsubscribeMod(language),
                true,
                () => _ = UnsubscribeWorkshopModsAsync(workshopMods)
            ));
            hasDestructiveItem = true;
        }
        if (localMods.Count > 0)
        {
            flyout.Items.Add(CreateMenuItem(
                Localization.DeleteModFiles(language),
                true,
                () => _ = DeleteLocalModsAsync(localMods)
            ));
            hasDestructiveItem = true;
        }

        if (hasDestructiveItem)
        {
            flyout.Items.Add(new Separator());
        }

        var column = GetListColumn(list);
        flyout.Items.Add(CreateMenuItem(
            UpdateText("Note", "备注", "備註", "メモ"),
            _packRoot is not null && selectedMods.Count > 0,
            () => _ = ShowModNoteAsync(selectedMods[0])
        ));
        flyout.Items.Add(CreateMenuItem(
            UpdateText("Category...", "设置分类...", "設定分類...", "分類を設定..."),
            _packRoot is not null && selectedMods.Count > 0,
            () => _ = ShowSetCategoryAsync(selectedMods)
        ));
        flyout.Items.Add(CreateMenuItem(
            Localization.ColorMod(language),
            _packRoot is not null && selectedMods.Count > 0,
            () => _ = ShowModColorAsync(selectedMods, column)
        ));
        flyout.ShowAt(list, true);
    }

    private void ShowCategoryHeaderContextMenu(ListBox list, CategoryHeaderRow header)
    {
        var flyout = new MenuFlyout();
        if (header.Mods.Count > 0)
        {
            flyout.Items.Add(CreateMenuItem(
                UpdateText($"Enable all ({header.TotalModCount})", $"整组启用 ({header.TotalModCount})", $"整組啟用 ({header.TotalModCount})", $"グループを有効化 ({header.TotalModCount})"),
                true,
                () =>
                {
                    var targetList = GetModListForColumn(_lastEnableColumn);
                    if (targetList is not null)
                    {
                        MoveMods(new DragPayload(0, header.Mods.ToList()), _lastEnableColumn, targetList.ItemCount);
                    }
                }
            ));
            flyout.Items.Add(CreateMenuItem(
                UpdateText($"Select all in group ({header.TotalModCount})", $"选中整组模组 ({header.TotalModCount})", $"選取整組模組 ({header.TotalModCount})", $"グループ内をすべて選択 ({header.TotalModCount})"),
                true,
                () =>
                {
                    if (_collapsedCategories.Remove(header.PathKey))
                    {
                        _config.CollapsedCategories = _collapsedCategories.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
                        _config.Save();
                        RefreshInactivePreservingScroll();
                    }
                    SelectMovedMods(0, header.Mods.Select(m => m.PackageId).ToList(), GetListScrollOffset(list));
                }
            ));
            flyout.Items.Add(new Separator());
        }
        flyout.Items.Add(CreateMenuItem(
            UpdateText("Expand all", "全部展开", "全部展開", "すべて展開"),
            true,
            () => CollapseOrExpandCategorySubtree(header, false)
        ));
        flyout.Items.Add(CreateMenuItem(
            UpdateText("Collapse all", "全部折叠", "全部摺疊", "すべて折りたたむ"),
            true,
            () => CollapseOrExpandCategorySubtree(header, true)
        ));
        flyout.ShowAt(list, true);
    }

    private static string? GetSteamUrl(ModInfo mod)
    {
        var link = mod.Link?.Trim();
        if (!string.IsNullOrWhiteSpace(link) && IsSteamUrl(link))
        {
            return link;
        }

        if (mod.Source == ModSource.Workshop)
        {
            var folder = Path.GetFileName(
                mod.Path.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar
                )
            );
            if (long.TryParse(folder, out _))
            {
                return $"https://steamcommunity.com/sharedfiles/filedetails/?id={folder}";
            }
        }

        return null;
    }

    private static string? GetSteamOpenUrl(ModInfo mod)
    {
        var workshopId = GetWorkshopId(mod) ??
            ParseWorkshopIdFromUrl(mod.Link);
        if (workshopId is not null)
        {
            return $"steam://url/CommunityFilePage/{workshopId.Value}";
        }

        var link = mod.Link?.Trim();
        if (string.IsNullOrWhiteSpace(link))
        {
            return null;
        }

        if (link.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
        {
            return link;
        }

        return IsSteamUrl(link) ? "steam://openurl/" + link : null;
    }

    private static ulong? ParseWorkshopIdFromUrl(string? url)
    {
        var marker = "id=";
        var markerIndex = url?.IndexOf(marker, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (markerIndex < 0)
        {
            return null;
        }

        var digits = new string(
            url![(markerIndex + marker.Length)..]
                .TakeWhile(char.IsDigit)
                .ToArray()
        );
        return ulong.TryParse(digits, out var id) ? id : null;
    }

    private static bool IsSteamUrl(string link)
    {
        if (link.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
               (uri.Host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith(".steamcommunity.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.Equals("steampowered.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase));
    }

    private void OnGithubLinkClick(object? sender, RoutedEventArgs e)
    {
        OpenUrl("https://github.com/ZXUW/Rimworld-PackFrame");
    }

    private void OnDiscordLinkClick(object? sender, RoutedEventArgs e)
    {
        OpenUrl("https://discord.gg/24Qmy5KHdc");
    }

    private void OnBackgroundClick(object? sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        foreach (var (key, hex, light) in ThemeService.BackgroundPresets)
        {
            var item = new MenuItem
            {
                Header = BackgroundName(key),
                Icon = new Border
                {
                    Width = 14,
                    Height = 14,
                    Background = new SolidColorBrush(Color.Parse(hex)),
                    BorderBrush = SecondaryBorderBrush,
                    BorderThickness = new Thickness(1)
                }
            };
            var selectedHex = hex;
            var selectedLight = light;
            item.Click += (_, _) =>
            {
                ThemeService.Apply(selectedHex, selectedLight);
                UpdateProblemFilterVisuals();
                UpdatePaintButtonVisual();
                UpdateBatchCategoryButtonVisual();
                UpdateInactiveCategoryModeButton();
                _config.BackgroundColor = selectedHex;
                _config.Save();
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt((Control)sender!);
    }

    private string BackgroundName(string key)
    {
        return key switch
        {
            "rimworld" => "Rimworld",
            "dark" => OperationText.Choose(_config.Language, "Deep blue", "深蓝", "深藍", "ディープブルー"),
            "black" => OperationText.Choose(_config.Language, "Black", "黑色", "黑色", "ブラック"),
            "purple" => OperationText.Choose(_config.Language, "Purple", "暗紫", "暗紫", "パープル"),
            "green" => OperationText.Choose(_config.Language, "Green", "暗绿", "暗綠", "グリーン"),
            "brown" => OperationText.Choose(_config.Language, "Brown", "暗棕", "暗棕", "ブラウン"),
            _ => OperationText.Choose(_config.Language, "Default", "默认", "默認", "デフォルト")
        };
    }

    private async void OnLogClick(object? sender, RoutedEventArgs e)
    {
        await new LogWindow(_config.Language).ShowDialog(this);
    }

    private static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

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

    private static async Task<bool> TryDeleteModFolderAsync(ModInfo mod)
    {
        if (string.IsNullOrWhiteSpace(mod.Path) || !Directory.Exists(mod.Path))
        {
            return false;
        }

        try
        {
            await Task.Run(() => Directory.Delete(mod.Path, true));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task DeleteLocalModsAsync(IReadOnlyList<ModInfo> mods)
    {
        if (mods.Count == 0)
        {
            return;
        }

        var language = _config.Language;
        var message = mods.Count == 1
            ? Localization.DeleteModConfirm(language, mods[0].Name)
            : Localization.DeleteModsConfirm(language, mods.Count);
        var confirm = new ConfirmWindow(
            message,
            Localization.DeleteModFiles(language),
            Localization.CancelButton(language)
        );
        if (!await confirm.ShowDialog<bool>(this))
        {
            return;
        }

        ShowDetails(null);
        var deleted = new List<ModInfo>();
        foreach (var mod in mods)
        {
            if (await TryDeleteModFolderAsync(mod))
            {
                deleted.Add(mod);
            }
        }

        if (deleted.Count > 0)
        {
            RemoveDeletedMods(deleted);
        }

        ShowToast(
            deleted.Count == mods.Count
                ? Localization.ModFilesDeleted(language)
                : Localization.ModDeleteFailed(language)
        );
    }

    private static ulong? GetWorkshopId(ModInfo mod)
    {
        if (mod.Source != ModSource.Workshop)
        {
            return null;
        }

        var folder = Path.GetFileName(
            mod.Path.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar
            )
        );
        if (ulong.TryParse(folder, out var folderId))
        {
            return folderId;
        }

        return ParseWorkshopIdFromUrl(GetSteamUrl(mod));
    }

    private async Task UnsubscribeWorkshopModsAsync(IReadOnlyList<ModInfo> mods)
    {
        var language = _config.Language;
        var gamePath = _gameInstallation?.GamePath;
        var workshopIds = mods
            .Select(GetWorkshopId)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        if (workshopIds.Count == 0 || string.IsNullOrWhiteSpace(gamePath))
        {
            ShowToast(Localization.SteamUnsubscribeFailed(
                language,
                Localization.SteamUnavailable(language)
            ));
            return;
        }

        var result = await Task.Run(() =>
        {
            var success = SteamWorkshopClient.UnsubscribeMany(
                gamePath,
                workshopIds,
                out var error
            );
            return (success, error);
        });

        if (!result.success)
        {
            ShowToast(Localization.SteamUnsubscribeFailed(
                language,
                result.error
            ));
            return;
        }

        ShowDetails(null);
        RemoveDeletedMods(mods);
        ShowToast(workshopIds.Count == 1
            ? Localization.SteamUnsubscribed(language)
            : Localization.SteamUnsubscribedCount(language, workshopIds.Count));
    }

    private void RemoveDeletedMods(IReadOnlyCollection<ModInfo> mods)
    {
        var packageIds = mods
            .Select(mod => mod.PackageId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (packageIds.Count == 0)
        {
            return;
        }

        var idSet = new HashSet<string>(
            packageIds,
            StringComparer.OrdinalIgnoreCase
        );
        _allMods.RemoveAll(item => idSet.Contains(item.PackageId));
        foreach (var packageId in packageIds)
        {
            _modsById.Remove(packageId);
        }

        foreach (var instance in _instances)
        {
            var updated = instance.ActivePackageIds
                .Where(id => !idSet.Contains(id))
                .ToList();
            if (!ActiveIdsEqual(instance.ActivePackageIds, updated))
            {
                InstanceStore.StageActiveMods(instance, updated);
            }
        }

        ClearUndoHistory();
        ShowDetails(null);
        RefreshManager(false);
    }

    private async Task ShowModColorAsync(
        IReadOnlyList<ModInfo> mods,
        int column
    )
    {
        if (_packRoot is null || mods.Count == 0)
        {
            return;
        }

        var data = ModColorStore.Load(_packRoot);
        var currentColors = mods
            .Select(mod => data.ModColors.TryGetValue(mod.PackageId, out var hex)
                ? hex
                : null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var currentColor = currentColors.Count == 1 ? currentColors[0] : null;
        var picker = new ColorPaletteWindow(
            currentColor,
            data.ColorLabels,
            _packRoot,
            _config.Language
        );
        var choice = await picker.ShowDialog<ModColorChoice?>(this);
        if (choice is null)
        {
            return;
        }

        ModColorStore.SetLabels(_packRoot, choice.Labels);
        if (choice.Cancelled)
        {
            return;
        }
        var packageIds = mods
            .Select(mod => mod.PackageId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var before = CaptureColorStates(packageIds);
        var color = choice.Clear ? null : choice.Hex;
        var after = packageIds.ToDictionary(
            id => id,
            _ => color,
            StringComparer.OrdinalIgnoreCase
        );
        ModColorStore.SetModColors(_packRoot, after);
        PushColorUndo(before, after, packageIds, column);
        RefreshManager(false);
    }

    private static ListBoxItem? FindListItemAtPosition(ListBox list, Point point)
    {
        foreach (var item in list.GetVisualDescendants().OfType<ListBoxItem>())
        {
            var origin = item.TranslatePoint(new Point(0, 0), list);
            if (origin is { } position &&
                new Rect(position, item.Bounds.Size).Contains(point))
            {
                return item;
            }
        }

        return null;
    }

    private void SelectForDoubleClick(ListBox list, int index, ModInfo mod)
    {
        SetPaneInteractionContext(list);
        _refreshing = true;

        if (!list.SelectedItems!.Contains(mod))
        {
            list.SelectedItems!.Clear();
            list.SelectedItems!.Add(mod);
        }

        SetPaneAnchor(list, index);
        _pendingCollapseList = null;
        _pendingCollapseMod = null;
        _pendingCollapseIndex = -1;
        _refreshing = false;
        list.Focus();
        ShowDetails(mod);
    }

    // Shift + wheel jumps most of a screen per notch.
    private void OnModListWheelShiftPage(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.Y == 0) return;
        if (sender is not ListBox list) return;
        var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (viewer is null) return;
        var maximum = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        var step = viewer.Viewport.Height * 0.9;
        var target = Math.Clamp(viewer.Offset.Y - Math.Sign(e.Delta.Y) * step, 0, maximum);
        viewer.Offset = new Vector(viewer.Offset.X, target);
        e.Handled = true;
    }

    private void OnModListPointerExited(object? sender, PointerEventArgs e)
    {
        ClearListHover();

        if (_customDragActive)
        {
            UpdateAutoScroll(e);
        }
    }

    // List containers are recycled on every rebuild, so a stale hover would light up
    // whatever row now sits in that container.
    private void ClearListHover()
    {
        if (_hoveredItem is null) return;
        _hoveredItem.Classes.Remove("hover");
        if (_hoveredItem.DataContext is ModInfo mod)
        {
            mod.ShowOriginalName = false;
            mod.CategoryHovered = false;
        }

        _hoveredItem = null;
        _lastHoverList = null;
        _lastHoverPoint = null;
    }
    // Left 2/3 of a row previews the full mod name; the right 1/3 previews the full category.
    internal static bool IsCategoryRegion(double rowWidth, double x) =>
        rowWidth > 0 && x >= rowWidth * 2.0 / 3.0;

    private void UpdateHoveredItem(ListBox list, PointerEventArgs e)
    {
        // A list rebuild can raise a pointer event with the unchanged coordinates;
        // treating it as movement would flash the hover on the row that replaced the
        // one the pointer was over.
        var point = e.GetPosition(list);
        if (ReferenceEquals(list, _lastHoverList) && _lastHoverPoint == point) return;
        _lastHoverList = list;
        _lastHoverPoint = point;

        var item = FindListItem(list, e.Source);
        if (item?.DataContext is ModInfo hovered)
        {
            var position = e.GetPosition(item);
            hovered.CategoryHovered = IsCategoryRegion(item.Bounds.Width, position.X);
        }

        if (ReferenceEquals(item, _hoveredItem))
        {
            return;
        }

        if (_hoveredItem is not null)
        {
            _hoveredItem.Classes.Remove("hover");
            if (_hoveredItem.DataContext is ModInfo previous)
            {
                previous.ShowOriginalName = false;
                previous.CategoryHovered = false;
            }
        }

        _hoveredItem = item;
        if (item is not null)
        {
            item.Classes.Add("hover");
            if (item.DataContext is ModInfo current)
            {
                current.ShowOriginalName = true;
            }
        }
    }

    private void OnModListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not ListBox)
        {
            return;
        }

        if (_noteBatchIds.Count > 0)
        {
            FinishNoteBatch();
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (_painting)
        {
            FinishPaint();
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        var wasDragging = _customDragActive;
        var payload = _dragPayload;
        var pressedHeader = _pressedCategoryHeader;
        _pressedCategoryHeader = null;
        _pressedMultiList = null;
        _pressedMultiMods = null;
        _rangeSelectionList = null;
        _rangeSelectionMods = null;
        var target = wasDragging ? GetTargetListAt(e) : null;
        var targetIndex = target is null
            ? 0
            : MapDropIndexToActive(target, GetDropIndexAt(target, e.GetPosition(target)));

        EndModDrag();
        e.Pointer.Capture(null);

        if (!wasDragging)
        {
            if (pressedHeader is not null)
            {
                ToggleCategoryCollapse(pressedHeader.PathKey);
                e.Handled = true;
                return;
            }

            if (_pendingCollapseList is not null && _pendingCollapseMod is not null)
            {
                _refreshing = true;
                _pendingCollapseList.SelectedItems!.Clear();
                _pendingCollapseList.SelectedItems!.Add(_pendingCollapseMod);
                SetPaneAnchor(_pendingCollapseList, _pendingCollapseIndex);
                _refreshing = false;
                ShowDetails(_pendingCollapseMod);
                e.Handled = true;
            }

            _pendingCollapseList = null;
            _pendingCollapseMod = null;
            _pendingCollapseIndex = -1;
            return;
        }

        _pendingCollapseList = null;
        _pendingCollapseMod = null;
        _pendingCollapseIndex = -1;
        e.Handled = true;
        if (payload is not null && target is not null)
        {
            var targetColumn = GetListColumn(target);
            if (payload.SourceColumn == 0 && targetColumn == 0 && _config.InactiveCategoryMode && _packRoot is not null)
            {
                HandleCategoryTreeInternalDrop(target, e.GetPosition(target), payload);
                return;
            }
            var sourceInstance = GetInstanceForColumn(payload.SourceColumn);
            var targetInstance = GetInstanceForColumn(targetColumn);
            var copy = payload.SourceColumn is 1 or 2 &&
                targetColumn is 1 or 2 &&
                sourceInstance is not null &&
                targetInstance is not null &&
                !string.Equals(
                    sourceInstance.DirectoryPath,
                    targetInstance.DirectoryPath,
                    StringComparison.OrdinalIgnoreCase
                );

            if (copy)
            {
                CopyModsToProfile(payload, targetColumn, targetIndex);
            }
            else
            {
                MoveMods(payload, targetColumn, targetIndex);
            }
        }
    }

    private void OnModListPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var target = GetTargetListAt(e) ?? sender as ListBox;
        if (target is null || !target.IsEffectivelyVisible)
        {
            return;
        }

        InvalidatePaneScrollRestore(target);
        if (_problemTooltipShowTimer is not null) CloseProblemTooltip();
        if (!_customDragActive) return;

        var viewer = target
            .GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (viewer is null)
        {
            return;
        }

        var maximum = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        var offset = Math.Clamp(
            viewer.Offset.Y - e.Delta.Y * 80,
            0,
            maximum
        );
        if (Math.Abs(offset - viewer.Offset.Y) >= 0.5)
        {
            viewer.Offset = new Vector(viewer.Offset.X, offset);
            UpdateInsertionLine(e);
        }

        e.Handled = true;
    }
    private void OnModListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not ListBox list)
        {
            return;
        }

        if (_noteBatchIds.Count > 0)
        {
            NoteBatchAtPointer(e);
            e.Handled = true;
            return;
        }

        if (_painting)
        {
            PaintAtPointer(e);
            e.Handled = true;
            return;
        }

        UpdateHoveredItem(list, e);

        if (!ReferenceEquals(_dragSourceList, list))
        {
            return;
        }

        if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (_customDragActive)
        {
            UpdateDragGhost(e);
            UpdateInsertionLine(e);
            UpdateAutoScroll(e);
            e.Handled = true;
            return;
        }

        if (_dragPayload is not null)
        {
            return;
        }

        var position = e.GetPosition(list);
        if (Math.Abs(position.X - _dragStartPoint.X) < 4 &&
            Math.Abs(position.Y - _dragStartPoint.Y) < 4)
        {
            return;
        }

        List<ModInfo> mods;
        var draggedHeader = _pressedCategoryHeader;
        if (draggedHeader is not null)
        {
            if (draggedHeader.IsUncategorized || draggedHeader.Mods.Count == 0)
            {
                return;
            }
            mods = draggedHeader.Mods.ToList();
        }
        else
        {
            mods = GetSelectedMods(list);
            if (mods.Count <= 1 &&
                ReferenceEquals(_pressedMultiList, list) &&
                _pressedMultiMods is { Count: > 1 })
            {
                RestorePressedMultiSelection(list);
                mods = _pressedMultiMods.ToList();
            }
        }

        if (mods.Count == 0)
        {
            return;
        }

        _pendingCollapseList = null;
        _pendingCollapseMod = null;
        _pendingCollapseIndex = -1;
        _dragPayload = new DragPayload(GetListColumn(list), mods, draggedHeader);
        _customDragActive = true;
        _dragGhostText.Text = draggedHeader is not null
            ? $"{draggedHeader.Title} ({draggedHeader.TotalModCount})"
            : string.Join(Environment.NewLine, mods.Select(mod => mod.Name));
        _dragGhost.IsVisible = true;
        _insertionLine.Opacity = 1;
        UpdateDragGhost(e);
        UpdateInsertionLine(e);
        UpdateAutoScroll(e);
        e.Handled = true;
    }


    private void UpdateInsertionLine(PointerEventArgs e)
    {
        if (!_customDragActive)
        {
            ClearModDragFeedback();
            _insertionLine.IsVisible = false;
            return;
        }

        var target = GetTargetListAt(e);
        if (target is null)
        {
            ClearModDragFeedback();
            _insertionLine.IsVisible = false;
            return;
        }

        var position = e.GetPosition(target);
        if (_dragPayload?.SourceColumn == 0 && GetListColumn(target) == 0 && _config.InactiveCategoryMode)
        {
            UpdateCategoryTreeInternalDragVisual(target, position, _dragPayload);
            return;
        }
        var index = GetDropIndexAt(target, position);
        var mappedIndex = MapDropIndexToActive(target, index);
        if (!UpdateModDragFeedback(target, mappedIndex))
        {
            _insertionLine.IsVisible = false;
            return;
        }
        var targetTop = target.TranslatePoint(new Point(0, 0), _dragOverlay);
        if (targetTop is null)
        {
            _insertionLine.IsVisible = false;
            return;
        }

        double y;
        if (index < target.ItemCount &&
            target.ContainerFromIndex(index) is ListBoxItem item)
        {
            var itemTop = item.TranslatePoint(new Point(0, 0), _dragOverlay);
            y = itemTop?.Y ?? e.GetPosition(_dragOverlay).Y;
        }
        else
        {
            var last = target.GetRealizedContainers()
                .OfType<ListBoxItem>()
                .Select(container => new
                {
                    Container = container,
                    Top = container.TranslatePoint(new Point(0, 0), _dragOverlay)
                })
                .Where(entry => entry.Top is not null)
                .OrderBy(entry => entry.Top!.Value.Y)
                .LastOrDefault();

            y = last is null
                ? targetTop.Value.Y + 4
                : last.Top!.Value.Y + last.Container.Bounds.Height;
        }

        _insertionLine.Width = Math.Max(0, target.Bounds.Width - 8);
        Canvas.SetLeft(_insertionLine, targetTop.Value.X + 4);
        Canvas.SetTop(_insertionLine, y - 1);
        _insertionLine.IsVisible = true;
    }

    private void HideDragGhost()
    {
        _dragGhost.IsVisible = false;
        ClearModDragFeedback();
    }

    private void DrawInsertionLineAtDisplayIndex(ListBox target, int displayIndex)
    {
        var targetTop = target.TranslatePoint(new Point(0, 0), _dragOverlay);
        if (targetTop is null)
        {
            _insertionLine.IsVisible = false;
            return;
        }

        double y;
        if (displayIndex < target.ItemCount &&
            target.ContainerFromIndex(displayIndex) is ListBoxItem item)
        {
            var itemTop = item.TranslatePoint(new Point(0, 0), _dragOverlay);
            y = itemTop?.Y ?? targetTop.Value.Y + 4;
        }
        else
        {
            var last = target.GetRealizedContainers()
                .OfType<ListBoxItem>()
                .Select(container => new
                {
                    Container = container,
                    Top = container.TranslatePoint(new Point(0, 0), _dragOverlay)
                })
                .Where(entry => entry.Top is not null)
                .OrderBy(entry => entry.Top!.Value.Y)
                .LastOrDefault();

            y = last is null
                ? targetTop.Value.Y + 4
                : last.Top!.Value.Y + last.Container.Bounds.Height;
        }

        _insertionLine.Width = Math.Max(0, target.Bounds.Width - 8);
        Canvas.SetLeft(_insertionLine, targetTop.Value.X + 4);
        Canvas.SetTop(_insertionLine, y - 1);
        _insertionLine.IsVisible = true;
    }

    private void UpdateCategoryTreeInternalDragVisual(ListBox target, Point position, DragPayload payload)
    {
        ClearModDragFeedback();
        _insertionLine.IsVisible = false;

        if (payload.DraggedHeader is { } draggedHeader)
        {
            var parentKey = CategoryTree.ParentKeyOf(draggedHeader.PathKey);
            var siblings = target.Items
                .Select((row, idx) => (Row: row as CategoryHeaderRow, Index: idx))
                .Where(x => x.Row is { IsUncategorized: false } &&
                            x.Row.Depth == draggedHeader.Depth &&
                            string.Equals(CategoryTree.ParentKeyOf(x.Row.PathKey), parentKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (siblings.Count <= 1) return;

            var dropRowIdx = GetDropIndexAt(target, position);
            var siblingSlot = siblings.Count(s => s.Index < dropRowIdx);
            int lineDisplayIdx;
            if (siblingSlot < siblings.Count)
            {
                lineDisplayIdx = siblings[siblingSlot].Index;
            }
            else
            {
                // End of last sibling's subtree
                var lastSiblingIdx = siblings[^1].Index;
                lineDisplayIdx = lastSiblingIdx + 1;
                while (lineDisplayIdx < target.ItemCount)
                {
                    if (target.Items[lineDisplayIdx] is CategoryHeaderRow hr && hr.Depth <= draggedHeader.Depth)
                        break;
                    lineDisplayIdx++;
                }
            }

            _dragGhostAction.Text = UpdateText("Reorder folder", "调整分类顺序", "調整分類順序", "フォルダ順を変更");
            _dragGhostAction.IsVisible = true;
            DrawInsertionLineAtDisplayIndex(target, lineDisplayIdx);
            return;
        }

        var hoverItem = FindListItemAtPosition(target, position);
        if (hoverItem?.DataContext is CategoryHeaderRow hoverHeader &&
            hoverItem.TranslatePoint(default, _dragOverlay) is { } headerTop)
        {
            var localY = position.Y - (hoverItem.TranslatePoint(default, target)?.Y ?? position.Y);
            if (localY >= hoverItem.Bounds.Height * 0.2 && localY <= hoverItem.Bounds.Height * 0.8)
            {
                _dragGhostAction.Text = hoverHeader.IsUncategorized
                    ? UpdateText("Clear category", "清除分类", "清除分類", "分類をクリア")
                    : UpdateText("Move to: " + hoverHeader.PathKey, "归入分类：" + hoverHeader.PathKey, "歸入分類：" + hoverHeader.PathKey, "分類へ移動: " + hoverHeader.PathKey);
                _dragGhostAction.IsVisible = true;
                _dropTargetOutline.Width = hoverItem.Bounds.Width;
                _dropTargetOutline.Height = hoverItem.Bounds.Height;
                Canvas.SetLeft(_dropTargetOutline, headerTop.X);
                Canvas.SetTop(_dropTargetOutline, headerTop.Y);
                _dropTargetOutline.IsVisible = true;
                return;
            }
        }

        var dropIndex = GetDropIndexAt(target, position);
        var (targetCat, _) = ResolveModCategoryDropSlot(target, dropIndex);
        _dragGhostAction.Text = targetCat is null
            ? UpdateText("Reorder in Uncategorized", "移至未分类此处", "移至未分類此處", "未分類のこの位置へ")
            : UpdateText("Place in: " + targetCat, "置于：" + targetCat, "置於：" + targetCat, "配置先: " + targetCat);
        _dragGhostAction.IsVisible = true;
        DrawInsertionLineAtDisplayIndex(target, dropIndex);
    }

    private void HandleCategoryTreeInternalDrop(ListBox target, Point position, DragPayload payload)
    {
        if (_packRoot is null) return;

        if (payload.DraggedHeader is { } draggedHeader)
        {
            var parentKey = CategoryTree.ParentKeyOf(draggedHeader.PathKey);
            var siblings = target.Items
                .Select((row, idx) => (Row: row as CategoryHeaderRow, Index: idx))
                .Where(x => x.Row is { IsUncategorized: false } &&
                            x.Row.Depth == draggedHeader.Depth &&
                            string.Equals(CategoryTree.ParentKeyOf(x.Row.PathKey), parentKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (siblings.Count <= 1) return;

            var dropRowIdx = GetDropIndexAt(target, position);
            var siblingSlot = siblings.Count(s => s.Index < dropRowIdx);
            ModNoteStore.ReorderSiblingCategories(
                _packRoot,
                siblings.Select(s => s.Row!.PathKey).ToList(),
                draggedHeader.PathKey,
                siblingSlot);
            RefreshInactivePreservingScroll();
            return;
        }

        var hoverItem = FindListItemAtPosition(target, position);
        if (hoverItem?.DataContext is CategoryHeaderRow hoverHeader)
        {
            var localY = position.Y - (hoverItem.TranslatePoint(default, target)?.Y ?? position.Y);
            if (localY >= hoverItem.Bounds.Height * 0.2 && localY <= hoverItem.Bounds.Height * 0.8)
            {
                ModNoteStore.SetCategory(
                    _packRoot,
                    payload.Mods.Select(m => m.PackageId),
                    hoverHeader.IsUncategorized ? null : hoverHeader.PathKey);
                ApplyNotesToLists(true);
                return;
            }
        }

        var dropIndex = GetDropIndexAt(target, position);
        var (targetCat, insertSlot) = ResolveModCategoryDropSlot(target, dropIndex);
        var currentGroupIds = target.Items
            .OfType<ModInfo>()
            .Where(m => string.Equals(
                CategoryTree.NormalizePath(m.Category),
                targetCat,
                StringComparison.OrdinalIgnoreCase))
            .Select(m => m.PackageId)
            .ToList();
        var draggedIds = payload.Mods.Select(m => m.PackageId).ToList();
        ModNoteStore.MoveAndReorderModsInCategory(_packRoot, currentGroupIds, draggedIds, targetCat, insertSlot);
        ApplyNotesToLists(true);
        Dispatcher.UIThread.Post(() => SelectMovedMods(0, draggedIds, GetListScrollOffset(target)));
    }

    private static (string? TargetCategory, int InsertIndex) ResolveModCategoryDropSlot(ListBox target, int dropDisplayIndex)
    {
        // Determine which category section this display index falls into
        string? targetCat = null;
        if (dropDisplayIndex < target.ItemCount && target.Items[dropDisplayIndex] is ModInfo nextMod)
        {
            targetCat = CategoryTree.NormalizePath(nextMod.Category);
        }
        else if (dropDisplayIndex > 0 && dropDisplayIndex - 1 < target.ItemCount)
        {
            var prev = target.Items[dropDisplayIndex - 1];
            if (prev is ModInfo prevMod)
                targetCat = CategoryTree.NormalizePath(prevMod.Category);
            else if (prev is CategoryHeaderRow prevHeader)
                targetCat = prevHeader.IsUncategorized ? null : prevHeader.PathKey;
        }

        // Count how many direct mods of targetCat appear before dropDisplayIndex
        var slot = 0;
        var limit = Math.Clamp(dropDisplayIndex, 0, target.ItemCount);
        for (var i = 0; i < limit; i++)
        {
            if (target.Items[i] is ModInfo m &&
                string.Equals(CategoryTree.NormalizePath(m.Category), targetCat, StringComparison.OrdinalIgnoreCase))
            {
                slot++;
            }
        }
        return (targetCat, slot);
    }

    private ListBox? GetTargetListAt(PointerEventArgs e)
    {
        foreach (var list in GetModLists())
        {
            if (!list.IsEffectivelyVisible) continue;
            var position = e.GetPosition(list);
            if (position.X >= 0 &&
                position.Y >= 0 &&
                position.X <= list.Bounds.Width &&
                position.Y <= list.Bounds.Height)
            {
                return list;
            }
        }

        return null;
    }

    private static int GetDropIndexAt(ListBox target, Point position)
    {
        var index = target.ItemCount;
        var containers = target.GetRealizedContainers()
            .OfType<ListBoxItem>()
            .Select(container => new
            {
                Container = container,
                Top = container.TranslatePoint(new Point(0, 0), target)
            })
            .Where(entry => entry.Top is not null)
            .OrderBy(entry => entry.Top!.Value.Y)
            .ToList();
        var last = containers.LastOrDefault();
        if (last is not null &&
            position.Y >= last.Top!.Value.Y + last.Container.Bounds.Height)
        {
            return target.ItemCount;
        }

        foreach (var entry in containers)
        {
            var containerIndex = target.IndexFromContainer(entry.Container);
            if (containerIndex < 0)
            {
                continue;
            }

            var middle = entry.Top!.Value.Y + entry.Container.Bounds.Height / 2;
            if (position.Y < middle)
            {
                return containerIndex;
            }

            index = containerIndex + 1;
        }

        return index;
    }

    private int MapDropIndexToActive(ListBox target, int displayIndex)
    {
        var column = GetListColumn(target);
        if (column == 0)
        {
            return displayIndex;
        }

        var instance = GetInstanceForColumn(column);
        if (instance is null)
        {
            return displayIndex;
        }

        var active = instance.ActivePackageIds;
        if (displayIndex >= target.ItemCount)
        {
            return active.Count;
        }

        if (displayIndex < 0 || target.Items[displayIndex] is not ModInfo next)
        {
            return Math.Clamp(displayIndex, 0, active.Count);
        }

        var activeIndex = active.FindIndex(id => string.Equals(
            id,
            next.PackageId,
            StringComparison.OrdinalIgnoreCase
        ));
        return activeIndex >= 0
            ? activeIndex
            : Math.Clamp(displayIndex, 0, active.Count);
    }

    private void MoveModsOnDoubleClick(ListBox sourceList)
    {
        var sourceColumn = GetListColumn(sourceList);
        var mods = GetSelectedMods(sourceList);
        if (mods.Count == 0)
        {
            return;
        }

        if (sourceColumn == 0)
        {
            var targetList = GetModListForColumn(_lastEnableColumn);
            if (targetList is null)
            {
                return;
            }

            MoveMods(
                new DragPayload(0, mods),
                _lastEnableColumn,
                targetList.ItemCount
            );
            return;
        }

        MoveMods(new DragPayload(sourceColumn, mods), 0, 0);
    }

    private void NudgeSelectedMods(ListBox list, int direction)
    {
        if (_customDragActive || _painting) return;
        var column = GetListColumn(list);
        if (column == 0)
        {
            if (_inactiveSortField != 6) return;
            var inactiveInstance = GetSelectedInstance(_lastEnableColumn - 1);
            if (inactiveInstance is null || inactiveInstance.IsDamaged) return;
            var ids = GetSelectedMods(list).Select(mod => mod.PackageId)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var inactiveVisibleIds = list.Items.OfType<ModInfo>().Select(mod => mod.PackageId).ToList();
            // A reversed view runs the other way through the saved manual order.
            var savedDirection = _inactiveSortAscending ? direction : -direction;
            var reorderedInactiveIds = ModListOperations.NudgeSelection(inactiveInstance.InactiveModOrder, ids, savedDirection, inactiveVisibleIds);
            if (reorderedInactiveIds.SequenceEqual(inactiveInstance.InactiveModOrder, StringComparer.OrdinalIgnoreCase)) return;
            SaveInactiveModOrder(inactiveInstance, reorderedInactiveIds);
            RefreshInactivePreservingScroll();
            list.Focus();
            return;
        }

        var instance = GetInstanceForColumn(column);
        if (instance is null || instance.IsDamaged) return;

        var selectedMods = GetSelectedMods(list);
        if (selectedMods.Count == 0) return;

        var selectedIds = selectedMods.Select(mod => mod.PackageId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var visibleIds = list.Items.OfType<ModInfo>().Select(mod => mod.PackageId).ToList();
        var original = instance.ActivePackageIds.ToList();
        var updated = ModListOperations.NudgeSelection(original, selectedIds, direction, visibleIds);
        if (ActiveIdsEqual(original, updated)) return;

        try
        {
            InstanceStore.StageActiveMods(instance, updated);
            PushUndo(
                new List<InstanceSnapshot> { new(instance.FolderName, original) },
                selectedIds,
                column,
                column
            );
            RefreshManager(false);
            var items = list.Items.OfType<ModInfo>().ToList();
            var selectedSet = new HashSet<string>(selectedIds, StringComparer.OrdinalIgnoreCase);
            var edge = direction < 0
                ? items.FirstOrDefault(mod => selectedSet.Contains(mod.PackageId))
                : items.LastOrDefault(mod => selectedSet.Contains(mod.PackageId));
            if (edge is not null)
            {
                InvalidatePaneScrollRestore(list);
                list.ScrollIntoView(edge);
            }
            list.Focus();
        }
        catch (Exception exception)
        {
            AppLog.Error("Nudge selected mods", exception);
        }
    }

    private int GetAdjacentColumn(int sourceColumn, int direction) =>
        (sourceColumn, direction) switch
        {
            (0, > 0) => 1,
            (1, < 0) => 0,
            (1, > 0) when _config.ShowSecondaryPane => 2,
            (2, < 0) => 1,
            _ => -1
        };

    private double GetAlignedTargetY(ListBox sourceList, ListBox targetList)
    {
        var anchorIndex = GetPaneRangeEnd(sourceList);
        if (anchorIndex < 0)
        {
            anchorIndex = sourceList.SelectedIndex;
        }

        if (anchorIndex >= 0 &&
            sourceList.ContainerFromIndex(anchorIndex) is ListBoxItem item &&
            item.TranslatePoint(new Point(0, item.Bounds.Height / 2), targetList) is { } mapped)
        {
            return Math.Clamp(mapped.Y, 1, Math.Max(1, targetList.Bounds.Height - 1));
        }

        var sourceOffset = GetListScrollOffset(sourceList);
        var approxRowHeight = sourceList.GetRealizedContainers()
            .OfType<ListBoxItem>()
            .Select(c => c.Bounds.Height)
            .FirstOrDefault(h => h > 0);
        if (approxRowHeight <= 0) approxRowHeight = 24;

        var localY = anchorIndex >= 0
            ? (anchorIndex * approxRowHeight + approxRowHeight / 2) - sourceOffset.Y
            : sourceList.Bounds.Height / 2;
        var clampedSourceY = Math.Clamp(localY, 1, Math.Max(1, sourceList.Bounds.Height - 1));
        if (sourceList.TranslatePoint(new Point(0, clampedSourceY), targetList) is { } fallback)
        {
            return Math.Clamp(fallback.Y, 1, Math.Max(1, targetList.Bounds.Height - 1));
        }

        return Math.Clamp(clampedSourceY, 1, Math.Max(1, targetList.Bounds.Height - 1));
    }

    private static int GetNearestRowIndexAtY(ListBox target, double y)
    {
        if (target.ItemCount == 0) return -1;
        var bestIndex = -1;
        var bestDistance = double.MaxValue;
        foreach (var container in target.GetRealizedContainers().OfType<ListBoxItem>())
        {
            if (container.DataContext is CategoryHeaderRow) continue;
            var idx = target.IndexFromContainer(container);
            if (idx < 0 || container.TranslatePoint(new Point(0, 0), target) is not { } top)
            {
                continue;
            }

            var center = top.Y + container.Bounds.Height / 2;
            var dist = Math.Abs(center - y);
            if (dist < bestDistance)
            {
                bestDistance = dist;
                bestIndex = idx;
            }
        }

        if (bestIndex >= 0) return bestIndex;
        for (var i = 0; i < target.ItemCount; i++)
            if (target.Items[i] is ModInfo) return i;
        return -1;
    }

    private void SwitchPaneAligned(ListBox sourceList, int direction)
    {
        if (_customDragActive || _painting) return;
        var targetColumn = GetAdjacentColumn(GetListColumn(sourceList), direction);
        var targetList = GetModListForColumn(targetColumn);
        if (targetList is null || !targetList.IsEffectivelyVisible) return;

        var targetY = GetAlignedTargetY(sourceList, targetList);
        var savedOffset = GetListScrollOffset(targetList);
        SetPaneInteractionContext(targetList);

        if (targetList.ItemCount > 0)
        {
            var alignedIndex = GetNearestRowIndexAtY(targetList, targetY);
            if (alignedIndex >= 0)
            {
                _refreshing = true;
                PaneSelectionRange.Select(targetList, alignedIndex, alignedIndex);
                SetPaneAnchor(targetList, alignedIndex);
                _lastPressList = targetList;
                _refreshing = false;
                SetListScrollOffset(targetList, savedOffset);
                if (targetList.Items[alignedIndex] is ModInfo mod)
                {
                    ShowDetails(mod);
                }
            }
        }

        targetList.Focus();
    }

    private void MoveSelectedModsHorizontal(ListBox sourceList, int direction)
    {
        if (_customDragActive || _painting) return;
        var sourceColumn = GetListColumn(sourceList);
        var mods = GetSelectedMods(sourceList);
        if (mods.Count == 0) return;

        var targetColumn = GetAdjacentColumn(sourceColumn, direction);
        if (targetColumn < 0) return;

        var targetList = GetModListForColumn(targetColumn);
        if (targetList is null || !targetList.IsEffectivelyVisible) return;

        var targetY = GetAlignedTargetY(sourceList, targetList);
        var payload = new DragPayload(sourceColumn, mods);
        if (targetColumn > 0)
        {
            var targetInstance = GetInstanceForColumn(targetColumn);
            var sourceInstance = GetInstanceForColumn(sourceColumn);
            if (targetInstance is null || targetInstance.IsDamaged) return;
            if (IsSameInstance(sourceInstance, targetInstance))
            {
                // Same instance in split view: align/reorder into right or left pane's current visual slot
                var sameDisplayIndex = GetDropIndexAt(targetList, new Point(4, targetY));
                var sameActiveIndex = MapDropIndexToActive(targetList, sameDisplayIndex);
                MoveMods(payload, targetColumn, sameActiveIndex, preserveTargetViewport: true);
                return;
            }

            var unavailable = UnavailableForInstance(payload, targetInstance);
            if (unavailable.Count > 0)
            {
                ShowToast(BlockedText(unavailable));
                return;
            }

            var displayIndex = GetDropIndexAt(targetList, new Point(4, targetY));
            var activeIndex = MapDropIndexToActive(targetList, displayIndex);
            MoveMods(payload, targetColumn, activeIndex, preserveTargetViewport: true);
            return;
        }

        MoveMods(payload, 0, 0, preserveTargetViewport: false);
    }

    private ManagedInstance? GetInstanceForColumn(int column)
    {
        return column switch
        {
            1 => GetSelectedInstance(0),
            2 => GetSelectedInstance(1),
            _ => null
        };
    }

    private void CopyModsToProfile(
        DragPayload payload,
        int targetColumn,
        int targetIndex
    )
    {
        var selectedIds = payload.Mods
            .Select(mod => mod.PackageId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (selectedIds.Count == 0)
        {
            return;
        }

        var targetInstance = GetInstanceForColumn(targetColumn);
        if (targetInstance is null || targetInstance.IsDamaged)
        {
            return;
        }

        var unavailable = UnavailableForInstance(payload, targetInstance);
        if (unavailable.Count > 0)
        {
            ShowToast(BlockedText(unavailable));
            return;
        }

        var sourceInstance = GetInstanceForColumn(payload.SourceColumn);
        if (sourceInstance is not null && !sourceInstance.IsDamaged)
        {
            foreach (var mod in payload.Mods)
            {
                try
                {
                    CopyLocalModToTarget(mod, sourceInstance, targetInstance);
                }
                catch (Exception exception)
                {
                    AppLog.Error("Copy local mod for cross-instance activation: " + mod.Path, exception);
                    ShowToast(exception.Message);
                }
            }
        }

        var targetOriginal = targetInstance.ActivePackageIds.ToList();
        var targetUpdated = ModListOperations.InsertSelection(targetOriginal, selectedIds, targetIndex);
        if (ActiveIdsEqual(targetOriginal, targetUpdated))
        {
            return;
        }

        try
        {
            InstanceStore.StageActiveMods(targetInstance, targetUpdated);
            PushUndo(
                new List<InstanceSnapshot>
                {
                    new(targetInstance.FolderName, targetOriginal)
                },
                selectedIds,
                payload.SourceColumn,
                targetColumn
            );
            _selectionAnchorList = null;
            _selectionAnchorIndex = -1;
            RefreshManager(false);
            Dispatcher.UIThread.Post(() => SelectMovedMods(targetColumn, selectedIds));
        }
        catch
        {
        }
    }
    private void CopyLocalModToTarget(
        ModInfo mod,
        ManagedInstance source,
        ManagedInstance target
    )
    {
        if (mod.Source != ModSource.Local ||
            string.IsNullOrWhiteSpace(mod.Path) ||
            !Directory.Exists(mod.Path))
        {
            return;
        }

        var sourcePath = Path.GetFullPath(mod.Path);
        var sourceMods = Path.GetFullPath(Path.Combine(source.DirectoryPath, "Mods"));
        var targetMods = Path.GetFullPath(Path.Combine(target.DirectoryPath, "Mods"));
        var gameMods = string.IsNullOrWhiteSpace(_gameInstallation?.GamePath)
            ? null
            : Path.GetFullPath(Path.Combine(_gameInstallation.GamePath, "Mods"));
        var destinationRoot = IsPathUnder(sourcePath, sourceMods)
            ? targetMods
            : gameMods;
        if (destinationRoot is null || IsPathUnder(sourcePath, destinationRoot))
        {
            return;
        }

        Directory.CreateDirectory(destinationRoot);
        var packageId = ModCatalog.ReadPackageId(sourcePath);
        if (!string.IsNullOrWhiteSpace(packageId) &&
            (HasPackageInDirectory(destinationRoot, packageId) ||
             (destinationRoot.Equals(targetMods, StringComparison.OrdinalIgnoreCase) &&
              gameMods is not null &&
              HasPackageInDirectory(gameMods, packageId))))
        {
            return;
        }

        var folderName = Path.GetFileName(
            sourcePath.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar
            )
        );
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = string.IsNullOrWhiteSpace(packageId) ? "mod" : packageId;
        }

        var destination = Path.Combine(destinationRoot, folderName);
        var suffix = 1;
        while (Directory.Exists(destination) || File.Exists(destination))
        {
            destination = Path.Combine(destinationRoot, folderName + "-" + suffix);
            suffix++;
        }

        ModpackInstanceInstaller.CopyTree(sourcePath, destination);
    }

    private static bool HasPackageInDirectory(string root, string packageId)
    {
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (string.Equals(
                    ModCatalog.ReadPackageId(directory),
                    packageId,
                    StringComparison.OrdinalIgnoreCase
                ))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPathUnder(string path, string root)
    {
        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(root).TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar
        );
        return fullPath.Equals(
                   fullRoot,
                   OperatingSystem.IsWindows()
                       ? StringComparison.OrdinalIgnoreCase
                       : StringComparison.Ordinal
               ) ||
               fullPath.StartsWith(
                   fullRoot + Path.DirectorySeparatorChar,
                   OperatingSystem.IsWindows()
                       ? StringComparison.OrdinalIgnoreCase
                       : StringComparison.Ordinal
               );
    }

    private void MoveMods(DragPayload payload, int targetColumn, int targetIndex, bool preserveTargetViewport = false)
    {
        var selectedIds = payload.Mods
            .Select(mod => mod.PackageId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (selectedIds.Count == 0)
        {
            return;
        }

        if (payload.SourceColumn == 0 && targetColumn == 0 && _inactiveSortField == 6 &&
            GetSelectedInstance(_lastEnableColumn - 1) is { IsDamaged: false } inactiveInstance)
        {
            // The saved order still holds ids of mods that are already enabled, so a
            // display index means nothing there; anchor on the row under the drop line.
            var view = GetModListForColumn(0);
            var anchorId = view is not null && targetIndex >= 0 && targetIndex < view.ItemCount &&
                           view.Items[targetIndex] is ModInfo anchor
                ? anchor.PackageId
                : null;
            if (anchorId is not null &&
                selectedIds.Contains(anchorId, StringComparer.OrdinalIgnoreCase))
            {
                return; // dropped onto itself
            }

            var saved = inactiveInstance.InactiveModOrder;
            var updated = ModListOperations.MoveToAnchor(
                saved, selectedIds, anchorId, reversed: !_inactiveSortAscending);
            if (updated.SequenceEqual(saved, StringComparer.OrdinalIgnoreCase)) return;
            SaveInactiveModOrder(inactiveInstance, updated);
            RefreshInactivePreservingScroll();
            return;
        }

        Vector? savedTargetOffset = preserveTargetViewport && GetModListForColumn(targetColumn) is { } tgtList
            ? GetListScrollOffset(tgtList)
            : null;

        var selectedSet = new HashSet<string>(selectedIds, StringComparer.OrdinalIgnoreCase);
        var sourceInstance = GetInstanceForColumn(payload.SourceColumn);
        var targetInstance = GetInstanceForColumn(targetColumn);
        if (sourceInstance?.IsDamaged == true || targetInstance?.IsDamaged == true) return;
        var changed = false;
        var undoSnapshots = new List<InstanceSnapshot>();

        void CaptureSnapshot(ManagedInstance? instance)
        {
            if (instance is null ||
                undoSnapshots.Any(snapshot =>
                    snapshot.FolderName.Equals(
                        instance.FolderName,
                        StringComparison.OrdinalIgnoreCase
                    )))
            {
                return;
            }

            undoSnapshots.Add(new InstanceSnapshot(
                instance.FolderName,
                instance.ActivePackageIds.ToList()
            ));
        }

        CaptureSnapshot(sourceInstance);
        CaptureSnapshot(targetInstance);

        try
        {
            if (targetColumn == 0)
            {
                if (sourceInstance is null)
                {
                    return;
                }

                var updated = sourceInstance.ActivePackageIds
                    .Where(id => !selectedSet.Contains(id))
                    .ToList();
                if (!ActiveIdsEqual(sourceInstance.ActivePackageIds, updated))
                {
                    InstanceStore.StageActiveMods(sourceInstance, updated);
                    changed = true;
                }
            }
            else
            {
                if (targetInstance is null)
                {
                    return;
                }

                var targetOriginal = targetInstance.ActivePackageIds.ToList();
                var sameInstance = sourceInstance is not null &&
                    string.Equals(
                        sourceInstance.DirectoryPath,
                        targetInstance.DirectoryPath,
                        StringComparison.OrdinalIgnoreCase
                    );

                if (sourceInstance is not null && sameInstance)
                {
                    var updated = ModListOperations.InsertSelection(sourceInstance.ActivePackageIds, selectedIds, targetIndex);
                    if (!ActiveIdsEqual(targetOriginal, updated))
                    {
                        InstanceStore.StageActiveMods(targetInstance, updated);
                        changed = true;
                    }
                }
                else
                {
                    if (sourceInstance is not null)
                    {
                        var sourceUpdated = sourceInstance.ActivePackageIds
                            .Where(id => !selectedSet.Contains(id))
                            .ToList();
                        if (!ActiveIdsEqual(sourceInstance.ActivePackageIds, sourceUpdated))
                        {
                            InstanceStore.StageActiveMods(sourceInstance, sourceUpdated);
                            changed = true;
                        }
                    }

                    var targetUpdated = ModListOperations.InsertSelection(targetOriginal, selectedIds, targetIndex);
                    if (!ActiveIdsEqual(targetOriginal, targetUpdated))
                    {
                        InstanceStore.StageActiveMods(targetInstance, targetUpdated);
                        changed = true;
                    }
                }
            }
        }
        catch
        {
        }

        if (changed)
        {
            if (targetColumn == 0 && sourceInstance is not null)
                MoveInactiveIdsToEnd(selectedIds, sourceInstance);
            PushUndo(undoSnapshots, selectedIds, payload.SourceColumn, targetColumn);
            _selectionAnchorList = null;
            _selectionAnchorIndex = -1;
            RefreshManager(false);
            Dispatcher.UIThread.Post(() => SelectMovedMods(targetColumn, selectedIds, savedTargetOffset));
        }
    }

    private void MoveInactiveIdsToEnd(IEnumerable<string> ids, ManagedInstance instance)
    {
        SaveInactiveModOrder(instance, ModListOperations.MoveIdsToEnd(instance.InactiveModOrder, ids));
    }

    private static bool ActiveIdsEqual(
        IReadOnlyList<string> first,
        IReadOnlyList<string> second
    )
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        for (var i = 0; i < first.Count; i++)
        {
            if (!string.Equals(first[i], second[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private sealed class ModSearchState
    {
        public string Query = string.Empty;
        public int FieldIndex;
        public int SourceIndex;
        public bool HideUnmatched = true;
    }
    private sealed record DragPayload(int SourceColumn, List<ModInfo> Mods, CategoryHeaderRow? DraggedHeader = null);

    private async void OnModpack1Click(object? sender, RoutedEventArgs e)
    {
        await OpenModpacksAsync(0);
    }

    private async void OnModpack2Click(object? sender, RoutedEventArgs e)
    {
        await OpenModpacksAsync(1);
    }

    private async void OnAutoSort1Click(object? sender, RoutedEventArgs e)
    {
        await OpenAutoSortAsync(0);
    }

    private async void OnAutoSort2Click(object? sender, RoutedEventArgs e)
    {
        await OpenAutoSortAsync(1);
    }

    private async Task OpenAutoSortAsync(int paneIndex)
    {
        var instance = GetSelectedInstance(paneIndex);
        if (instance is null || instance.IsDamaged)
        {
            return;
        }

        var column = paneIndex + 1;
        ModInfo? ResolveInstalled(string packageId)
        {
            var mod = SelectModForInstance(packageId, instance);
            return mod is not null && ModVisibility.IsVisible(mod, instance) ? mod : null;
        }

        var visibleInstalled = _allMods
            .Where(mod => ModVisibility.IsVisible(mod, instance))
            .ToList();
        AutoSortScanSnapshot ScanCurrent(AutoSortScanOptions options)
        {
            var activeMods = ApplySteamCmdFilter(ResolveActive(instance), instance);
            var scan = AutoSortPrerequisites.Scan(
                activeMods,
                ResolveInstalled,
                visibleInstalled,
                options.ConfirmedFuzzyDeps
            );
            var coreItems = AutoSortPrerequisites.ScanCorePrerequisites(activeMods, _config.Language);
            var rulesResult = AutoSortPrerequisites.CollectSortRules(
                activeMods,
                _config.Language,
                CommunityRulesCache.Shared.LoadLocal(),
                options.UseCommunityRules,
                options.CycleResolutions
            );
            var sortPlan = AutoSortPrerequisites.BuildTopologicalOrder(
                instance.ActivePackageIds,
                activeMods,
                rulesResult
            );
            return new AutoSortScanSnapshot(scan, coreItems, rulesResult, sortPlan);
        }

        void EnablePrerequisites(IReadOnlyList<string> selectedIds)
        {
            if (selectedIds.Count == 0)
            {
                return;
            }

            var currentActive = ApplySteamCmdFilter(ResolveActive(instance), instance);
            var updatedOrder = AutoSortPrerequisites.InsertPrerequisites(
                instance.ActivePackageIds,
                selectedIds,
                currentActive,
                ResolveInstalled,
                visibleInstalled
            );
            if (ActiveIdsEqual(instance.ActivePackageIds, updatedOrder))
            {
                return;
            }

            var addedIds = selectedIds.ToList();
            var snapshots = new List<InstanceSnapshot>
            {
                new(instance.FolderName, instance.ActivePackageIds.ToList())
            };
            try
            {
                InstanceStore.StageActiveMods(instance, updatedOrder);
                PushUndo(snapshots, addedIds, column, column);
                RefreshManager(false);
                Dispatcher.UIThread.Post(() => SelectMovedMods(column, addedIds));
            }
            catch (Exception exception)
            {
                AppLog.Error("apply auto sort prerequisites", exception);
            }
        }

        void ApplyCoreOrder(IReadOnlySet<string> selectedCoreIds)
        {
            if (selectedCoreIds.Count == 0)
            {
                return;
            }

            var currentActive = ApplySteamCmdFilter(ResolveActive(instance), instance);
            var updatedOrder = AutoSortPrerequisites.ApplyCorePrerequisitesOrder(
                instance.ActivePackageIds,
                currentActive,
                selectedCoreIds,
                _config.Language
            );
            if (ActiveIdsEqual(instance.ActivePackageIds, updatedOrder))
            {
                return;
            }

            var movedIds = selectedCoreIds.ToList();
            var snapshots = new List<InstanceSnapshot>
            {
                new(instance.FolderName, instance.ActivePackageIds.ToList())
            };
            try
            {
                InstanceStore.StageActiveMods(instance, updatedOrder);
                PushUndo(snapshots, movedIds, column, column);
                RefreshManager(false);
                Dispatcher.UIThread.Post(() => SelectMovedMods(column, movedIds));
            }
            catch (Exception exception)
            {
                AppLog.Error("apply auto sort core prerequisites", exception);
            }
        }

        void DisableConflictingMods(IReadOnlyList<string> removeIds)
        {
            if (removeIds.Count == 0)
            {
                return;
            }

            var removeSet = new HashSet<string>(removeIds, StringComparer.OrdinalIgnoreCase);
            var updatedOrder = instance.ActivePackageIds
                .Where(id => !removeSet.Contains(id))
                .ToList();
            if (ActiveIdsEqual(instance.ActivePackageIds, updatedOrder))
            {
                return;
            }

            var snapshots = new List<InstanceSnapshot>
            {
                new(instance.FolderName, instance.ActivePackageIds.ToList())
            };
            try
            {
                InstanceStore.StageActiveMods(instance, updatedOrder);
                MoveInactiveIdsToEnd(removeIds, instance);
                PushUndo(snapshots, removeIds.ToList(), column, 0);
                RefreshManager(false);
            }
            catch (Exception exception)
            {
                AppLog.Error("disable conflicting mods in auto sort", exception);
            }
        }

        void ApplySortedOrder(IReadOnlyList<string> orderedIds)
        {
            if (orderedIds.Count == 0 || ActiveIdsEqual(instance.ActivePackageIds, orderedIds))
            {
                return;
            }

            var snapshots = new List<InstanceSnapshot>
            {
                new(instance.FolderName, instance.ActivePackageIds.ToList())
            };
            try
            {
                InstanceStore.StageActiveMods(instance, orderedIds.ToList());
                PushUndo(snapshots, new List<string>(), column, column);
                RefreshManager(false);
            }
            catch (Exception exception)
            {
                AppLog.Error("apply auto sort topological order", exception);
            }
        }

        var window = new AutoSortWindow(
            ScanCurrent,
            EnablePrerequisites,
            DisableConflictingMods,
            ApplyCoreOrder,
            ApplySortedOrder,
            _config.Language
        );
        await window.ShowDialog(this);
    }

    private bool _modpackPageOpen;

    // The 合集 browser is a page of this window, not a second window.
    private async Task<ModpackInstallResult?> ShowModpackPageAsync(ModpackWindow page)
    {
        var host = Find<ContentControl>("ModpackPageHost");
        Find<Grid>("ListPage").IsVisible = false;
        _modpackPageOpen = true;
        host.Content = page;
        host.IsVisible = true;
        Title = AppTitle + " - " + Localization.ModpacksTitle(_config.Language);
        await page.StartAsync();
        return await page.Completion;
    }

    private void LeaveModpackPage()
    {
        if (!_modpackPageOpen) return;
        _modpackPageOpen = false;
        var host = Find<ContentControl>("ModpackPageHost");
        host.IsVisible = false;
        host.Content = null;
        Find<Grid>("ListPage").IsVisible = true;
        Title = AppTitle;
    }

    // On the 合集 page the window's ✕ goes back instead of quitting.
    private bool TryLeaveModpackPage()
    {
        if (!_modpackPageOpen) return false;
        if (Find<ContentControl>("ModpackPageHost").Content is ModpackWindow page && !page.TryClose())
        {
            return true;
        }

        LeaveModpackPage();
        return true;
    }

    private async Task OpenModpacksAsync(int column)
    {
        if (_packRoot is null ||
            _gameInstallation is null ||
            !_gameInstallation.IsValid)
        {
            ShowToast(Localization.ModpackNeedsGame(_config.Language));
            return;
        }

        var currentInstance = GetSelectedInstance(column);
        var page = new ModpackWindow(
            _config,
            _gameInstallation,
            _packRoot,
            currentInstance
        );
        var result = await ShowModpackPageAsync(page);
        LeaveModpackPage();
        if (page.ConfigApplied && currentInstance is not null)
        {
            if (_gameInstallation is not null)
            {
                await LoadModsAsync(_gameInstallation);
            }

            ReloadInstances(currentInstance.FolderName, column);
            ShowToast(Localization.SyncConfigDone(_config.Language));
        }

        if (result is null)
        {
            return;
        }

        try
        {
            var installTask = ModpackInstallTaskStore.Load(_packRoot, result.Id, result.Revision);
            if (installTask is not null)
            {
                installTask.CurrentStep = "commit";
                installTask.CurrentStatus = "Creating instance";
                ModpackInstallTaskStore.Save(_packRoot, installTask);
            }
            var created = await Task.Run(() => ModpackInstanceInstaller.Create(_packRoot, _gameVersion, result));
            if (installTask is not null)
            {
                installTask.CurrentStep = "complete";
                installTask.CompletedSteps = installTask.CompletedSteps.Append("commit").Append("complete").Distinct().ToArray();
                installTask.CurrentStatus = "Complete";
                ModpackInstallTaskStore.Save(_packRoot, installTask);
                FileTransactions.TryDeleteDirectory(ModpackInstallTaskStore.GetDirectory(_packRoot, result.Id, result.Revision));
            }
            if (_gameInstallation is not null)
            {
                await LoadModsAsync(_gameInstallation);
            }

            ReloadInstances(created.FolderName, column);
            SaveProfileSelection();
            _lastEnableColumn = column + 1;
            UpdateEnableTargetBorders();
            ClearUndoHistory();
            var pending = result.UnresolvedWorkshopCount;
            var missingCount = (column == 0 ? _missingMods1 : _missingMods2).Count;
            var skipped = result.SkippedStages;
            var hasSkipped = skipped is { Count: > 0 };
            var completion = new CompletionWindow(
                hasSkipped
                    ? Localization.CompletionTitleWithSkipped(_config.Language)
                    : Localization.CompletionTitle(_config.Language),
                pending > 0
                    ? Localization.ModpackCreatedPending(
                        _config.Language,
                        result.Name,
                        result.PackageIds.Count,
                        pending
                    )
                    : Localization.ModpackCreated(
                        _config.Language,
                        result.Name,
                        result.PackageIds.Count
                    ),
                pending > 0 || missingCount > 0 ? Localization.ViewMissingMods(_config.Language) : null,
                Localization.OpenInstanceFolder(_config.Language),
                Localization.CloseButton(_config.Language),
                hasSkipped ? Localization.ModpackSkippedStagesHeader(_config.Language, skipped!.Count) : null,
                skipped
            );
            var choice = await completion.ShowDialog<CompletionChoice>(this);
            if (choice == CompletionChoice.MissingMods)
            {
                await ShowMissingModsAsync(column);
            }
            else if (choice == CompletionChoice.OpenFolder)
            {
                InstanceStore.OpenFolder(created.DirectoryPath);
            }
        }
        catch (Exception exception)
        {
            AppLog.Error("Create installed modpack instance", exception);
            ShowToast(Localization.ModpackCreateFailed(_config.Language));
        }
    }

    private void OnInstanceActionsClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        var column = ReferenceEquals(button, _instanceActionButton1) ? 0 : 1;
        var selected = GetSelectedInstance(column);
        var language = _config.Language;
        var hasPackRoot = _packRoot is not null;
        var hasInstance = hasPackRoot && selected is not null;

        var flyout = new MenuFlyout();
        if (selected?.IsDamaged == true)
        {
            flyout.Items.Add(new MenuItem { Header = "⚠ " + selected.LoadError, IsEnabled = false });
            flyout.Items.Add(CreateMenuItem(Localization.OpenInstance(language), true, () => OpenInstance(column)));
            flyout.Items.Add(CreateMenuItem(Localization.OpenSaves(language), true, () => OpenSaves(column)));
            flyout.Items.Add(CreateMenuItem(Localization.ImportInstance(language), hasPackRoot, () => _ = ImportInstancesAsync(column)));
            if (!selected.IsOfficial)
                flyout.Items.Add(CreateMenuItem(Localization.DeleteInstance(language), true, () => _ = DeleteInstanceAsync(column)));
            flyout.ShowAt(button);
            return;
        }
        if (selected is null || selected.IsScratch)
        {
            flyout.Items.Add(CreateMenuItem(
                Localization.NewInstance(language),
                hasPackRoot,
                () => _ = CreateInstanceAsync(column)
            ));
            flyout.Items.Add(CreateMenuItem(
                Localization.ImportInstance(language),
                hasPackRoot,
                () => _ = ImportInstancesAsync(column)
            ));
            flyout.ShowAt(button);
            return;
        }

        if (selected.IsOfficial)
        {
            var hasOfficialPath = Directory.Exists(selected.ConfigDirectoryPath);
            flyout.Items.Add(CreateConfigFolderMenuItem(column));
            flyout.Items.Add(CreateMenuItem(
                Localization.CopyInstance(language),
                hasOfficialPath,
                () => _ = CopyInstanceAsync(column)
            ));
            flyout.Items.Add(CreateExportMenuItem(column, hasOfficialPath));
            flyout.Items.Add(CreateMenuItem(
                Localization.ImportInstance(language),
                hasPackRoot,
                () => _ = ImportInstancesAsync(column)
            ));
            flyout.Items.Add(CreateMenuItem(
                Localization.UploadInstance(language),
                hasOfficialPath,
                () => _ = ExportInstanceAsync(column)
            ));
            flyout.Items.Add(CreateMenuItem(
                Localization.OpenInstance(language),
                hasOfficialPath,
                () => OpenInstance(column)
            ));
            flyout.Items.Add(CreateMenuItem(
                Localization.OpenSaves(language),
                hasOfficialPath,
                () => OpenSaves(column)
            ));
            flyout.ShowAt(button);
            return;
        }

        flyout.Items.Add(CreateMenuItem(Localization.NewInstance(language), hasPackRoot,
            () => _ = CreateInstanceAsync(column)));
        flyout.Items.Add(CreateMenuItem(Localization.CopyInstance(language), hasInstance,
            () => _ = CopyInstanceAsync(column)));
        flyout.Items.Add(CreateMenuItem(Localization.RenameInstance(language), hasInstance,
            () => _ = RenameInstanceAsync(column)));
        flyout.Items.Add(CreateMenuItem(Localization.DeleteInstance(language), hasInstance,
            () => _ = DeleteInstanceAsync(column)));
        flyout.Items.Add(CreateExportMenuItem(column, hasInstance));
        flyout.Items.Add(CreateMenuItem(Localization.ImportInstance(language), hasPackRoot,
            () => _ = ImportInstancesAsync(column)));
        flyout.Items.Add(CreateMenuItem(Localization.UploadInstance(language), hasInstance,
            () => _ = ExportInstanceAsync(column)));
        flyout.Items.Add(CreateMenuItem(Localization.OpenInstance(language), hasInstance,
            () => OpenInstance(column)));
        flyout.Items.Add(CreateMenuItem(Localization.OpenSaves(language), hasInstance,
            () => OpenSaves(column)));

        flyout.ShowAt(button);
    }

    private static MenuItem CreateMenuItem(string header, bool enabled, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = enabled
        };
        item.Click += (_, _) => action();
        return item;
    }

    private MenuItem CreateExportMenuItem(int column, bool enabled)
    {
        var language = _config.Language;
        var item = new MenuItem
        {
            Header = Localization.ExportInstance(language),
            IsEnabled = enabled
        };
        item.Items.Add(CreateMenuItem(
            Localization.ExportRml(language),
            enabled,
            () => _ = ExportProfileAsync(column, true)
        ));
        item.Items.Add(CreateMenuItem(
            Localization.ExportXml(language),
            enabled,
            () => _ = ExportProfileAsync(column, false)
        ));
        item.Items.Add(CreateMenuItem(
            Localization.OpenExportFolder(language),
            enabled,
            OpenExportFolder
        ));
        return item;
    }

    private void OpenExportFolder()
    {
        if (_packRoot is null)
        {
            return;
        }

        var path = Path.Combine(_packRoot, "Output profile");
        Directory.CreateDirectory(path);
        InstanceStore.OpenFolder(path);
    }

    private MenuItem CreateConfigFolderMenuItem(int column)
    {
        var language = _config.Language;
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            MinWidth = 180
        };
        header.Children.Add(new TextBlock
        {
            Text = Localization.ModifyConfigFolder(language),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        });

        var icon = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderBrush = TextBrush,
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        icon.Child = new TextBlock
        {
            Text = "!",
            FontSize = 11,
            Foreground = TextBrush,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        ToolTip.SetTip(
            icon,
            CreateConfigTooltip(Localization.ConfigFolderTooltip(language))
        );
        Grid.SetColumn(icon, 1);
        header.Children.Add(icon);

        var item = new MenuItem
        {
            Header = header
        };
        item.Click += (_, _) => _ = ChangeOfficialConfigFolderAsync(column);
        return item;
    }

    private ManagedInstance? GetSelectedInstance(int column)
    {
        var comboBox = column == 0 ? _instanceCombo1 : _instanceCombo2;
        var index = comboBox.SelectedIndex;
        return index >= 0 && index < _instances.Count ? _instances[index] : null;
    }

    private string? GetSelectedInstanceFolder(int column)
    {
        return GetSelectedInstance(column)?.FolderName;
    }

    private void ReloadInstances(string? selectFolder, int selectColumn)
    {
        if (_packRoot is null)
        {
            return;
        }

        var current1 = GetSelectedInstanceFolder(0);
        var current2 = GetSelectedInstanceFolder(1);
        _instances = BuildInstances(InstanceStore.Discover(_packRoot));
        var folders = _instances.Select(instance => instance.FolderName).ToList();
        var normalFolders = _instances
            .Where(instance => !instance.IsOfficial && !instance.IsScratch)
            .Select(instance => instance.FolderName)
            .ToList();
        var names = _instances.Select(instance => instance.DisplayName).ToList();

        var target1 = current1;
        var target2 = current2;
        if (selectColumn == 0)
        {
            target1 = selectFolder;
        }
        else if (selectColumn == 1)
        {
            target2 = selectFolder;
        }

        if (target1 is not null && !folders.Contains(target1))
        {
            target1 = null;
        }
        if (target2 is not null && !folders.Contains(target2))
        {
            target2 = null;
        }
        if (target1 is null && selectColumn <= 0)
        {
            target1 = normalFolders.FirstOrDefault() ?? folders.FirstOrDefault();
        }
        if (target2 is null && selectColumn == 1)
        {
            target2 = normalFolders.FirstOrDefault() ?? folders.FirstOrDefault();
        }


        var index1 = target1 is null ? -1 : folders.IndexOf(target1);
        var index2 = target2 is null ? -1 : folders.IndexOf(target2);

        _updatingInstances = true;
        SetInstanceNames(names);
        _instanceCombo1.SelectedIndex = index1;
        _instanceCombo2.SelectedIndex = index2;
        _updatingInstances = false;
        _lastInstanceIndex1 = index1;
        _lastInstanceIndex2 = index2;

        RefreshManager(true);
    }

    private async Task CreateInstanceAsync(int column)
    {
        if (_packRoot is null)
        {
            return;
        }

        try
        {
            var source = GetSelectedInstance(column);
            var initialMods = source?.IsScratch == true
                ? source.ActivePackageIds.ToList()
                : ModListOperations.DefaultNewInstanceMods(_allMods);
            var created = await Task.Run(() =>
                InstanceStore.CreateNew(
                    _packRoot,
                    source,
                    _gameVersion,
                    initialMods
                )
            );
            if (source?.IsScratch == true)
            {
                _scratchActiveIds.Clear();
            }

            ReloadInstances(created.FolderName, column);
            ClearUndoHistory();
        }
        catch
        {
        }
    }

    private async Task CopyInstanceAsync(int column)
    {
        if (_packRoot is null)
        {
            return;
        }

        var source = GetSelectedInstance(column);
        if (source is null)
        {
            return;
        }

        try
        {
            var copied = await Task.Run(() => source.IsOfficial
                ? InstanceStore.CopyOfficial(_packRoot, source)
                : InstanceStore.CopyInstance(_packRoot, source, _gameVersion));
            ReloadInstances(copied.FolderName, column);
            ClearUndoHistory();
        }
        catch
        {
        }
    }

    private async Task RenameInstanceAsync(int column)
    {
        var instance = GetSelectedInstance(column);
        if (instance is null || instance.IsOfficial)
        {
            return;
        }

        var language = _config.Language;
        var dialog = new RenameWindow(
            instance.DisplayName,
            Localization.RenameInstance(language),
            Localization.CancelButton(language)
        );
        var name = await dialog.ShowDialog<string?>(this);
        if (name is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => InstanceStore.RenameInstance(instance, name));
            ReloadInstances(instance.FolderName, column);
        }
        catch
        {
        }
    }

    private async Task DeleteInstanceAsync(int column)
    {
        if (_packRoot is null)
        {
            return;
        }

        var instance = GetSelectedInstance(column);
        if (instance is null || instance.IsOfficial)
        {
            return;
        }

        var language = _config.Language;
        var confirm = new ConfirmWindow(
            Localization.DeleteConfirmMessage(language, instance.FolderName),
            Localization.DeleteButton(language),
            Localization.CancelButton(language)
        );
        var confirmed = await confirm.ShowDialog<bool>(this);
        if (!confirmed)
        {
            return;
        }

        var replacement = GetNextOrPreviousFolder(instance.FolderName);

        try
        {
            await Task.Run(() => InstanceStore.DeleteInstance(instance));
            ReloadInstancesAfterDelete(instance.FolderName, replacement, column);
            ClearUndoHistory();
        }
        catch
        {
        }
    }

    private string? GetNextOrPreviousFolder(string folderName)
    {
        var index = _instances.FindIndex(instance =>
            instance.FolderName.Equals(folderName, StringComparison.OrdinalIgnoreCase)
        );
        if (index < 0)
        {
            return null;
        }

        for (var i = index + 1; i < _instances.Count; i++)
        {
            if (!_instances[i].IsOfficial)
            {
                return _instances[i].FolderName;
            }
        }

        for (var i = index - 1; i >= 0; i--)
        {
            if (!_instances[i].IsOfficial)
            {
                return _instances[i].FolderName;
            }
        }

        return null;
    }

    private void ReloadInstancesAfterDelete(
        string deletedFolder,
        string? replacementFolder,
        int deletedColumn
    )
    {
        if (_packRoot is null)
        {
            return;
        }

        var current1 = GetSelectedInstanceFolder(0);
        var current2 = GetSelectedInstanceFolder(1);
        if (string.Equals(current1, deletedFolder, StringComparison.OrdinalIgnoreCase))
        {
            current1 = replacementFolder;
        }
        if (string.Equals(current2, deletedFolder, StringComparison.OrdinalIgnoreCase))
        {
            current2 = replacementFolder;
        }
        if (deletedColumn == 0)
        {
            current1 = replacementFolder;
        }
        else
        {
            current2 = replacementFolder;
        }

        _instances = BuildInstances(InstanceStore.Discover(_packRoot));
        var folders = _instances.Select(instance => instance.FolderName).ToList();
        var names = _instances.Select(instance => instance.DisplayName).ToList();

        if (current1 is not null && !folders.Contains(current1))
        {
            current1 = null;
        }
        if (current2 is not null && !folders.Contains(current2))
        {
            current2 = null;
        }

        var index1 = current1 is null ? -1 : folders.IndexOf(current1);
        var index2 = current2 is null ? -1 : folders.IndexOf(current2);

        _updatingInstances = true;
        SetInstanceNames(names);
        _instanceCombo1.SelectedIndex = index1;
        _instanceCombo2.SelectedIndex = index2;
        _updatingInstances = false;
        _lastInstanceIndex1 = index1;
        _lastInstanceIndex2 = index2;

        RefreshManager(true);
    }

    private async Task ExportProfileAsync(int column, bool rml)
    {
        if (_packRoot is null)
        {
            return;
        }

        var instance = GetSelectedInstance(column);
        if (instance is null)
        {
            return;
        }

        try
        {
            var activeIds = instance.ActivePackageIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToList();
            var entries = activeIds
                .Select(id =>
                {
                    var mod = SelectModForInstance(id, instance);
                    return (Id: id, Name: mod?.Name ?? id, SteamId: ExportSteamId(mod, id));
                })
                .ToList();

            var outputDirectory = Path.Combine(_packRoot, "Output profile");
            Directory.CreateDirectory(outputDirectory);
            var displayName = string.IsNullOrWhiteSpace(instance.DisplayName)
                ? instance.FolderName
                : instance.DisplayName;
            var invalid = Path.GetInvalidFileNameChars();
            var safeName = new string(displayName
                .Select(character => invalid.Contains(character) ? '_' : character)
                .ToArray()).Trim();
            if (safeName.Length == 0)
            {
                safeName = instance.FolderName;
            }

            var path = Path.Combine(outputDirectory, safeName + (rml ? ".rml" : ".xml"));
            var version = !string.IsNullOrWhiteSpace(instance.GameVersion)
                ? instance.GameVersion
                : _gameVersion ?? string.Empty;
            var knownExpansions = instance.KnownExpansions.Count > 0
                ? instance.KnownExpansions.ToList()
                : activeIds
                    .Where(id => id.StartsWith("ludeon.rimworld", StringComparison.OrdinalIgnoreCase))
                    .ToList();

            await Task.Run(() =>
            {
                if (rml)
                {
                    WriteRmlProfile(path, version, entries);
                }
                else
                {
                    WriteXmlProfile(path, version, activeIds, knownExpansions);
                }
            });
            ShowToast(Localization.ExportProfileDone(_config.Language, path));
        }
        catch (Exception exception)
        {
            AppLog.Error("Export profile: " + instance.FolderName, exception);
            ShowToast(exception.Message);
        }
    }

    private static ulong ExportSteamId(ModInfo? mod, string packageId)
    {
        var workshopId = mod is null ? null : GetWorkshopId(mod);
        if (workshopId is not null)
        {
            return workshopId.Value;
        }

        return packageId.ToLowerInvariant() switch
        {
            "ludeon.rimworld.royalty" => 1149640,
            "ludeon.rimworld.ideology" => 1392840,
            "ludeon.rimworld.biotech" => 1826140,
            "ludeon.rimworld.anomaly" => 2380740,
            "ludeon.rimworld.odyssey" => 3022790,
            _ => 0
        };
    }

    private static void WriteRmlProfile(
        string path,
        string version,
        IReadOnlyList<(string Id, string Name, ulong SteamId)> entries
    )
    {
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("savedModList",
                new XElement("meta",
                    new XElement("gameVersion", version),
                    new XElement("modIds", entries.Select(entry =>
                        new XElement("li", entry.Id))),
                    new XElement("modSteamIds", entries.Select(entry =>
                        new XElement("li", entry.SteamId))),
                    new XElement("modNames", entries.Select(entry =>
                        new XElement("li", entry.Name)))),
                new XElement("modList",
                    new XElement("ids", entries.Select(entry =>
                        new XElement("li", entry.Id))),
                    new XElement("names", entries.Select(entry =>
                        new XElement("li", entry.Name)))))
        );
        document.Save(path);
    }

    private static void WriteXmlProfile(
        string path,
        string version,
        IReadOnlyList<string> activeIds,
        IReadOnlyList<string> knownExpansions
    )
    {
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("ModsConfigData",
                new XElement("version", version),
                new XElement("activeMods", activeIds.Select(id =>
                    new XElement("li", id))),
                new XElement("knownExpansions", knownExpansions.Select(id =>
                    new XElement("li", id))))
        );
        document.Save(path);
    }

    private async Task ExportInstanceAsync(int column)
    {
        if (_packRoot is null)
        {
            return;
        }

        var instance = GetSelectedInstance(column);
        if (instance is null)
        {
            return;
        }

        try
        {
            var export = await Task.Run(() =>
                ModpackRepoExporter.Prepare(
                    _packRoot,
                    instance,
                    packageId => SelectModForExport(packageId, instance)
                )
            );
            var window = new ExportCollectionWindow(
                export,
                _gameInstallation?.GamePath,
                _config.Language,
                _config.ModpackIndexUrl,
                instance,
                progress => Task.Run(() =>
                    ModpackRepoExporter.MaterializeLocalMods(
                        export.RepoPath,
                        instance,
                        packageId => SelectModForExport(packageId, instance),
                        progress,
                        _config.Language
                    )),
                _config
            );
            await window.ShowDialog(this);
        }
        catch (Exception exception)
        {
            AppLog.Error("Export instance: " + instance.FolderName, exception);
            ShowToast(Localization.ExportCollectionFailed(
                _config.Language,
                exception.Message
            ));
        }
    }

    private async Task ImportInstancesAsync(int column)
    {
        if (_packRoot is null)
        {
            return;
        }

        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                return;
            }

            var inputFolder = Path.Combine(_packRoot, "Input profile");
            Directory.CreateDirectory(inputFolder);
            var startLocation = await storage.TryGetFolderFromPathAsync(inputFolder);
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                SuggestedStartLocation = startLocation,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Profiles and saves")
                    {
                        Patterns = new[] { "*.xml", "*.rml", "*.json", "*.rws", "*.zip" }
                    }
                }
            });
            if (files.Count == 0)
            {
                return;
            }

            var file = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(file) ||
                !InstanceStore.IsSupportedImportFile(file))
            {
                return;
            }

            var isArchive = Path.GetExtension(file).Equals(
                ".zip",
                StringComparison.OrdinalIgnoreCase
            );
            var target = GetSelectedInstance(column);
            if (target?.IsScratch == true)
            {
                target = null;
            }
            if (target is null)
            {
                var imported = isArchive
                    ? await Task.Run(() => InstanceStore.ImportArchiveNew(_packRoot, file))
                    : await Task.Run(() =>
                        InstanceStore.ImportFileNew(_packRoot, file, _gameVersion)
                    );
                if (imported is null)
                {
                    return;
                }

                ReloadInstances(imported.FolderName, column);
                ClearUndoHistory();
                return;
            }

            var language = _config.Language;
            var canOverwrite = !target.IsOfficial ||
                Directory.Exists(target.ConfigDirectoryPath);
            var modeWindow = new ImportModeWindow(
                Localization.Overwrite(language),
                Localization.NewInstance(language),
                canOverwrite
            );
            var mode = await modeWindow.ShowDialog<ImportMode?>(this);
            if (mode is null)
            {
                return;
            }

            if (mode == ImportMode.New)
            {
                var imported = isArchive
                    ? await Task.Run(() => InstanceStore.ImportArchiveNew(_packRoot, file))
                    : await Task.Run(() =>
                        InstanceStore.ImportFileNew(_packRoot, file, _gameVersion)
                    );
                if (imported is null)
                {
                    return;
                }

                ReloadInstances(imported.FolderName, column);
                ClearUndoHistory();
                return;
            }

            if (target is null)
            {
                return;
            }

            var confirm = new ConfirmWindow(
                isArchive
                    ? Localization.OverwriteArchiveConfirmMessage(language, target.DisplayName)
                    : Localization.OverwriteConfirmMessage(language, target.DisplayName),
                Localization.Overwrite(language),
                Localization.CancelButton(language)
            );
            var confirmed = await confirm.ShowDialog<bool>(this);
            if (!confirmed)
            {
                return;
            }

            var overwritten = target.IsOfficial
                ? await Task.Run(() =>
                    InstanceStore.ImportOfficialOverwrite(target, file, _gameVersion)
                )
                : isArchive
                    ? await Task.Run(() => InstanceStore.ImportArchiveOverwrite(target, file))
                    : await Task.Run(() =>
                        InstanceStore.ImportFileOverwrite(target, file, _gameVersion)
                    );
            if (overwritten)
            {
                ReloadInstances(target.FolderName, column);
                ClearUndoHistory();
            }
        }
        catch
        {
        }
    }

    private void OpenInstance(int column)
    {
        var instance = GetSelectedInstance(column);
        if (instance is null)
        {
            return;
        }

        try
        {
            InstanceStore.OpenInstance(instance);
        }
        catch
        {
        }
    }

    private void OpenSaves(int column)
    {
        var instance = GetSelectedInstance(column);
        if (instance is null)
        {
            return;
        }

        try
        {
            InstanceStore.OpenSaves(instance);
        }
        catch
        {
        }
    }

    private string? _previewPath;
    private int _previewVersion;
    private bool _windowClosed;

    private async void ShowDetails(ModInfo? mod)
    {
        UpdatePrerequisitesDetails(mod);
        var detailsPane = Find<Grid>("DetailsPane");
        detailsPane.IsVisible = mod is not null;
        // Empty pane must not leave a scrollbar track behind.
        Find<ScrollViewer>("DetailsScroll").VerticalScrollBarVisibility =
            mod is null ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        if (mod is null)
        {
            _detailMod = null;
            _noteAliasBox.Text = string.Empty;
            _noteCategoryBox.Text = string.Empty;
            _nameValue.Text = string.Empty;
            _authorValue.Text = string.Empty;
            _pathValue.Text = string.Empty;
            _packageValue.Text = string.Empty;
            _descriptionValue.Text = string.Empty;
            _previewVersion++;
            _previewPath = null;
            _previewImage.Source = null;
            _previewBitmap?.Dispose();
            _previewBitmap = null;
            return;
        }

        _nameValue.Text = mod.Name;
        FlushNoteEdits();
        if (!ReferenceEquals(_detailMod, mod))
        {
            _detailMod = mod;
            var note = ModNoteStore.Get(_packRoot, mod.PackageId);
            _noteAliasBox.Text = note?.Alias ?? string.Empty;
            _noteCategoryBox.Text = note?.Category ?? string.Empty;
        }
        _authorValue.Text = mod.Author;
        _pathValue.Text = UpperDrive(mod.Path);
        _packageValue.Text = mod.PackageId;
        _descriptionValue.Text = string.IsNullOrWhiteSpace(mod.Description)
            ? ModCatalog.ReadDescription(mod.Path)
            : mod.Description;

        var previewPath = mod.PreviewPath ?? ModCatalog.FindPreview(mod.Path);
        if (_previewPath == previewPath) return;
        _previewPath = previewPath;
        var version = ++_previewVersion;
        _previewImage.Source = null;
        _previewBitmap?.Dispose();
        _previewBitmap = null;
        if (string.IsNullOrWhiteSpace(previewPath))
        {
            return;
        }

        try
        {
            var path = previewPath;
            var width = Math.Clamp((int)(_previewImage.Bounds.Width * RenderScaling), 256, 1024);
            var bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, width);
            });
            if (_windowClosed || version != _previewVersion)
            {
                bitmap.Dispose();
                return;
            }
            _previewBitmap = bitmap;
            _previewImage.Source = _previewBitmap;
        }
        catch (Exception exception)
        {
            AppLog.Error("Load preview: " + previewPath, exception);
            if (version == _previewVersion) _previewPath = null;
        }
    }

    internal static string RequiredModName(ModInfo mod, string id, IReadOnlyDictionary<string, ModInfo> installed) =>
        installed.TryGetValue(id, out var requirement) ? requirement.Name : mod.ModDependencyNames.GetValueOrDefault(id) ?? id;

    private void SetFieldValid(bool valid)
    {
        if (valid)
        {
            _pathField.Classes.Remove("invalid");
        }
        else
        {
            _pathField.Classes.Add("invalid");
        }

        _pathBox.Foreground = valid ? TextBrush : Brushes.White;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (TryLeaveModpackPage())
        {
            e.Cancel = true;
            return;
        }

        if (!_closeApproved && InstanceStore.HasPendingMods)
        {
            e.Cancel = true;
            if (await ResolvePendingChangesAsync())
            {
                _closeApproved = true;
                Close();
            }
            return;
        }
        _launchCancellation?.Cancel();
        _launchCancellation?.Dispose();
        _launchCancellation = null;
        CancelProblemTooltipClose();
        foreach (var timer in _searchTimers.Values) timer.Stop();
        _windowClosed = true;
        _previewVersion++;
        _previewImage.Source = null;
        _previewBitmap?.Dispose();
        _previewBitmap = null;
        CloseProblemTooltip();
        _config.GamePath = _pathBox.Text ?? string.Empty;
        _config.ProfileFolder1 = GetSelectedInstanceFolder(0);
        _config.ProfileFolder2 = GetSelectedInstanceFolder(1);
        _config.Save();
    }
}
