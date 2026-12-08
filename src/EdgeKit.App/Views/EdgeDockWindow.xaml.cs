using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using EdgeKit.Core;
using edgeNotes.Services;

namespace edgeNotes.Views;

public partial class EdgeDockWindow : Window
{
    private const double DropletWidth = 44;
    private const double DropletHeight = 82;
    private const double CollapsedPeekY = 12;
    private const double ExpandedStepY = 52;

    private static readonly Geometry DropletGeometry = CreateFrozenDropletGeometry();
    private static readonly FontFamily IconFontFamily = new("Segoe MDL2 Assets");
    private static readonly SolidColorBrush FrozenStrokeBrush = CreateFrozenBrush("#FFF9D8");

    private static Geometry CreateFrozenDropletGeometry()
    {
        var g = Geometry.Parse("M 44,0 C 44,16 8,19 8,41 C 8,63 44,66 44,82 Z");
        g.Freeze();
        return g;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private readonly Dictionary<string, DropletVisual> _droplets = new(StringComparer.OrdinalIgnoreCase);
    private List<IEdgeModule> _enabledModules = [];
    private string _activeModuleId = string.Empty;
    private bool _isExpanded;
    private double _targetCenterY = 300;

    public event EventHandler? HoverEntered;
    public event EventHandler? HoverExited;
    public event EventHandler<string>? ModuleDropletClicked;
    public event EventHandler<int>? ModuleScrollRequested;

    private sealed class DropletVisual
    {
        public required Grid Container { get; init; }
        public required Path Shape { get; init; }
        public required TextBlock Icon { get; init; }
        public required Border ActiveIndicator { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required TranslateTransform Translate { get; init; }
    }

    public EdgeDockWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DesktopWindowHelper.ApplyToolWindowStyle(this);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => null!;

    public void CollapseImmediately()
    {
        _isExpanded = false;
        UpdateLayoutState(animate: false);
    }

    public void ConfigureModules(IReadOnlyList<IEdgeModule> enabledModules, string activeModuleId)
    {
        _enabledModules = [.. enabledModules];
        if (_enabledModules.Count == 0)
        {
            DropletsHost.Children.Clear();
            _droplets.Clear();
            return;
        }

        _activeModuleId = _enabledModules.Any(m => string.Equals(m.Id, activeModuleId, StringComparison.OrdinalIgnoreCase))
            ? activeModuleId
            : _enabledModules[0].Id;

        RebuildDroplets();
        PositionAtRightEdge(_targetCenterY);
        UpdateLayoutState(animate: false);
    }

    public void SetActiveModule(string activeModuleId, bool animate = true)
    {
        if (!_enabledModules.Any(m => string.Equals(m.Id, activeModuleId, StringComparison.OrdinalIgnoreCase))) return;
        _activeModuleId = activeModuleId;
        UpdateLayoutState(animate);
    }

    public void PositionAtRightEdge(double targetCenterY)
    {
        _targetCenterY = targetCenterY;
        var count = Math.Max(1, _enabledModules.Count);
        Height = Math.Max(96, (count - 1) * ExpandedStepY + DropletHeight + 28);

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width;
        Top = Math.Clamp(targetCenterY - (Height / 2.0), workArea.Top + 12, workArea.Bottom - Height - 12);
    }

    private void RebuildDroplets()
    {
        DropletsHost.Children.Clear();
        _droplets.Clear();

        foreach (var module in _enabledModules)
        {
            var visual = CreateDropletVisual(module);
            _droplets[module.Id] = visual;
            DropletsHost.Children.Add(visual.Container);
        }
    }

    private DropletVisual CreateDropletVisual(IEdgeModule module)
    {
        var style = module.DropletStyle;
        var converter = new BrushConverter();

        var fillBrush = (SolidColorBrush)(converter.ConvertFromString(style.FillHex) ?? Brushes.Orange);
        fillBrush.Freeze();

        var strokeBrush = FrozenStrokeBrush;

        var iconBrush = (SolidColorBrush)(converter.ConvertFromString(style.IconHex) ?? Brushes.White);
        iconBrush.Freeze();

        var scale = new ScaleTransform(0.8, 0.92);
        var translate = new TranslateTransform(0, 0);
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(scale);
        transformGroup.Children.Add(translate);

        var container = new Grid
        {
            Width = DropletWidth,
            Height = DropletHeight,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(1, 0.5),
            RenderTransform = transformGroup,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent
        };

        var shape = new Path
        {
            Data = DropletGeometry,
            Fill = fillBrush,
            Stroke = strokeBrush,
            StrokeThickness = 1.2,
            Opacity = 0.96
        };

        var activeIndicator = new Border
        {
            Width = 3,
            Height = 18,
            CornerRadius = new CornerRadius(1.5),
            Background = strokeBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0),
            Opacity = 0,
            IsHitTestVisible = false
        };

        var icon = new TextBlock
        {
            Text = style.IconGlyph,
            FontFamily = IconFontFamily,
            FontSize = 14,
            Foreground = iconBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 11, 0),
            IsHitTestVisible = false
        };

        container.Children.Add(shape);
        container.Children.Add(activeIndicator);
        container.Children.Add(icon);

        var modId = module.Id;
        container.MouseEnter += (_, _) =>
        {
            if (_isExpanded)
            {
                var isActive = string.Equals(modId, _activeModuleId, StringComparison.OrdinalIgnoreCase);
                var targetScaleX = isActive ? 1.04 : 0.94;
                AnimateDouble(scale, ScaleTransform.ScaleXProperty, targetScaleX, 130);
                AnimateDouble(scale, ScaleTransform.ScaleYProperty, 1.02, 130);
            }
        };

        container.MouseLeave += (_, _) =>
        {
            if (_isExpanded)
            {
                var isActive = string.Equals(modId, _activeModuleId, StringComparison.OrdinalIgnoreCase);
                var targetScaleX = isActive ? 0.98 : 0.86;
                AnimateDouble(scale, ScaleTransform.ScaleXProperty, targetScaleX, 140);
                AnimateDouble(scale, ScaleTransform.ScaleYProperty, isActive ? 1.0 : 0.94, 140);
            }
        };

        container.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ModuleDropletClicked?.Invoke(this, modId);
        };

        return new DropletVisual
        {
            Container = container,
            Shape = shape,
            Icon = icon,
            ActiveIndicator = activeIndicator,
            Scale = scale,
            Translate = translate
        };
    }

    private void UpdateLayoutState(bool animate)
    {
        var count = _enabledModules.Count;
        if (count == 0) return;

        var midIndex = (count - 1) / 2.0;
        var duration = animate ? 175 : 0;

        var collapsedOrder = new List<string>(count) { _activeModuleId };
        foreach (var m in _enabledModules)
        {
            if (!string.Equals(m.Id, _activeModuleId, StringComparison.OrdinalIgnoreCase))
                collapsedOrder.Add(m.Id);
        }

        for (var i = 0; i < count; i++)
        {
            var mod = _enabledModules[i];
            if (!_droplets.TryGetValue(mod.Id, out var v)) continue;

            var isActive = string.Equals(mod.Id, _activeModuleId, StringComparison.OrdinalIgnoreCase);
            double targetY;
            double targetScaleX;
            double targetScaleY;
            double targetOpacity;
            int zIndex;

            if (_isExpanded)
            {
                targetY = (i - midIndex) * ExpandedStepY;
                targetScaleX = isActive ? 0.98 : 0.86;
                targetScaleY = isActive ? 1.0 : 0.94;
                targetOpacity = isActive ? 1.0 : 0.90;
                zIndex = isActive ? 10 : (count - i);
            }
            else
            {
                var stackSlot = collapsedOrder.FindIndex(id => string.Equals(id, mod.Id, StringComparison.OrdinalIgnoreCase));
                if (stackSlot < 0) stackSlot = 0;
                var baseOffset = -((count - 1) * CollapsedPeekY) / 2.0;
                targetY = baseOffset + (stackSlot * CollapsedPeekY);
                targetScaleX = isActive ? 0.82 : Math.Max(0.66, 0.76 - (stackSlot - 1) * 0.05);
                targetScaleY = isActive ? 0.94 : 0.88;
                targetOpacity = isActive ? 0.96 : 0.82;
                zIndex = count - stackSlot + (isActive ? 5 : 0);
            }

            Panel.SetZIndex(v.Container, zIndex);

            if (duration == 0)
            {
                v.Translate.BeginAnimation(TranslateTransform.YProperty, null);
                v.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                v.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                v.Container.BeginAnimation(OpacityProperty, null);
                v.Translate.Y = targetY;
                v.Scale.ScaleX = targetScaleX;
                v.Scale.ScaleY = targetScaleY;
                v.Container.Opacity = targetOpacity;
            }
            else
            {
                AnimateDouble(v.Translate, TranslateTransform.YProperty, targetY, duration);
                AnimateDouble(v.Scale, ScaleTransform.ScaleXProperty, targetScaleX, duration);
                AnimateDouble(v.Scale, ScaleTransform.ScaleYProperty, targetScaleY, duration);
                AnimateDouble(v.Container, OpacityProperty, targetOpacity, duration);
            }

            v.ActiveIndicator.Opacity = isActive ? 1.0 : 0.0;
        }
    }

    private static void AnimateDouble(Animatable target, DependencyProperty prop, double to, int ms, bool useBackEase = false)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = useBackEase
                ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
                : new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        target.BeginAnimation(prop, anim);
    }

    private static void AnimateDouble(UIElement target, DependencyProperty prop, double to, int ms)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        target.BeginAnimation(prop, anim);
    }

    public void PlayLiquidAppear()
    {
        StackRoot.Opacity = 0;
        StackScale.ScaleX = 0.05;
        StackScale.ScaleY = 0.35;

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
        StackScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.05, 1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
        StackScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        StackRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1.0, TimeSpan.FromMilliseconds(200)));
    }

    public void PlayLiquidDisappear(Action? onCompleted = null)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var animX = new DoubleAnimation(StackScale.ScaleX, 0.05, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var animY = new DoubleAnimation(StackScale.ScaleY, 0.35, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var animOp = new DoubleAnimation(StackRoot.Opacity, 0, TimeSpan.FromMilliseconds(160));

        if (onCompleted != null)
        {
            animX.Completed += (_, _) => onCompleted();
        }

        StackScale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        StackScale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
        StackRoot.BeginAnimation(OpacityProperty, animOp);
    }

    private void StackRoot_MouseEnter(object sender, MouseEventArgs e)
    {
        _isExpanded = true;
        UpdateLayoutState(animate: true);
        HoverEntered?.Invoke(this, EventArgs.Empty);
    }

    private void StackRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        _isExpanded = false;
        UpdateLayoutState(animate: true);
        HoverExited?.Invoke(this, EventArgs.Empty);
    }

    private void StackRoot_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_enabledModules.Count <= 1 || e.Delta == 0) return;
        e.Handled = true;
        var direction = e.Delta < 0 ? 1 : -1;
        ModuleScrollRequested?.Invoke(this, direction);
    }
}
