#nullable enable
using System.Windows;
using System.Windows.Controls;
using Serene.Desktop.Voice;

namespace Serene.Desktop.Settings;

// "音声": voice input on/off, read-aloud on/off and the VOICEVOX voice (V1, V2). Each change is saved and applied
// at once. The voice list comes from the VOICEVOX ENGINE the user started; without it, the saved voice is still
// shown by number so nothing is lost.
public partial class VoiceSectionView : UserControl
{
    private sealed record VoiceItem(int? StyleId, string Label);

    private readonly ISettingsHost host;
    private bool refreshing;
    private bool testing;
    private IReadOnlyList<VoicevoxVoice> voices = Array.Empty<VoicevoxVoice>();
    private bool voicevoxAvailable;
    private CancellationTokenSource? loading;

    internal VoiceSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();
        ApplyStrings();
        Refresh();
        Unloaded += (_, _) => loading?.Cancel();
    }

    // Shows the saved values at once, then asks VOICEVOX for its voices.
    public void Refresh()
    {
        ShowState();
        _ = LoadVoicesAsync();
    }

    private void ApplyStrings()
    {
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.VoiceSectionTitle;
        InputEnabledCheckBox.Content = s.VoiceInputEnabled;
        InputHintText.Text = s.VoiceInputHint;
        OutputEnabledCheckBox.Content = s.VoiceOutputEnabled;
        OutputHintText.Text = s.VoiceOutputHint;
        RecheckButton.Content = s.VoiceRecheck;
        StyleLabelText.Text = s.VoiceStyleLabel;
        TestButton.Content = s.VoiceTestButton;
        CreditHintText.Text = s.VoiceCreditHint;
    }

    private void ShowState()
    {
        SettingsStrings s = host.SettingsStrings;
        VoiceViewState state = host.GetVoiceState();
        // Setting IsChecked and the selection raises change events; those are not user changes.
        refreshing = true;
        try
        {
            InputEnabledCheckBox.IsChecked = state.InputEnabled;
            OutputEnabledCheckBox.IsChecked = state.OutputEnabled;
            AsrStatusText.Text = state.AsrFilesReady ? s.VoiceAsrReady : s.VoiceAsrMissing;
            AsrStatusText.Visibility = state.InputEnabled ? Visibility.Visible : Visibility.Collapsed;

            List<VoiceItem> items = BuildItems(state.VoicevoxStyleId, s);
            StyleComboBox.ItemsSource = items;
            StyleComboBox.SelectedItem = items.First(i => i.StyleId == state.VoicevoxStyleId);
            StyleComboBox.IsEnabled = state.OutputEnabled && voicevoxAvailable;
            TestButton.IsEnabled = state.OutputEnabled && voicevoxAvailable && state.VoicevoxStyleId is not null && !testing;
            RecheckButton.IsEnabled = state.OutputEnabled;
        }
        finally
        {
            refreshing = false;
        }
    }

    private List<VoiceItem> BuildItems(int? selected, SettingsStrings s)
    {
        var items = new List<VoiceItem> { new(null, s.VoiceStyleNone) };
        items.AddRange(voices.Select(v => new VoiceItem(v.StyleId, v.Label)));
        // A saved voice that VOICEVOX did not list (not started, or not installed) stays selectable by number.
        if (selected is int id && !voices.Any(v => v.StyleId == id))
            items.Add(new VoiceItem(id, s.VoiceStyleUnknownTemplate.Replace("{id}", id.ToString(), StringComparison.Ordinal)));
        return items;
    }

    private async Task LoadVoicesAsync()
    {
        SettingsStrings s = host.SettingsStrings;
        if (OutputEnabledCheckBox.IsChecked != true)
        {
            VoicevoxStatusText.Text = string.Empty;
            return;
        }
        loading?.Cancel();
        var cts = new CancellationTokenSource();
        loading = cts;
        VoicevoxStatusText.Text = s.VoiceVoicevoxChecking;
        RecheckButton.IsEnabled = false;
        VoicevoxVoicesResult result = await host.GetVoicevoxVoicesAsync(cts.Token);
        if (cts.IsCancellationRequested) return;
        voicevoxAvailable = result.Available;
        voices = result.Voices;
        VoicevoxStatusText.Text = result.Available
            ? s.VoiceVoicevoxConnectedTemplate.Replace("{count}", result.Voices.Count.ToString(), StringComparison.Ordinal)
            : s.VoiceVoicevoxUnavailable;
        ShowState();
    }

    // Checked/Unchecked (not Click) so that mouse, keyboard and UI Automation toggles all save.
    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (refreshing) return;
        Save();
        if (sender == OutputEnabledCheckBox) _ = LoadVoicesAsync();
    }

    private void StyleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing) return;
        Save();
    }

    private void Save()
    {
        bool output = OutputEnabledCheckBox.IsChecked == true;
        int? styleId = StyleComboBox.SelectedItem is VoiceItem item ? item.StyleId : host.GetVoiceState().VoicevoxStyleId;
        VoiceSaveResult result = host.SaveVoiceSettings(InputEnabledCheckBox.IsChecked == true, output, styleId);
        string message = result.Message;
        if (result.Succeeded && output && styleId is null)
            message += " " + host.SettingsStrings.VoiceStyleRequired;
        ShowResult(message);
        // Reflect what was actually saved (a failed change goes back to the stored value).
        ShowState();
    }

    private async void Recheck_Click(object sender, RoutedEventArgs e) => await LoadVoicesAsync();

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (testing || StyleComboBox.SelectedItem is not VoiceItem { StyleId: int styleId }) return;
        testing = true;
        TestButton.IsEnabled = false;
        try
        {
            bool ok = await host.TestVoiceAsync(styleId);
            if (!ok) ShowResult(host.SettingsStrings.VoiceTestFailed);
        }
        finally
        {
            testing = false;
            ShowState();
        }
    }

    private void ShowResult(string message)
    {
        ResultText.Text = message;
        ResultText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }
}
