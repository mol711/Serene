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
    private CancellationTokenSource? testCts;

    internal VoiceSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();
        ApplyStrings();
        Refresh();
        Unloaded += (_, _) =>
        {
            loading?.Cancel();
            loading?.Dispose();
            loading = null;
            testCts?.Cancel();
            testCts?.Dispose();
            testCts = null;
        };
    }

    // Shows the saved values at once, then asks VOICEVOX for its voices.
    public void Refresh()
    {
        ShowLocations();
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
        LocationsTitleText.Text = s.VoiceLocationsTitle;
        AsrExecutableLabelText.Text = s.VoiceAsrExecutableLabel;
        AsrModelLabelText.Text = s.VoiceAsrModelLabel;
        AsrThreadsLabelText.Text = s.VoiceAsrThreadsLabel;
        VoicevoxUrlLabelText.Text = s.VoiceVoicevoxUrlLabel;
        AsrExecutableBrowseButton.Content = s.VoiceBrowseButton;
        AsrModelBrowseButton.Content = s.VoiceBrowseButton;
        LocationsHintText.Text = s.VoiceLocationsHint;
        LocationsSaveButton.Content = s.VoiceLocationsSaveButton;
        LocationsResetButton.Content = s.VoiceLocationsResetButton;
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
        loading?.Dispose();
        var cts = new CancellationTokenSource();
        loading = cts;
        VoicevoxStatusText.Text = s.VoiceVoicevoxChecking;
        RecheckButton.IsEnabled = false;
        VoicevoxVoicesResult result;
        try
        {
            result = await host.GetVoicevoxVoicesAsync(cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return;
        }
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

    // The text boxes keep what the user typed until 保存; Refresh and a successful save show what is in effect.
    private void ShowLocations()
    {
        VoiceLocations? locations = host.GetVoiceState().Locations;
        if (locations is null) return;
        AsrExecutableTextBox.Text = locations.AsrExecutable ?? string.Empty;
        AsrModelTextBox.Text = locations.AsrModel ?? string.Empty;
        AsrThreadsTextBox.Text = locations.AsrThreads.ToString(System.Globalization.CultureInfo.InvariantCulture);
        VoicevoxUrlTextBox.Text = locations.VoicevoxUrl;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        SettingsStrings s = host.SettingsStrings;
        TextBox target = sender == AsrModelBrowseButton ? AsrModelTextBox : AsrExecutableTextBox;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = sender == AsrModelBrowseButton ? s.VoiceModelFilter : s.VoiceExecutableFilter,
            CheckFileExists = true
        };
        string current = (target.Text ?? string.Empty).Trim();
        try
        {
            string? folder = current.Length > 0 ? System.IO.Path.GetDirectoryName(current) : null;
            if (folder is not null && System.IO.Directory.Exists(folder)) dialog.InitialDirectory = folder;
        }
        catch (ArgumentException) { }
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) target.Text = dialog.FileName;
    }

    private void LocationsSave_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse((AsrThreadsTextBox.Text ?? string.Empty).Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int threads))
            threads = 0; // rejected by the host with the threads message
        SaveLocations(new VoiceLocations(AsrExecutableTextBox.Text, AsrModelTextBox.Text, threads, VoicevoxUrlTextBox.Text ?? string.Empty));
    }

    private void LocationsReset_Click(object sender, RoutedEventArgs e) =>
        SaveLocations(new VoiceLocations(null, null, new VoiceSettings().AsrThreads, VoiceSettings.DefaultVoicevoxUrl));

    private void SaveLocations(VoiceLocations locations)
    {
        VoiceSaveResult result = host.SaveVoiceLocations(locations);
        ShowResult(result.Message);
        if (!result.Succeeded) return;
        ShowLocations();
        ShowState();
        _ = LoadVoicesAsync();
    }

    private async void Recheck_Click(object sender, RoutedEventArgs e)
    {
        try { await LoadVoicesAsync(); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (testing || StyleComboBox.SelectedItem is not VoiceItem { StyleId: int styleId }) return;
        testing = true;
        TestButton.IsEnabled = false;
        testCts?.Cancel();
        testCts?.Dispose();
        var cts = new CancellationTokenSource();
        testCts = cts;
        try
        {
            bool ok = await host.TestVoiceAsync(styleId, cts.Token);
            if (!cts.IsCancellationRequested && !ok) ShowResult(host.SettingsStrings.VoiceTestFailed);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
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
