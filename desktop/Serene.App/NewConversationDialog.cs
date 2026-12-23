#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Serene.Desktop;

// F2-3: choose (or name a new) project and a title for a side conversation. Built in code: three fields only.
internal sealed class NewConversationDialog : Window
{
    private readonly ComboBox projectBox;
    private readonly TextBox titleBox;

    public NewConversationDialog(IEnumerable<string> projectNames, string defaultProjectName, string? quote, ChatStrings strings)
    {
        Title = strings.NewConversationDialogTitle;
        Width = 464;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = (System.Windows.Media.FontFamily)FindResource("SettingsFontFamily");
        Foreground = (System.Windows.Media.Brush)FindResource("SettingsValueTextBrush");

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(Label(strings.NewConversationProjectLabel));
        List<string> names = projectNames.ToList();
        projectBox = new ComboBox
        {
            IsEditable = true,
            ItemsSource = names,
            Text = names.FirstOrDefault() ?? defaultProjectName,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 4, 0, 14)
        };
        panel.Children.Add(projectBox);

        panel.Children.Add(Label(strings.NewConversationTitleLabel));
        titleBox = new TextBox
        {
            Style = (Style)FindResource("SettingsFormTextBoxStyle"),
            Text = string.IsNullOrWhiteSpace(quote) ? string.Empty : ChatIndex.DefaultTitle(quote),
            Margin = new Thickness(0, 4, 0, 14)
        };
        panel.Children.Add(titleBox);

        if (!string.IsNullOrWhiteSpace(quote))
        {
            panel.Children.Add(Label(strings.SideConversationQuoteLabel));
            panel.Children.Add(new Border
            {
                BorderBrush = (System.Windows.Media.Brush)FindResource("SereneGoldLineBrush"),
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 4, 0, 14),
                Child = new TextBlock { Text = quote, TextWrapping = TextWrapping.Wrap, MaxHeight = 90, TextTrimming = TextTrimming.CharacterEllipsis }
            });
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = strings.NewConversationCancelButton, IsCancel = true, Style = (Style)FindResource("ChatSecondaryButtonStyle") };
        var create = new Button { Content = strings.NewConversationCreateButton, IsDefault = true, Style = (Style)FindResource("ChatSendButtonStyle"), Margin = new Thickness(8, 0, 0, 0) };
        create.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(ProjectName)) { projectBox.Focus(); return; }
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        panel.Children.Add(buttons);
        Content = panel;
        SereneWindowChrome.Apply(this, showMinimize: false, closeLabel: strings.CloseWindowButton);
        Loaded += (_, _) => { titleBox.Focus(); titleBox.SelectAll(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
    }

    public string ProjectName => (projectBox.Text ?? string.Empty).Trim();
    public string ConversationTitle => (titleBox.Text ?? string.Empty).Trim();

    private TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = (System.Windows.Media.Brush)FindResource("SettingsLabelTextBrush")
    };
}
