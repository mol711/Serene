#nullable enable
using System.Windows;

namespace Serene.Desktop.Settings;

public partial class VrmDisplayNameDialog : Window
{
    private readonly SettingsStrings strings;

    internal VrmDisplayNameDialog(SettingsStrings strings, string initialDisplayName)
    {
        this.strings = strings ?? SettingsStrings.Default;
        InitializeComponent();
        SereneWindowChrome.Apply(this, showMinimize: false);

        Title = this.strings.ModelsNameDialogTitle;
        DisplayNameLabelText.Text = this.strings.ModelsNameDialogLabel;
        DisplayNameHintText.Text = this.strings.ModelsNameDialogHint;
        OkButton.Content = this.strings.ModelsNameDialogOkButton;
        CancelButton.Content = this.strings.ModelsNameDialogCancelButton;
        DisplayNameTextBox.Text = initialDisplayName ?? string.Empty;

        Loaded += (_, _) =>
        {
            DisplayNameTextBox.Focus();
            DisplayNameTextBox.SelectAll();
        };
    }

    public string DisplayNameResult { get; private set; } = string.Empty;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string trimmed = (DisplayNameTextBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            ValidationErrorText.Text = strings.ModelsNameDialogEmptyError;
            ValidationErrorText.Visibility = Visibility.Visible;
            DisplayNameTextBox.Focus();
            return;
        }

        DisplayNameResult = trimmed;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
