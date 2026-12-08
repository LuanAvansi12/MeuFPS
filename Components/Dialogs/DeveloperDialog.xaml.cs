using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MeuFPS.Components.Dialogs;

public partial class DeveloperDialog : UserControl
{
    public event Action<string>? CopyFailed;

    public DeveloperDialog()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public void Open()
    {
        CopyFeedbackText.Text = "Copiar identificação";
        DialogAnimation.Show(this);
        AnimatePanelEntrance();
        Focus();
    }

    public void Close() => DialogAnimation.Hide(this);

    private void AnimatePanelEntrance()
    {
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 1;
        if (Panel.RenderTransform is not TranslateTransform translate) return;
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        translate.Y = 0;
        if (!SystemParameters.ClientAreaAnimation) return;

        Panel.Opacity = 0;
        var movement = new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            Panel.BeginAnimation(OpacityProperty, null);
            Panel.Opacity = 1;
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.Y = 0;
        };
        translate.BeginAnimation(TranslateTransform.YProperty, movement, HandoffBehavior.SnapshotAndReplace);
        Panel.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private void CopyHandleClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText("@MagnattaDosCortes");
            CopyFeedbackText.Text = "Copiado";
        }
        catch (Exception ex)
        {
            CopyFailed?.Invoke(ex.Message);
        }
    }

    private void BackdropClicked(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Overlay)) Close();
    }

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
