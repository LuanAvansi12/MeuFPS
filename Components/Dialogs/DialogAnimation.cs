using System.Windows;
using System.Windows.Media.Animation;

namespace MeuFPS.Components.Dialogs;

internal static class DialogAnimation
{
    public static void Show(UIElement element, int milliseconds = 180)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Visibility = Visibility.Visible;

        if (!SystemParameters.ClientAreaAnimation)
        {
            element.Opacity = 1;
            return;
        }

        element.Opacity = 0;
        var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) =>
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
        };
        element.BeginAnimation(UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    public static void Hide(UIElement element, Action? completed = null, int milliseconds = 140)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);

        if (!SystemParameters.ClientAreaAnimation)
        {
            Complete(element, completed);
            return;
        }

        var animation = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) => Complete(element, completed);
        element.BeginAnimation(UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static void Complete(UIElement element, Action? completed)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1;
        element.Visibility = Visibility.Collapsed;
        completed?.Invoke();
    }
}
