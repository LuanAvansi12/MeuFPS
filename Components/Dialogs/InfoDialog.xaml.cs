using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MeuFPS.Components.Dialogs;

public partial class InfoDialog : UserControl
{
    public InfoDialog()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public void ShowDetails(string title, string description, string technical, string restart)
    {
        TitleText.Text = title;
        DescriptionText.Text = description;
        TechnicalText.Text = technical;
        RestartText.Text = restart;
        DialogAnimation.Show(this);
        Focus();
    }

    public void Close() => DialogAnimation.Hide(this);

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
