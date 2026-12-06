using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using edgeNotes.Services;

namespace edgeNotes.Views;

public partial class EdgeDockWindow : Window
{
    public event EventHandler? HoverEntered;
    public event EventHandler? HoverExited;
    public event EventHandler? RestoreClicked;

    public EdgeDockWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DesktopWindowHelper.ApplyToolWindowStyle(this);
    }

    public void PositionAtRightEdge(double targetCenterY)
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width;
        Top = Math.Clamp(targetCenterY - (Height / 2.0), workArea.Top + 12, workArea.Bottom - Height - 12);
    }

    public void PlayLiquidAppear()
    {
        DropletRoot.Opacity = 0;
        DropletScale.ScaleX = 0.05;
        DropletScale.ScaleY = 0.35;

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };

        var animX = new DoubleAnimation(0.05, 1.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease };
        var animY = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(340)) { EasingFunction = ease };
        var animOp = new DoubleAnimation(0, 1.0, TimeSpan.FromMilliseconds(220));

        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, animX);
        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, animY);
        DropletRoot.BeginAnimation(OpacityProperty, animOp);
    }

    public void PlayLiquidDisappear(Action? onCompleted = null)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var animX = new DoubleAnimation(DropletScale.ScaleX, 0.05, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var animY = new DoubleAnimation(DropletScale.ScaleY, 0.35, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var animOp = new DoubleAnimation(DropletRoot.Opacity, 0, TimeSpan.FromMilliseconds(160));

        if (onCompleted != null)
        {
            animX.Completed += (_, _) => onCompleted();
        }

        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, animX);
        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, animY);
        DropletRoot.BeginAnimation(OpacityProperty, animOp);
    }

    private void DropletRoot_MouseEnter(object sender, MouseEventArgs e)
    {
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1.14, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1.06, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });

        HoverEntered?.Invoke(this, EventArgs.Empty);
    }

    private void DropletRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        DropletScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });

        HoverExited?.Invoke(this, EventArgs.Empty);
    }

    private void DropletRoot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        RestoreClicked?.Invoke(this, EventArgs.Empty);
    }
}
