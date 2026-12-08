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

    public void Open(string eyebrow, string title, string message, string confirmText)
    {
        EyebrowText.Text = eyebrow;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        DialogAnimation.Show(this);
        Focus();
    }

    public void Close() => DialogAnimation.Hide(this);

    private void ConfirmClicked(object sender, RoutedEventArgs e)
    {
        Confirmed?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void CancelClicked(object sender, RoutedEventArgs e)
    {
        Cancelled?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Cancelled?.Invoke(this, EventArgs.Empty);
        Close();
    }
}
