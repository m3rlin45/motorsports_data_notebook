using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.VisualTree;
using InfernoAnalyzer.App.Controls;
using InfernoAnalyzer.App.ViewModels;
using InfernoAnalyzer.App.Views;

namespace InfernoAnalyzer.App;

public partial class MainWindow : Window
{
    private readonly TabViewLocator _views;
    private readonly KeyModifiers _cmd;
    private ProfileWindow? _profileWindow;
    private NativeMenu? _recentMenu;
    private NativeMenu? _viewMenu;
    private bool _closeConfirmed;
    private bool _titleBarHooked;

    private const double CaptionButtonsWidth = 144;

    public MainWindow()
        : this(new MainWindowViewModel())
    {
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _views = (TabViewLocator)TabArea.ContentTemplate!;
        _cmd = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

        viewModel.SessionA.PickFile = () => PickFileAsync("Open Session A");
        viewModel.SessionB.PickFile = () => PickFileAsync("Open Session B");
        viewModel.ProfileEditorRequested += ShowProfileWindow;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.RecentFiles.CollectionChanged += OnRecentFilesChanged;
        viewModel.SessionA.PropertyChanged += OnSessionPropertyChanged;
        viewModel.SessionB.PropertyChanged += OnSessionPropertyChanged;
        // The region card's share of the sidebar follows the sidebar's height and what the card lists.
        Sidebar.SizeChanged += (_, _) => ArrangeSidebar();
        RegionPanel.NaturalHeightChanged += ArrangeSidebar;

        RestoreWindowState();
        ApplyTheme(viewModel.Theme);
        ArrangeSidebar();
        BuildMenu();
        BuildKeyBindings();
        EnableMica();

        ApplyTitleBar();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropHint.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnTabCommandKeyDown);
        Closing += OnClosing;
        Closed += (_, _) => _views.DisposeViews();
    }

    public MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;

    private string CmdText => _cmd.HasFlag(KeyModifiers.Meta) ? "⌘" : "Ctrl";

    private void RestoreWindowState()
    {
        var s = ViewModel.Settings;
        // Size and maximized only: a saved position can point at a monitor that is gone, and Wayland ignores it anyway.
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (s.Maximized)
        {
            WindowState = WindowState.Maximized;
        }

        Sidebar.Width = Math.Clamp(s.SidebarWidth, Sidebar.MinWidth, Sidebar.MaxWidth);
    }

    private void SaveWindowState()
    {
        var s = ViewModel.Settings;
        s.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            s.WindowWidth = Width;
            s.WindowHeight = Height;
        }

        if (!double.IsNaN(Sidebar.Width))
        {
            s.SidebarWidth = Sidebar.Width;
        }

        ViewModel.SaveSettings();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_closeConfirmed && ViewModel.Sectors.IsDirty)
        {
            // Ask before unsaved gates are lost; the close resumes once the user has answered.
            e.Cancel = true;
            var choice = await UnsavedChangesDialog.AskAsync(this, ViewModel.Sectors.TrackName);
            if (choice == UnsavedChoice.Cancel)
            {
                return;
            }

            if (choice == UnsavedChoice.Save)
            {
                ViewModel.Sectors.SaveTrack();
            }

            _closeConfirmed = true;
            Close();
            return;
        }

        SaveWindowState();
    }

    private void EnableMica()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        TransparencyLevelHint = new[] { WindowTransparencyLevel.Mica };
        TransparencyBackgroundFallback = this.FindResource(ActualThemeVariant, "AppPageBrush") as IBrush ?? Brushes.Gray;
        void Apply()
        {
            if (ActualTransparencyLevel == WindowTransparencyLevel.Mica)
            {
                Background = Brushes.Transparent;
            }
            else
            {
                this[!BackgroundProperty] = this.GetResourceObservable("AppPageBrush").ToBinding();
            }
        }

        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty)
            {
                Apply();
            }
        };
        Apply();
    }

    private static bool CanUseTitleBar => OperatingSystem.IsWindows();

    private void ApplyTitleBar()
    {
        var wanted = CanUseTitleBar && ViewModel.Settings.MenuInTitleBar;
        ExtendClientAreaToDecorationsHint = wanted;
        void Update()
        {
            var extended = wanted && IsExtendedIntoWindowDecorations;
            WindowDecorationProperties.SetElementRole(TitleRow, extended ? WindowDecorationsElementRole.TitleBar : WindowDecorationsElementRole.None);
            WindowDecorationProperties.SetElementRole(MenuBar, extended ? WindowDecorationsElementRole.User : WindowDecorationsElementRole.None);
            TitleRow.MinHeight = extended ? Math.Max(32, WindowDecorationMargin.Top) : 0;
            TitleIcon.IsVisible = extended;
            TitleText.IsVisible = extended;
            CaptionButtonSpace.Width = extended ? CaptionButtonsWidth : 0;
        }

        if (!_titleBarHooked)
        {
            _titleBarHooked = true;
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsExtendedIntoWindowDecorationsProperty || e.Property == WindowDecorationMarginProperty)
                {
                    ApplyTitleBar();
                }
            };
        }

        Update();
    }

    private void ToggleTitleBar()
    {
        ViewModel.Settings.MenuInTitleBar = !ViewModel.Settings.MenuInTitleBar;
        ApplyTitleBar();
        BuildViewMenu();
    }

    private const double SessionMinHeight = 300;

    private const int RegionMinRows = 3;

    private const double RegionRowHeight = 24;

    private void ArrangeSidebar()
    {
        var a = ViewModel.SessionA.HasSession;
        var b = ViewModel.SessionB.HasSession;
        Sidebar.RowDefinitions[0].Height = a ? GridLength.Star : GridLength.Auto;
        Sidebar.RowDefinitions[2].Height = b ? GridLength.Star : GridLength.Auto;

        // What the card needs comes from its own layout (RegionPanelView.NaturalHeight), which is
        // only known once it has been laid out: until then, and with no session, it sizes itself.
        var available = Sidebar.Bounds.Height;
        var natural = RegionPanel.NaturalHeight;
        if (!a || available <= 0 || natural <= 0)
        {
            Sidebar.RowDefinitions[3].Height = GridLength.Auto;
            return;
        }

        natural += RegionPanel.Margin.Top;
        var regions = ViewModel.Regions;
        var rows = regions.Corners.Count + regions.Sectors.Count;
        var least = natural - (Math.Max(0, rows - RegionMinRows) * RegionRowHeight);
        var sessions = SessionMinHeight + Sidebar.RowDefinitions[1].Height.Value + (b ? SessionMinHeight : SessionBPanel.Bounds.Height);
        var height = Math.Clamp(available - sessions, least, natural);
        if (Sidebar.RowDefinitions[3].Height is not { IsAbsolute: true } current || Math.Abs(current.Value - height) > 0.5)
        {
            Sidebar.RowDefinitions[3].Height = new GridLength(height);
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionViewModel.HasSession))
        {
            ArrangeSidebar();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.Theme):
                ApplyTheme(ViewModel.Theme);
                BuildMenu();
                break;
            case nameof(MainWindowViewModel.ActiveTab):
                BuildViewMenu();
                break;
        }
    }

    private static void ApplyTheme(string theme)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = theme switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    private async Task<string?> PickFileAsync(string title)
    {
        var folder = ViewModel.Settings.LastFolder is { } last && Directory.Exists(last)
            ? await StorageProvider.TryGetFolderFromPathAsync(last)
            : null;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = folder,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Telemetry files") { Patterns = new[] { "*.xrk", "*.xrz", "*.ibt" } },
                new FilePickerFileType("AIM telemetry") { Patterns = new[] { "*.xrk", "*.xrz" } },
                new FilePickerFileType("iRacing telemetry") { Patterns = new[] { "*.ibt" } },
                FilePickerFileTypes.All,
            },
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private static List<string> TelemetryFiles(DragEventArgs e) =>
        (e.DataTransfer?.TryGetFiles() ?? Array.Empty<IStorageItem>())
            .Select(f => f.TryGetLocalPath())
            .Where(MainWindowViewModel.IsTelemetryFile)
            .Select(p => p!)
            .ToList();

    private SessionSlot DropTarget(DragEventArgs e) =>
        e.Source is Visual source && SessionBPanel.IsVisualAncestorOf(source) ? SessionSlot.B : SessionSlot.A;

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var count = TelemetryFiles(e).Count;
        e.DragEffects = count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        DropHint.IsVisible = count > 0;
        DropHintText.Text = count >= 2 ? "Drop to open as Session A and Session B" : $"Drop to open as Session {DropTarget(e)}";
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        DropHint.IsVisible = false;
        var files = TelemetryFiles(e);
        if (files.Count == 0)
        {
            return;
        }

        e.Handled = true;
        await ViewModel.OpenFilesAsync(files, DropTarget(e));
    }

    private IEnumerable<ChartHost> VisibleCharts() =>
        _views.ViewOf(ViewModel.ActiveTab)?.GetLogicalDescendants().OfType<ChartHost>()
            .Where(h => h.IsEffectivelyVisible && h.Spec is not null and not Charting.TrackMapSpec { Compact: true })
        ?? Enumerable.Empty<ChartHost>();

    private void FitCharts()
    {
        foreach (var chart in VisibleCharts())
        {
            chart.ResetView();
        }
    }

    private async Task CopyChartImageAsync()
    {
        if (VisibleCharts().FirstOrDefault() is { } chart)
        {
            await chart.CopyImageAsync();
        }
    }

    private void ToggleStats()
    {
        if (ViewModel.ActiveTab.HasStats)
        {
            ViewModel.ActiveTab.ShowStats = !ViewModel.ActiveTab.ShowStats;
        }
    }

    private void ShowProfileWindow()
    {
        if (_profileWindow is not null)
        {
            _profileWindow.Activate();
            return;
        }

        _profileWindow = new ProfileWindow(ViewModel);
        _profileWindow.Closed += (_, _) => _profileWindow = null;
        _profileWindow.Show(this);
    }

    private KeyGesture Gesture(Key key, bool shift = false) => new(key, shift ? _cmd | KeyModifiers.Shift : _cmd);

    private KeyGesture? ParseGesture(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var modifiers = KeyModifiers.None;
        var parts = text.Split('+');
        foreach (var part in parts[..^1])
        {
            modifiers |= part switch
            {
                "Cmd" => _cmd,
                "Shift" => KeyModifiers.Shift,
                "Alt" => KeyModifiers.Alt,
                _ => KeyModifiers.None,
            };
        }

        return Enum.TryParse<Key>(parts[^1], out var key) ? new KeyGesture(key, modifiers) : null;
    }

    private static NativeMenuItem Item(string header, Action action, KeyGesture? gesture = null, bool enabled = true)
    {
        var item = new NativeMenuItem(header) { Gesture = gesture, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    private void BuildMenu()
    {
        var vm = ViewModel;

        _recentMenu = new NativeMenu();
        var file = new NativeMenu
        {
            Item("_Open Session A…", () => _ = vm.OpenSessionA(), Gesture(Key.O)),
            Item("Open Session _B…", () => _ = vm.OpenSessionB(), Gesture(Key.O, shift: true)),
            new NativeMenuItem("Open _Recent") { Menu = _recentMenu },
            new NativeMenuItemSeparator(),
            Item("_Close Session B", () => vm.SessionB.Close()),
            Item("S_wap A and B", () => vm.SwapSessions()),
            new NativeMenuItemSeparator(),
            Item("Vehicle _Profile…", ShowProfileWindow, Gesture(Key.P)),
            new NativeMenuItemSeparator(),
            Item("E_xit", Close),
        };
        BuildRecentMenu();

        _viewMenu = new NativeMenu();
        BuildViewMenu();

        var help = new NativeMenu
        {
            Item("_Keyboard Shortcuts", () => new ShortcutsWindow(CmdText).Show(this), new KeyGesture(Key.F1)),
            Item("_About Inferno Analyzer", () => new AboutWindow().ShowDialog(this)),
        };

        NativeMenu.SetMenu(this, new NativeMenu
        {
            new NativeMenuItem("_File") { Menu = file },
            new NativeMenuItem("_View") { Menu = _viewMenu },
            new NativeMenuItem("_Help") { Menu = help },
        });
    }

    private void OnRecentFilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => BuildRecentMenu();

    private void BuildRecentMenu()
    {
        if (_recentMenu is null)
        {
            return;
        }

        _recentMenu.Items.Clear();
        foreach (var path in ViewModel.RecentFiles)
        {
            _recentMenu.Items.Add(Item(Path.GetFileName(path).Replace("_", "__"), () => _ = ViewModel.OpenRecent(path)));
        }

        if (_recentMenu.Items.Count == 0)
        {
            _recentMenu.Items.Add(new NativeMenuItem("No recent files") { IsEnabled = false });
        }
    }

    private void BuildViewMenu()
    {
        if (_viewMenu is null)
        {
            return;
        }

        var vm = ViewModel;
        _viewMenu.Items.Clear();
        for (var i = 0; i < vm.Tabs.Count; i++)
        {
            var tab = vm.Tabs[i];
            var item = Item(tab.Header, () => vm.ActiveTab = tab, i < 9 ? Gesture(Key.D1 + i) : null);
            item.ToggleType = MenuItemToggleType.Radio;
            item.IsChecked = ReferenceEquals(tab, vm.ActiveTab);
            _viewMenu.Items.Add(item);
        }

        if (vm.ActiveTab.Commands.Count > 0)
        {
            _viewMenu.Items.Add(new NativeMenuItemSeparator());
            foreach (var command in vm.ActiveTab.Commands)
            {
                _viewMenu.Items.Add(new NativeMenuItem(command.Header) { Command = command.Command, Gesture = ParseGesture(command.Gesture) });
            }
        }

        _viewMenu.Items.Add(new NativeMenuItemSeparator());
        _viewMenu.Items.Add(Item("_Statistics Pane", ToggleStats, Gesture(Key.T), vm.ActiveTab.HasStats));
        _viewMenu.Items.Add(Item("Session Side_bar", vm.ToggleSidebar, Gesture(Key.B)));
        _viewMenu.Items.Add(Item("_Fit Chart in View", FitCharts, Gesture(Key.D0)));
        _viewMenu.Items.Add(Item("_Copy Chart Image", () => _ = CopyChartImageAsync(), Gesture(Key.C, shift: true)));

        var theme = new NativeMenu();
        foreach (var name in new[] { "System", "Light", "Dark" })
        {
            var item = Item(name, () => vm.Theme = name);
            item.ToggleType = MenuItemToggleType.Radio;
            item.IsChecked = vm.Theme == name;
            theme.Items.Add(item);
        }

        _viewMenu.Items.Add(new NativeMenuItemSeparator());
        _viewMenu.Items.Add(new NativeMenuItem("_Theme") { Menu = theme });
        if (CanUseTitleBar)
        {
            var titleBar = Item("_Menu in Title Bar", ToggleTitleBar);
            titleBar.ToggleType = MenuItemToggleType.CheckBox;
            titleBar.IsChecked = vm.Settings.MenuInTitleBar;
            _viewMenu.Items.Add(titleBar);
        }
    }

    private void BuildKeyBindings()
    {
        var vm = ViewModel;
        void Bind(KeyGesture gesture, Action action) =>
            KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = new CommunityToolkit.Mvvm.Input.RelayCommand(action) });

        Bind(Gesture(Key.O), () => _ = vm.OpenSessionA());
        Bind(Gesture(Key.O, shift: true), () => _ = vm.OpenSessionB());
        Bind(Gesture(Key.P), ShowProfileWindow);
        Bind(Gesture(Key.T), ToggleStats);
        Bind(Gesture(Key.B), vm.ToggleSidebar);
        Bind(Gesture(Key.D0), FitCharts);
        Bind(Gesture(Key.C, shift: true), () => _ = CopyChartImageAsync());
        Bind(new KeyGesture(Key.F1), () => new ShortcutsWindow(CmdText).Show(this));
        for (var i = 0; i < Math.Min(vm.Tabs.Count, 9); i++)
        {
            var tab = vm.Tabs[i];
            Bind(Gesture(Key.D1 + i), () => vm.ActiveTab = tab);
        }
    }

    private void OnTabCommandKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        foreach (var command in ViewModel.ActiveTab.Commands)
        {
            if (ParseGesture(command.Gesture) is { } gesture && gesture.Matches(e) && command.Command.CanExecute(null))
            {
                command.Command.Execute(null);
                e.Handled = true;
                return;
            }
        }
    }
}
