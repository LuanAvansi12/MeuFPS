using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MeuFPS.Components.Dialogs;

public partial class ConfirmationDialog : UserControl
{
    public event EventHandler? Confirmed;
    public event EventHandler? Cancelled;

    public ConfirmationDialog()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public void Open(string eyebrow, string title, string message, string confirmText,
        bool scrollMessage = false, bool dangerous = true)
    {
        EyebrowText.Text = eyebrow;
        TitleText.Text = title;
        MessageText.Text = message;
        MessageScroll.MaxHeight = scrollMessage ? 240 : double.PositiveInfinity;
        MessageScroll.VerticalScrollBarVisibility = scrollMessage ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        MessageScroll.Focusable = scrollMessage;
        MessageScroll.ScrollToTop();
        ConfirmButton.Content = confirmText;
        ConfirmButton.Style = (Style)FindResource(dangerous ? "DangerButton" : "SoftPrimaryButton");
        DialogAnimation.Show(this);
        Focus();
    }

    public void Close() => DialogAnimation.Hide(this);

    private void ConfirmClicked(object sender, RoutedEventArgs e) => Finish(Confirmed);

    private void CancelClicked(object sender, RoutedEventArgs e) => Finish(Cancelled);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Finish(Cancelled);
    }

    private void Finish(EventHandler? callback)
    {
        if (MessageScroll.Focusable)
        {
            if (!IsHitTestVisible) return;
            IsHitTestVisible = false;
            DialogAnimation.Hide(this, () =>
            {
                IsHitTestVisible = true;
                callback?.Invoke(this, EventArgs.Empty);
            });
            return;
        }
        callback?.Invoke(this, EventArgs.Empty);
        Close();
    }
}
