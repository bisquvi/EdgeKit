using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EdgeKit.Core;
using edgeNotes.Data;
using edgeNotes.Models;
using edgeNotes.Services;

namespace edgeNotes.Views;

public partial class WidgetWindow : Window
{
    private readonly CoreDatabaseService _db;
    private readonly PluginManager _pluginManager;
    private readonly DesktopWindowHelper _desktopHelper = new();
    private readonly Dictionary<string, UIElement> _moduleViews = new(StringComparer.OrdinalIgnoreCase);

    private readonly DispatcherTimer _lockClickTimer;
    private readonly DispatcherTimer _peekWatchTimer;
    private readonly DispatcherTimer _headerAnimTimer;

    private WriteableBitmap? _headerAnimSurface;
    private byte[][]? _headerAnimFrames;
    private int _headerAnimTileSize;
    private int _headerAnimFrameIndex;
    private string? _loadedHeaderAnimUri;

    private AppSettings _settings;
    private string _activeModuleId = string.Empty;
    private int _animGeneration;

    private BackdropEffect? _lastAppliedBackdrop;
    private AppTheme? _lastAppliedTheme;
    private string? _lastAppliedPaletteModuleId;
    private double _lastAppliedOpacity = -1;

    private EdgeDockWindow? _edgeDockWindow;
    private bool _isDocked;
    private bool _isPeeking;
    private double _dockCenterY;
    private int _outsideTicks;

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? WidgetStateChanged;

    public AppSettings CurrentSettings => _settings;
    public bool IsDocked => _isDocked;

    protected override AutomationPeer OnCreateAutomationPeer() => null!;

    public WidgetWindow(
        CoreDatabaseService db,
        AppSettings settings,
        PluginManager pluginManager)
    {
        InitializeComponent();
        _db = db;
        _settings = settings;
        _pluginManager = pluginManager;

        AttachModuleEvents();

        _lockClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _lockClickTimer.Tick += (_, _) =>
        {
            _lockClickTimer.Stop();
            ToggleLock();
        };

        _peekWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _peekWatchTimer.Tick += PeekWatchTimer_Tick;

        _headerAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(175) };
        _headerAnimTimer.Tick += HeaderAnimTimer_Tick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        IsVisibleChanged += (_, _) => NotifyModulesVisibility();
        Closed += OnWindowClosed;
        WidgetContextMenu.Opened += (_, _) => RebuildContextMenu();
    }

    public void AttachModuleEvents()
    {
        foreach (var mod in _pluginManager.Modules)
        {
            mod.HeaderTitleChanged -= OnModuleHeaderTitleChanged;
            mod.HeaderTitleChanged += OnModuleHeaderTitleChanged;
        }
    }

    private void OnModuleHeaderTitleChanged(object? sender, EventArgs e)
    {
        if (sender is IEdgeModule mod && string.Equals(mod.Id, _activeModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.Invoke(UpdateHeaderForActiveModule);
        }
    }

    private IEdgeModule? ActiveModule => _pluginManager.FindById(_activeModuleId);

    private IEdgeModule? EffectiveThemeModule
    {
        get
        {
            var id = _settings.UseUnifiedModuleTheme ? _settings.UnifiedThemeModuleId : _activeModuleId;
            return _pluginManager.FindById(id) ?? ActiveModule ?? _pluginManager.Modules.FirstOrDefault();
        }
    }

    private void EnsureModuleViewCreated(IEdgeModule module)
    {
        if (_moduleViews.ContainsKey(module.Id)) return;

        UIElement view;
        try
        {
            view = module.CreateView();
        }
        catch (Exception ex)
        {
            view = new TextBlock
            {
                Text = $"{module.DisplayName} failed to load:\n{ex.Message}",
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12),
                Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray
            };
        }

        _moduleViews[module.Id] = view;
        ModuleContentHost.Children.Add(view);
    }

    private void UnloadDisabledOrRemovedModuleViews()
    {
        var enabledIds = new HashSet<string>(
            _settings.GetEnabledModules(_pluginManager.Modules).Select(m => m.Id),
            StringComparer.OrdinalIgnoreCase);

        var toRemove = _moduleViews.Keys.Where(id => !enabledIds.Contains(id)).ToList();
        foreach (var id in toRemove)
        {
            var view = _moduleViews[id];
            var mod = _pluginManager.FindById(id);
            try { mod?.OnViewDetaching(view); } catch { }
            ModuleContentHost.Children.Remove(view);
            _moduleViews.Remove(id);
        }
    }

    public void DetachModuleView(string moduleId)
    {
        if (_moduleViews.TryGetValue(moduleId, out var view))
        {
            var mod = _pluginManager.FindById(moduleId);
            try { mod?.OnViewDetaching(view); } catch { }
            ModuleContentHost.Children.Remove(view);
            _moduleViews.Remove(moduleId);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _desktopHelper.Attach(this, _settings.IsAlwaysOnTop);
        ApplyVisualSettings(force: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RestorePositionAndSize();
        ApplyLockAndPinState();
        SyncEnabledModulesAndActive();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _peekWatchTimer.Stop();
        _lockClickTimer.Stop();
        StopHeaderAnimation(releaseBuffers: true);

        foreach (var (id, view) in _moduleViews)
        {
            var mod = _pluginManager.FindById(id);
            try { mod?.OnViewDetaching(view); } catch { }
        }
        _moduleViews.Clear();

        NotifyModulesVisibility(forceHidden: true);
        DestroyEdgeDockWindow();
        _desktopHelper.Dispose();
    }

    private void RestorePositionAndSize()
    {
        Width = _settings.WindowWidth;
        Height = _settings.WindowHeight;

        var workArea = SystemParameters.WorkArea;
        if (_settings.WindowLeft < 0 || _settings.WindowTop < 0)
        {
            Left = workArea.Right - Width - 24;
            Top = workArea.Top + 24;
        }
        else
        {
            var vLeft = SystemParameters.VirtualScreenLeft;
            var vTop = SystemParameters.VirtualScreenTop;
            var vRight = vLeft + SystemParameters.VirtualScreenWidth;
            var vBottom = vTop + SystemParameters.VirtualScreenHeight;

            Left = Math.Clamp(_settings.WindowLeft, vLeft, Math.Max(vLeft, vRight - 80));
            Top = Math.Clamp(_settings.WindowTop, vTop, Math.Max(vTop, vBottom - 80));
        }
    }

    public void ApplySettings(AppSettings updated)
    {
        _settings = updated;
        AttachModuleEvents();
        UnloadDisabledOrRemovedModuleViews();
        ApplyVisualSettings(force: true);
        ApplyLockAndPinState();

        foreach (var mod in _pluginManager.Modules)
        {
            _moduleViews.TryGetValue(mod.Id, out var view);
            try { mod.OnThemeOrLanguageChanged(view); } catch { }
        }

        SyncEnabledModulesAndActive();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
        App.ScheduleIdleMemoryTrim();
    }

    private Color GetEffectiveBaseColor()
    {
        var mod = EffectiveThemeModule;
        if (mod != null) return mod.GetBaseColor(_settings.Theme);

        return _settings.Theme == AppTheme.Dark
            ? Color.FromRgb(16, 25, 53)
            : Color.FromRgb(255, 249, 216);
    }

    private ResourceDictionary LoadPaletteDictionary(IEdgeModule? mod, AppTheme theme)
    {
        if (mod != null)
        {
            try
            {
                return mod.CreatePaletteDictionary(theme);
            }
            catch
            {
                // Fallback to default app palette
            }
        }

        var path = theme == AppTheme.Dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml";
        return new ResourceDictionary { Source = new Uri(path, UriKind.Relative) };
    }

    public void ApplyVisualSettings(bool force = false)
    {
        var paletteMod = EffectiveThemeModule;
        var paletteId = paletteMod?.Id ?? string.Empty;

        if (!force &&
            _lastAppliedBackdrop == _settings.Backdrop &&
            _lastAppliedTheme == _settings.Theme &&
            string.Equals(_lastAppliedPaletteModuleId, paletteId, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(_lastAppliedOpacity - _settings.Opacity) < 0.001)
        {
            return;
        }

        _lastAppliedBackdrop = _settings.Backdrop;
        _lastAppliedTheme = _settings.Theme;
        _lastAppliedPaletteModuleId = paletteId;
        _lastAppliedOpacity = _settings.Opacity;

        var dict = LoadPaletteDictionary(paletteMod, _settings.Theme);
        if (Resources.MergedDictionaries.Count == 0)
            Resources.MergedDictionaries.Add(dict);
        else
            Resources.MergedDictionaries[0] = dict;

        var baseColor = GetEffectiveBaseColor();
        var effectiveAlpha = _settings.Backdrop == BackdropEffect.None
            ? (byte)Math.Clamp((int)(_settings.Opacity * 255), 76, 255)
            : (byte)Math.Clamp((int)(_settings.Opacity * 185), 48, 225);

        var brush = new SolidColorBrush(Color.FromArgb(effectiveAlpha, baseColor.R, baseColor.G, baseColor.B));
        brush.Freeze();
        RootBorder.Background = brush;

        DesktopWindowHelper.ApplyBackdrop(this, _settings.Backdrop, _settings.Theme, _settings.Opacity, baseColor);
    }

    #region Module Management & Switching

    private void SyncEnabledModulesAndActive()
    {
        var enabled = _settings.GetEnabledModules(_pluginManager.Modules);
        if (enabled.Count == 0)
        {
            HideToTray();
            return;
        }

        if (!enabled.Any(m => string.Equals(m.Id, _settings.ActiveModuleId, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.ActiveModuleId = enabled[0].Id;
        }

        _activeModuleId = _settings.ActiveModuleId;
        ApplyVisualSettings();
        ApplyLockAndPinState();
        RebuildModuleSwitcherBar(enabled);
        ApplyActiveModuleVisibility(animate: false);

        if (_edgeDockWindow != null && _edgeDockWindow.IsVisible)
        {
            _edgeDockWindow.ConfigureModules(enabled, _activeModuleId);
        }
    }

    private void RebuildModuleSwitcherBar(IReadOnlyList<IEdgeModule> enabled)
    {
        ModuleSwitcherGrid.Children.Clear();
        if (enabled.Count <= 1)
        {
            ModuleSwitcherBar.Visibility = Visibility.Collapsed;
            return;
        }

        ModuleSwitcherBar.Visibility = Visibility.Visible;
        var accentBg = (Brush)FindResource("AccentBrush");
        var accentFg = (Brush)FindResource("AccentTextBrush");
        var mutedFg = (Brush)FindResource("SecondaryTextBrush");

        foreach (var mod in enabled)
        {
            var isSelected = string.Equals(mod.Id, _activeModuleId, StringComparison.OrdinalIgnoreCase);

            var pill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(4, 4, 4, 4),
                Cursor = Cursors.Hand,
                Background = isSelected ? accentBg : Brushes.Transparent,
                Tag = mod.Id
            };

            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            stack.Children.Add(new TextBlock
            {
                Text = mod.IconGlyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Foreground = isSelected ? accentFg : mutedFg
            });

            stack.Children.Add(new TextBlock
            {
                Text = mod.GetShortName(),
                FontSize = 11,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = isSelected ? accentFg : mutedFg
            });

            pill.Child = stack;
            var modId = mod.Id;
            pill.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SwitchToModule(modId);
            };

            ModuleSwitcherGrid.Children.Add(pill);
        }
    }

    public void SwitchToModule(string targetModuleId, bool persist = true)
    {
        var target = _pluginManager.FindById(targetModuleId);
        if (target == null || !_settings.IsModuleEnabled(target.Id)) return;

        var previous = ActiveModule;
        var changed = !string.Equals(_activeModuleId, target.Id, StringComparison.OrdinalIgnoreCase);

        if (changed && previous != null && _moduleViews.TryGetValue(previous.Id, out var prevView))
        {
            try { previous.OnDeactivated(prevView); } catch { }
        }

        _activeModuleId = target.Id;
        _settings.ActiveModuleId = target.Id;

        if (persist && changed)
        {
            _db.SaveSettings(_settings);
        }

        ApplyVisualSettings();
        ApplyLockAndPinState();
        RebuildModuleSwitcherBar(_settings.GetEnabledModules(_pluginManager.Modules));
        ApplyActiveModuleVisibility(animate: changed);

        if (_edgeDockWindow != null && _edgeDockWindow.IsVisible)
        {
            _edgeDockWindow.SetActiveModule(_activeModuleId, animate: true);
        }

        if (changed)
        {
            App.ScheduleIdleMemoryTrim();
        }
    }

    private void CycleModule(int direction)
    {
        var enabled = _settings.GetEnabledModules(_pluginManager.Modules);
        if (enabled.Count <= 1) return;

        var idx = enabled.FindIndex(m => string.Equals(m.Id, _activeModuleId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) idx = 0;
        var nextIdx = (idx + direction + enabled.Count) % enabled.Count;
        SwitchToModule(enabled[nextIdx].Id);
    }

    private void ApplyActiveModuleVisibility(bool animate)
    {
        var activeMod = ActiveModule;
        if (activeMod == null) return;

        EnsureModuleViewCreated(activeMod);

        foreach (var (id, view) in _moduleViews)
        {
            view.Visibility = string.Equals(id, activeMod.Id, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        RebuildModuleHeaderActions(activeMod);
        UpdateHeaderForActiveModule();
        NotifyModulesVisibility();

        if (_moduleViews.TryGetValue(activeMod.Id, out var activeView))
        {
            try { activeMod.OnActivated(activeView); } catch { }
        }

        if (animate && IsVisible)
        {
            ModuleContentHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(160)));
        }
    }

    private void RebuildModuleHeaderActions(IEdgeModule activeMod)
    {
        ModuleHeaderActionsPanel.Children.Clear();
        var iconBtnStyle = TryFindResource("IconButtonStyle") as Style;

        foreach (var action in activeMod.GetHeaderActions())
        {
            var btn = new Button
            {
                Content = action.IconGlyph,
                ToolTip = action.GetTooltip()
            };
            if (iconBtnStyle != null) btn.Style = iconBtnStyle;
            var exec = action.Execute;
            btn.Click += (_, _) => exec();
            ModuleHeaderActionsPanel.Children.Add(btn);
        }
    }

    private void RebuildContextMenu()
    {
        WidgetContextMenu.Items.Clear();

        var activeMod = ActiveModule;
        var enabledModules = _settings.GetEnabledModules(_pluginManager.Modules);

        // Active-only module actions at top
        if (activeMod != null)
        {
            foreach (var action in activeMod.GetContextMenuActions().Where(a => a.OnlyWhenActive))
            {
                var item = new MenuItem { Header = action.GetHeader() };
                var exec = action.Execute;
                item.Click += (_, _) => exec();
                WidgetContextMenu.Items.Add(item);
            }
        }

        var lockItem = new MenuItem
        {
            Header = _settings.IsLocked ? Loc.Get("Str_MenuUnlock") : Loc.Get("Str_MenuLock")
        };
        lockItem.Click += (_, _) => ToggleLock();
        WidgetContextMenu.Items.Add(lockItem);

        var pinItem = new MenuItem
        {
            Header = _settings.IsAlwaysOnTop ? Loc.Get("Str_MenuUnpinTop") : Loc.Get("Str_MenuPinTop")
        };
        pinItem.Click += (_, _) => ToggleAlwaysOnTop();
        WidgetContextMenu.Items.Add(pinItem);

        WidgetContextMenu.Items.Add(new Separator());

        // Global module actions (e.g. History)
        foreach (var mod in enabledModules)
        {
            foreach (var action in mod.GetContextMenuActions().Where(a => !a.OnlyWhenActive))
            {
                var item = new MenuItem { Header = action.GetHeader() };
                var exec = action.Execute;
                item.Click += (_, _) => exec();
                WidgetContextMenu.Items.Add(item);
            }
        }

        var settingsItem = new MenuItem { Header = Loc.Get("Str_MenuSettings") };
        settingsItem.Click += OpenSettings_Click;
        WidgetContextMenu.Items.Add(settingsItem);

        WidgetContextMenu.Items.Add(new Separator());

        var hideItem = new MenuItem { Header = Loc.Get("Str_MenuHideToTray") };
        hideItem.Click += HideWidget_Click;
        WidgetContextMenu.Items.Add(hideItem);
    }

    private void UpdateHeaderForActiveModule()
    {
        var activeMod = ActiveModule;
        var title = activeMod?.GetHeaderTitle();
        if (title == null)
        {
            HeaderTitleText.Text = string.Empty;
            HeaderTitleText.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeaderTitleText.Text = title;
            HeaderTitleText.Visibility = Visibility.Visible;
        }

        UpdateHeaderAnimation(activeMod?.GetHeaderAnimation());
    }

    private void UpdateHeaderAnimation(ModuleHeaderAnimation? anim)
    {
        if (anim == null || string.IsNullOrWhiteSpace(anim.SpriteSheetPackUri))
        {
            StopHeaderAnimation(releaseBuffers: true);
            HeaderAnimationImage.Visibility = Visibility.Collapsed;
            return;
        }

        HeaderAnimationImage.Width = anim.DisplaySize;
        HeaderAnimationImage.Height = anim.DisplaySize;
        _headerAnimTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(30, anim.FrameIntervalMs));

        if (!string.Equals(_loadedHeaderAnimUri, anim.SpriteSheetPackUri, StringComparison.OrdinalIgnoreCase)
            || _headerAnimFrames == null)
        {
            LoadHeaderAnimationFrames(anim.SpriteSheetPackUri);
        }

        if (_headerAnimFrames == null || _headerAnimFrames.Length == 0 || _headerAnimSurface == null)
        {
            HeaderAnimationImage.Visibility = Visibility.Collapsed;
            _headerAnimTimer.Stop();
            return;
        }

        HeaderAnimationImage.Visibility = Visibility.Visible;
        RenderHeaderAnimFrame(_headerAnimFrameIndex % _headerAnimFrames.Length);

        if (IsVisible && !_headerAnimTimer.IsEnabled)
        {
            _headerAnimTimer.Start();
        }
    }

    private void LoadHeaderAnimationFrames(string packUri)
    {
        _headerAnimTimer.Stop();
        _headerAnimFrames = null;
        _loadedHeaderAnimUri = packUri;
        _headerAnimFrameIndex = 0;

        try
        {
            var streamInfo = Application.GetResourceStream(new Uri(packUri, UriKind.Absolute));
            if (streamInfo == null) return;

            using var stream = streamInfo.Stream;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            BitmapSource src = decoder.Frames[0];
            if (src.Format != PixelFormats.Bgra32)
            {
                src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            }

            var tile = src.PixelHeight;
            var count = tile > 0 ? src.PixelWidth / tile : 0;
            if (count <= 0) return;

            var stride = tile * 4;
            var frames = new byte[count][];
            for (var i = 0; i < count; i++)
            {
                var buf = new byte[tile * stride];
                src.CopyPixels(new Int32Rect(i * tile, 0, tile, tile), buf, stride, 0);
                frames[i] = buf;
            }

            _headerAnimTileSize = tile;
            _headerAnimFrames = frames;

            if (_headerAnimSurface == null || _headerAnimSurface.PixelWidth != tile)
            {
                _headerAnimSurface = new WriteableBitmap(tile, tile, 96, 96, PixelFormats.Bgra32, null);
                HeaderAnimationImage.Source = _headerAnimSurface;
            }
        }
        catch
        {
            // Keep UI resilient if sprite sheet cannot be loaded
        }
    }

    private void HeaderAnimTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || _headerAnimFrames == null || _headerAnimFrames.Length == 0 || _headerAnimSurface == null)
        {
            _headerAnimTimer.Stop();
            return;
        }

        _headerAnimFrameIndex = (_headerAnimFrameIndex + 1) % _headerAnimFrames.Length;
        RenderHeaderAnimFrame(_headerAnimFrameIndex);
    }

    private void RenderHeaderAnimFrame(int index)
    {
        if (_headerAnimSurface == null || _headerAnimFrames == null || index < 0 || index >= _headerAnimFrames.Length)
            return;

        var stride = _headerAnimTileSize * 4;
        _headerAnimSurface.WritePixels(new Int32Rect(0, 0, _headerAnimTileSize, _headerAnimTileSize), _headerAnimFrames[index], stride, 0);
    }

    private void StopHeaderAnimation(bool releaseBuffers)
    {
        _headerAnimTimer.Stop();
        if (releaseBuffers)
        {
            _headerAnimFrames = null;
            _headerAnimSurface = null;
            _loadedHeaderAnimUri = null;
            HeaderAnimationImage.Source = null;
        }
    }

    private void NotifyModulesVisibility(bool forceHidden = false)
    {
        var widgetVisible = !forceHidden && IsVisible;
        if (!widgetVisible)
        {
            _headerAnimTimer.Stop();
        }
        else if (_headerAnimFrames != null && _headerAnimFrames.Length > 0 && HeaderAnimationImage.Visibility == Visibility.Visible)
        {
            if (!_headerAnimTimer.IsEnabled) _headerAnimTimer.Start();
        }

        foreach (var mod in _pluginManager.Modules)
        {
            var isActive = string.Equals(mod.Id, _activeModuleId, StringComparison.OrdinalIgnoreCase);
            try { mod.OnWidgetVisibilityChanged(widgetVisible, isActive); } catch { }
        }
    }

    #endregion

    #region Common Lock, Pin, Bounds, Tray

    public void ToggleLock()
    {
        _settings.IsLocked = !_settings.IsLocked;
        _db.SaveSettings(_settings);
        ApplyLockAndPinState();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleAlwaysOnTop()
    {
        _settings.IsAlwaysOnTop = !_settings.IsAlwaysOnTop;
        _db.SaveSettings(_settings);

        if (!_isPeeking)
        {
            _desktopHelper.SetAlwaysOnTop(_settings.IsAlwaysOnTop);
        }

        ApplyLockAndPinState();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyLockAndPinState()
    {
        LockButton.Content = _settings.IsLocked ? "\uE72E" : "\uE785";

        if (_settings.IsAlwaysOnTop)
        {
            LockButton.Background = (Brush)FindResource("AccentBrush");
            LockButton.Foreground = (Brush)FindResource("AccentTextBrush");
            LockButton.ToolTip = Loc.Get("Str_TipLockPinned");
            PinnedBadge.Visibility = Visibility.Visible;
        }
        else
        {
            LockButton.ClearValue(BackgroundProperty);
            LockButton.ClearValue(ForegroundProperty);
            LockButton.ToolTip = _settings.IsLocked
                ? Loc.Get("Str_TipLockLocked")
                : Loc.Get("Str_TipLockDefault");
            PinnedBadge.Visibility = Visibility.Collapsed;
        }

        ResizeThumb.Visibility = _settings.IsLocked ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SaveBounds()
    {
        if (_isDocked || _isPeeking) return;
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        _settings.WindowWidth = Width;
        _settings.WindowHeight = Height;
        _db.SaveSettings(_settings);
    }

    public void ShowFromTray()
    {
        if (_settings.GetEnabledModules(_pluginManager.Modules).Count == 0) return;

        if (_isDocked)
        {
            RestoreFromEdgeDock(_activeModuleId);
            return;
        }

        ResetTransformToNormal();
        Show();
        _desktopHelper.SetAlwaysOnTop(_settings.IsAlwaysOnTop);
        NotifyModulesVisibility();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void HideToTray()
    {
        _peekWatchTimer.Stop();
        _isPeeking = false;
        if (_isDocked)
        {
            _isDocked = false;
            HideEdgeDockWindow();
        }
        Hide();
        NotifyModulesVisibility();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
        App.ScheduleIdleMemoryTrim();
    }

    #endregion

    #region Right-Edge Stacked Liquid Droplet Dock & Hover Peek

    private void DockToRightEdge(double dockCenterY)
    {
        if (_isDocked) return;

        _isDocked = true;
        _isPeeking = false;
        _dockCenterY = dockCenterY;

        PlayLiquidCollapse(() =>
        {
            Hide();
            NotifyModulesVisibility();
            ShowEdgeDockWindow();
            WidgetStateChanged?.Invoke(this, EventArgs.Empty);
            App.ScheduleIdleMemoryTrim();
        });
    }

    private void ShowEdgeDockWindow()
    {
        if (_edgeDockWindow == null)
        {
            _edgeDockWindow = new EdgeDockWindow();
            _edgeDockWindow.HoverEntered += (_, _) => StartPeekFromDock();
            _edgeDockWindow.ModuleScrollRequested += (_, dir) =>
            {
                CycleModule(dir);
                if (!_isPeeking)
                {
                    StartPeekFromDock();
                }
            };
            _edgeDockWindow.ModuleDropletClicked += (_, clickedModuleId) =>
            {
                RestoreFromEdgeDock(clickedModuleId);
            };
        }

        _edgeDockWindow.ConfigureModules(_settings.GetEnabledModules(_pluginManager.Modules), _activeModuleId);
        _edgeDockWindow.PositionAtRightEdge(_dockCenterY);
        _edgeDockWindow.Show();
        _edgeDockWindow.PlayLiquidAppear();
    }

    private void HideEdgeDockWindow()
    {
        if (_edgeDockWindow == null) return;
        _edgeDockWindow.CollapseImmediately();
        _edgeDockWindow.Hide();
    }

    private void DestroyEdgeDockWindow()
    {
        if (_edgeDockWindow == null) return;
        try { _edgeDockWindow.Close(); } catch { }
        _edgeDockWindow = null;
    }

    private void StartPeekFromDock()
    {
        if (!_isDocked || _isPeeking) return;

        _isPeeking = true;
        _outsideTicks = 0;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 58;
        Top = Math.Clamp(_dockCenterY - (Height / 2.0), workArea.Top + 12, workArea.Bottom - Height - 12);

        Show();
        _desktopHelper.SetAlwaysOnTop(true);
        NotifyModulesVisibility();
        PlayLiquidExpand();

        _peekWatchTimer.Start();
    }

    private void PeekWatchTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isDocked || !_isPeeking)
        {
            _peekWatchTimer.Stop();
            return;
        }

        var activeMod = ActiveModule;
        UIElement? activeView = null;
        if (activeMod != null) _moduleViews.TryGetValue(activeMod.Id, out activeView);

        if (WidgetContextMenu.IsOpen || (activeMod?.IsBlockingAutoHide(activeView) ?? false))
        {
            _outsideTicks = 0;
            return;
        }

        var cursor = DesktopWindowHelper.GetCursorScreenPosition(this);
        var widgetRect = new Rect(Left - 14, Top - 14, Width + 76, Height + 28);
        var overWidget = widgetRect.Contains(cursor);

        var overDock = false;
        if (_edgeDockWindow != null && _edgeDockWindow.IsVisible)
        {
            var dockRect = new Rect(_edgeDockWindow.Left - 12, _edgeDockWindow.Top - 12,
                _edgeDockWindow.Width + 24, _edgeDockWindow.Height + 24);
            overDock = dockRect.Contains(cursor);
        }

        if (overWidget || overDock)
        {
            _outsideTicks = 0;
        }
        else
        {
            _outsideTicks++;
            if (_outsideTicks >= 2)
            {
                EndPeekToDock();
            }
        }
    }

    private void EndPeekToDock()
    {
        if (!_isPeeking) return;

        _peekWatchTimer.Stop();
        _isPeeking = false;

        PlayLiquidCollapse(() =>
        {
            if (_isDocked && !_isPeeking)
            {
                Hide();
                NotifyModulesVisibility();
                App.ScheduleIdleMemoryTrim();
            }
        });
    }

    private void RestoreFromEdgeDock(string targetModuleId)
    {
        if (_settings.IsModuleEnabled(targetModuleId))
        {
            SwitchToModule(targetModuleId);
        }

        if (!_isDocked) return;

        _peekWatchTimer.Stop();
        _isDocked = false;
        var wasPeeking = _isPeeking;
        _isPeeking = false;

        var dockWin = _edgeDockWindow;
        if (dockWin != null)
        {
            dockWin.PlayLiquidDisappear(() =>
            {
                if (!_isDocked)
                {
                    dockWin.CollapseImmediately();
                    dockWin.Hide();
                }
            });
        }

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 24;
        Top = Math.Clamp(_dockCenterY - (Height / 2.0), workArea.Top + 12, workArea.Bottom - Height - 12);

        if (!wasPeeking)
        {
            Show();
            PlayLiquidExpand();
        }
        else
        {
            ResetTransformToNormal();
        }

        _desktopHelper.SetAlwaysOnTop(_settings.IsAlwaysOnTop);
        NotifyModulesVisibility();
        SaveBounds();
        WidgetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PlayLiquidExpand()
    {
        var gen = ++_animGeneration;
        if (_settings.Backdrop != BackdropEffect.None)
        {
            DesktopWindowHelper.ApplyBackdrop(this, BackdropEffect.None, _settings.Theme, _settings.Opacity);
        }

        RootBorder.Opacity = 0;
        RootTranslateTransform.X = 28;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var animX = new DoubleAnimation(28, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var animOp = new DoubleAnimation(0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease };

        animX.Completed += (_, _) =>
        {
            if (_animGeneration == gen && IsVisible && _settings.Backdrop != BackdropEffect.None)
            {
                DesktopWindowHelper.ApplyBackdrop(this, _settings.Backdrop, _settings.Theme, _settings.Opacity, GetEffectiveBaseColor());
            }
        };

        RootTranslateTransform.BeginAnimation(TranslateTransform.XProperty, animX);
        RootBorder.BeginAnimation(OpacityProperty, animOp);
    }

    private void PlayLiquidCollapse(Action onCompleted)
    {
        var gen = ++_animGeneration;
        if (_settings.Backdrop != BackdropEffect.None)
        {
            DesktopWindowHelper.ApplyBackdrop(this, BackdropEffect.None, _settings.Theme, _settings.Opacity);
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var animX = new DoubleAnimation(RootTranslateTransform.X, 32, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
        var animOp = new DoubleAnimation(RootBorder.Opacity, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };

        animX.Completed += (_, _) =>
        {
            if (_animGeneration == gen)
            {
                onCompleted();
            }
        };

        RootTranslateTransform.BeginAnimation(TranslateTransform.XProperty, animX);
        RootBorder.BeginAnimation(OpacityProperty, animOp);
    }

    private void ResetTransformToNormal()
    {
        _animGeneration++;
        RootTranslateTransform.BeginAnimation(TranslateTransform.XProperty, null);
        RootBorder.BeginAnimation(OpacityProperty, null);
        RootTranslateTransform.X = 0;
        RootBorder.Opacity = 1;
        if (_settings.Backdrop != BackdropEffect.None)
        {
            DesktopWindowHelper.ApplyBackdrop(this, _settings.Backdrop, _settings.Theme, _settings.Opacity, GetEffectiveBaseColor());
        }
    }

    #endregion

    #region Window Drag & Resize

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.IsLocked || _isPeeking) return;
        if (e.OriginalSource is DependencyObject dep && IsInteractiveElement(dep)) return;

        try
        {
            DragMove();

            var workArea = SystemParameters.WorkArea;
            if (Left + (Width * 0.72) > workArea.Right)
            {
                DockToRightEdge(Top + (Height / 2.0));
                return;
            }

            SaveBounds();
            if (!_settings.IsAlwaysOnTop)
            {
                _desktopHelper.SendToBottom();
            }
        }
        catch
        {
            // Ignore drag interruption
        }
    }

    private static bool IsInteractiveElement(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is ButtonBase or TextBox or ScrollBar or Thumb or Slider or ListBoxItem)
                return true;
            if (dep is Border b && (b.Name is "PermanentTabBorder" or "TempTabBorder" or "CalendarTabBorder" || b.Tag is string or DateTime))
                return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_settings.IsLocked) return;

        var newWidth = Width + e.HorizontalChange;
        var newHeight = Height + e.VerticalChange;

        if (newWidth >= MinWidth && newWidth <= 700)
            Width = newWidth;
        if (newHeight >= MinHeight && newHeight <= 1000)
            Height = newHeight;
    }

    private void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SaveBounds();
    }

    #endregion

    #region Header & Keyboard

    private void Header_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        e.Handled = true;
        CycleModule(e.Delta < 0 ? 1 : -1);
    }

    private void LockButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        if (e.ClickCount == 2)
        {
            _lockClickTimer.Stop();
            ToggleAlwaysOnTop();
        }
        else if (e.ClickCount == 1)
        {
            _lockClickTimer.Stop();
            _lockClickTimer.Start();
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    private void HideWidget_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var activeMod = ActiveModule;
        if (activeMod == null) return;

        _moduleViews.TryGetValue(activeMod.Id, out var view);
        if (activeMod.HandleKeyDown(view, e))
        {
            e.Handled = true;
        }
    }

    #endregion
}
