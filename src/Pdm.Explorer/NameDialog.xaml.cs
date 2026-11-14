using System.Windows;

namespace Pdm.Explorer;

/// <summary>Name (+ Beschreibung, + "fuer alle") fuer Ansichten und Mappen (E11).</summary>
public partial class NameDialog : Window
{
    public NameDialog(string heading, string hint, string? sharedText, bool sharedDefault, bool sharedEnabled, bool withDescription, string? name = null)
    {
        InitializeComponent();
        Heading.Text = heading;
        HintText.Text = hint;
        NameBox.Text = name ?? "";
        DescriptionLabel.Visibility = DescriptionBox.Visibility = withDescription ? Visibility.Visible : Visibility.Collapsed;
        if (sharedText is null) SharedBox.Visibility = Visibility.Collapsed;
        else
        {
            SharedBox.Content = sharedText;
            SharedBox.IsChecked = sharedDefault;
            SharedBox.IsEnabled = sharedEnabled;
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    public string NameText => NameBox.Text.Trim();

    public string? Description => string.IsNullOrWhiteSpace(DescriptionBox.Text) ? null : DescriptionBox.Text.Trim();

    public bool Shared => SharedBox.IsChecked == true;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (NameText.Length == 0) { NameBox.Focus(); return; }
        DialogResult = true;
    }
}
