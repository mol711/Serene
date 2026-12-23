#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Serene.Desktop.Settings;

public partial class ModelsPersonasSectionView : UserControl
{
    private sealed record PersonaChoice(string PersonaId, string Label);

    private const string StartupRadioGroupName = "SereneStartupModelGroup";

    private readonly ISettingsHost host;
    private bool isBusy;
    private string? lastSignature;
    private bool offlineInfoShown;
    private bool isRendering;

    internal ModelsPersonasSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();
        ApplyStrings();
        Refresh();
    }

    private void ApplyStrings()
    {
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.ModelsSectionTitle;
        SectionDescriptionText.Text = s.ModelsSectionDescription;
        OpenPersonasFolderButton.Content = s.ModelsOpenPersonasFolderButton;
        AddVrmButton.Content = s.ModelsAddVrmButton;
    }

    public void Refresh() => Refresh(force: false);

    // Rebuilds the rows only when what they show changed. Pipe B state updates arrive often (character actions),
    // and rebuilding every time would close an open persona list and make the rows flicker.
    public void Refresh(bool force)
    {
        SettingsStrings s = host.SettingsStrings;
        // Buttons stay enabled while busy (no flicker); a click during an operation is refused with a message.
        AddVrmButton.Content = s.ModelsAddVrmButton;

        ModelsPersonasViewState state = host.GetModelsPersonasState();
        if (state.UnityConnected && offlineInfoShown)
            HideActionMessages();

        string signature = BuildSignature(state);
        if (!force && string.Equals(signature, lastSignature, StringComparison.Ordinal))
            return;
        lastSignature = signature;
        List<PersonaChoice> personaChoices = BuildPersonaChoices(state.AvailablePersonas);

        isRendering = true;
        try
        {
            ModelsListPanel.Children.Clear();
            foreach (ModelRosterRowView row in state.Models)
            {
                ModelsListPanel.Children.Add(BuildModelCard(row, personaChoices, s));
            }
        }
        finally
        {
            isRendering = false;
        }
    }

    private Border BuildModelCard(ModelRosterRowView row, List<PersonaChoice> personaChoices, SettingsStrings s)
    {
        var card = new Border();
        string cardStyleKey = row.IsActive ? "SettingsModelActiveCardStyle" : "SettingsMcpCardStyle";
        if (TryFindResource(cardStyleKey) is Style cardStyle)
            card.Style = cardStyle;

        var dock = new DockPanel { LastChildFill = true };

        // Right controls: Persona selector (M-1) + Delete button for added models only (M-2)
        var rightPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightPanel, Dock.Right);

        var personaLabel = new TextBlock { Text = s.ModelsPersonaLabel };
        if (TryFindResource("SettingsLabelTextStyle") is Style labelStyle)
            personaLabel.Style = labelStyle;
        if (TryFindResource("SettingsModelPersonaLabelMargin") is Thickness personaLabelMargin)
            personaLabel.Margin = personaLabelMargin;
        rightPanel.Children.Add(personaLabel);

        var personaCombo = new ComboBox
        {
            ItemsSource = personaChoices,
            DisplayMemberPath = nameof(PersonaChoice.Label),
            SelectedValuePath = nameof(PersonaChoice.PersonaId),
            SelectedValue = row.EffectivePersonaId,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (TryFindResource("SettingsFormComboBoxStyle") is Style comboStyle)
            personaCombo.Style = comboStyle;
        if (TryFindResource("SettingsModelPersonaComboWidth") is double comboWidth)
            personaCombo.Width = comboWidth;

        string capturedModelId = row.ModelId;
        personaCombo.SelectionChanged += (_, _) =>
        {
            if (personaCombo.SelectedValue is not string nextPersonaId) return;
            if (string.Equals(nextPersonaId, row.EffectivePersonaId, StringComparison.Ordinal)) return;
            HideActionError();
            ModelOperationResult result = host.SetModelPersona(capturedModelId, nextPersonaId);
            if (!result.Succeeded)
                ShowActionError(s.FormatModelOperationError(result));
        };
        rightPanel.Children.Add(personaCombo);

        // Persona look page (2026-12-15): colours, icon shapes and pictures of the persona chosen on the left.
        var lookBtn = new Button
        {
            Content = s.ModelsLookButton,
            ToolTip = s.ModelsLookTooltip,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (TryFindResource("ChatSecondaryButtonStyle") is Style lookStyle)
            lookBtn.Style = lookStyle;
        if (TryFindResource("SettingsButtonGapMargin") is Thickness lookMargin)
            lookBtn.Margin = lookMargin;
        lookBtn.Click += (_, _) =>
        {
            if (personaCombo.SelectedValue is string personaId)
                OpenPersonaLook(personaId);
        };
        rightPanel.Children.Add(lookBtn);

        if (!row.Bundled)
        {
            var deleteBtn = new Button
            {
                Content = s.ModelsDeleteButton,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (TryFindResource("ChatSecondaryButtonStyle") is Style secondaryStyle)
                deleteBtn.Style = secondaryStyle;
            if (TryFindResource("SettingsButtonGapMargin") is Thickness deleteMargin)
                deleteBtn.Margin = deleteMargin;
            deleteBtn.Click += async (_, _) =>
            {
                try { await DeleteModelWithConfirmAsync(row); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { ShowActionError(ex.Message); }
            };

            // Added VRMs may have their own app icon (bundled ones use their persona's icon).
            var iconBtn = new Button
            {
                Content = s.ModelsIconButton,
                ToolTip = s.ModelsIconTooltip,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (TryFindResource("ChatSecondaryButtonStyle") is Style iconStyle)
                iconBtn.Style = iconStyle;
            if (TryFindResource("SettingsButtonGapMargin") is Thickness iconMargin)
                iconBtn.Margin = iconMargin;
            iconBtn.Click += (_, _) => ChooseModelIcon(row);
            rightPanel.Children.Add(iconBtn);

            if (row.HasIcon)
            {
                var clearIconBtn = new Button
                {
                    Content = s.ModelsIconClearButton,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (TryFindResource("ChatSecondaryButtonStyle") is Style clearStyle)
                    clearIconBtn.Style = clearStyle;
                if (TryFindResource("SettingsButtonGapMargin") is Thickness clearMargin)
                    clearIconBtn.Margin = clearMargin;
                clearIconBtn.Click += (_, _) => ClearModelIcon(row);
                rightPanel.Children.Add(clearIconBtn);
            }

            rightPanel.Children.Add(deleteBtn);
        }

        dock.Children.Add(rightPanel);

        // Left: Active/startup model radio button (M-1)
        var startupRadio = new RadioButton
        {
            GroupName = StartupRadioGroupName,
            IsChecked = row.IsRadioSelected,
            ToolTip = s.ModelsStartupRadioTooltip
        };
        if (TryFindResource("SettingsModelRadioStyle") is Style radioStyle)
            startupRadio.Style = radioStyle;
        DockPanel.SetDock(startupRadio, Dock.Left);
        startupRadio.Checked += async (_, _) =>
        {
            if (isRendering || row.IsRadioSelected) return;
            if (RejectIfBusy())
            {
                // Put the radio back to the model that is really selected.
                _ = Dispatcher.BeginInvoke(new Action(() => Refresh(force: true)));
                return;
            }
            try { await SelectModelAsync(capturedModelId); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
            catch (Exception ex) { ShowActionError(ex.Message); }
        };
        dock.Children.Add(startupRadio);

        // Center: Model display name, active badge (right next to name), type badge (同梱 / 追加), and optional status note
        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var titleRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var nameText = new TextBlock { Text = row.DisplayName };
        if (TryFindResource("SettingsModelNameTextStyle") is Style nameStyle)
            nameText.Style = nameStyle;
        titleRow.Children.Add(nameText);

        if (row.IsActive)
        {
            titleRow.Children.Add(CreateBadge(
                s.ModelsActiveBadge,
                "SettingsModelActiveBadgeBorderStyle",
                "SettingsModelActiveBadgeTextStyle"));
        }

        titleRow.Children.Add(CreateBadge(
            row.Bundled ? s.ModelsTypeBundled : s.ModelsTypeAdded,
            "SettingsFormBadgeBorderStyle",
            "SettingsFormBadgeTextStyle"));

        infoStack.Children.Add(titleRow);

        if (row.ShowUnityStoppedNote)
        {
            var noteText = new TextBlock { Text = s.ModelsUnityStoppedNote };
            if (TryFindResource("SettingsMutedTextStyle") is Style mutedStyle)
                noteText.Style = mutedStyle;
            if (TryFindResource("SettingsModelNoteMargin") is Thickness noteMargin)
                noteText.Margin = noteMargin;
            infoStack.Children.Add(noteText);
        }
        else if (!string.IsNullOrWhiteSpace(row.FailureReason))
        {
            var failText = new TextBlock { Text = s.FormatModelLoadFailedNote(row.FailureReason) };
            if (TryFindResource("SettingsFormErrorTextStyle") is Style errStyle)
                failText.Style = errStyle;
            if (TryFindResource("SettingsModelNoteMargin") is Thickness failMargin)
                failText.Margin = failMargin;
            infoStack.Children.Add(failText);
        }

        dock.Children.Add(infoStack);
        card.Child = dock;
        return card;
    }

    private Border CreateBadge(string text, string borderStyleKey, string textStyleKey)
    {
        var border = new Border();
        if (TryFindResource(borderStyleKey) is Style borderStyle)
            border.Style = borderStyle;
        if (TryFindResource("SettingsFormInlineGapMargin") is Thickness gapMargin)
            border.Margin = gapMargin;

        var label = new TextBlock { Text = text };
        if (TryFindResource(textStyleKey) is Style textStyle)
            label.Style = textStyle;

        border.Child = label;
        return border;
    }

    private static List<PersonaChoice> BuildPersonaChoices(IReadOnlyList<PersonaOptionInfo> personas)
    {
        var list = new List<PersonaChoice>(personas.Count);
        var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (PersonaOptionInfo p in personas)
        {
            nameCounts[p.DisplayName] = nameCounts.TryGetValue(p.DisplayName, out int count) ? count + 1 : 1;
        }

        foreach (PersonaOptionInfo p in personas)
        {
            string label = nameCounts[p.DisplayName] > 1
                ? $"{p.DisplayName} ({p.PersonaId})"
                : p.DisplayName;
            list.Add(new PersonaChoice(p.PersonaId, label));
        }
        return list;
    }

    private async void AddVrm_Click(object sender, RoutedEventArgs e)
    {
        if (RejectIfBusy()) return;
        HideActionError();

        SettingsStrings s = host.SettingsStrings;
        Window? owner = Window.GetWindow(this);
        var fileDialog = new OpenFileDialog
        {
            Title = s.ModelsAddDialogTitle,
            Filter = s.ModelsAddDialogFilter
        };
        if (fileDialog.ShowDialog(owner) != true)
            return;

        string sourcePath = fileDialog.FileName;
        (bool preValid, string? preReason) = host.ValidateVrmFile(sourcePath);
        if (!preValid)
        {
            ShowActionError(s.FormatModelFailureReason(preReason));
            return;
        }

        string defaultName = Path.GetFileNameWithoutExtension(sourcePath);
        var nameDialog = new VrmDisplayNameDialog(s, defaultName)
        {
            Owner = owner
        };
        if (nameDialog.ShowDialog() != true)
            return;

        isBusy = true;
        try
        {
            ModelOperationResult result = await host.AddVrmModelAsync(sourcePath, nameDialog.DisplayNameResult);
            if (!result.Succeeded)
                ShowActionError(s.FormatModelOperationError(result));
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"AddVrm_Click failed: {ex}");
            ShowActionError(ex.Message);
        }
        finally
        {
            isBusy = false;
            Refresh(force: true);
        }
    }

    private void OpenPersonaLook(string personaId)
    {
        if (!PersonaStore.IsValidPersonaId(personaId)) return;
        HideActionMessages();
        var dialog = new PersonaLookDialog(host, personaId) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }

    private void ChooseModelIcon(ModelRosterRowView row)
    {
        if (row.Bundled || RejectIfBusy()) return;
        HideActionError();

        SettingsStrings s = host.SettingsStrings;
        var fileDialog = new OpenFileDialog
        {
            Title = s.ModelsIconDialogTitle,
            Filter = s.ModelsIconDialogFilter
        };
        if (fileDialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        ModelOperationResult result = host.SetVrmModelIcon(row.ModelId, fileDialog.FileName);
        if (!result.Succeeded)
            ShowActionError(s.FormatModelOperationError(result));
        Refresh(force: true);
    }

    private void ClearModelIcon(ModelRosterRowView row)
    {
        if (row.Bundled || RejectIfBusy()) return;
        HideActionError();

        ModelOperationResult result = host.ClearVrmModelIcon(row.ModelId);
        if (!result.Succeeded)
            ShowActionError(host.SettingsStrings.FormatModelOperationError(result));
        Refresh(force: true);
    }

    private async Task DeleteModelWithConfirmAsync(ModelRosterRowView row)
    {
        if (row.Bundled || RejectIfBusy()) return;
        HideActionError();

        SettingsStrings s = host.SettingsStrings;
        Window? owner = Window.GetWindow(this);
        string message = s.FormatModelDeleteConfirm(row.DisplayName);
        MessageBoxResult confirm = owner is not null
            ? MessageBox.Show(owner, message, s.ModelsDeleteConfirmTitle, MessageBoxButton.OKCancel, MessageBoxImage.Warning)
            : MessageBox.Show(message, s.ModelsDeleteConfirmTitle, MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK)
            return;

        isBusy = true;
        try
        {
            ModelOperationResult result = await host.RemoveVrmModelAsync(row.ModelId);
            if (!result.Succeeded)
                ShowActionError(s.FormatModelOperationError(result));
        }
        finally
        {
            isBusy = false;
            Refresh(force: true);
        }
    }

    private void OpenPersonasFolder_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.OpenPersonasFolder(owner);
    }

    private async Task SelectModelAsync(string modelId)
    {
        if (isBusy) return;
        HideActionMessages();

        SettingsStrings s = host.SettingsStrings;
        isBusy = true;
        try
        {
            ModelOperationResult result = await host.SelectModelAsync(modelId);
            if (!result.Succeeded)
            {
                ShowActionError(s.FormatModelOperationError(result));
            }
            else if (result.SavedStartupOnlyOffline)
            {
                ShowActionInfo(s.ModelsOfflineStartupSavedMessage);
                offlineInfoShown = true;
            }
        }
        finally
        {
            isBusy = false;
            Refresh(force: true);
        }
    }

    // Refuses a new operation while another one runs, without disabling the buttons (U3 follow-up).
    private bool RejectIfBusy()
    {
        if (!isBusy) return false;
        ShowActionInfo(host.SettingsStrings.ModelsBusyMessage);
        return true;
    }

    private void ShowActionError(string message)
    {
        ActionInfoText.Text = string.Empty;
        ActionInfoText.Visibility = Visibility.Collapsed;
        ActionErrorText.Text = message;
        ActionErrorText.Visibility = Visibility.Visible;
    }

    private void ShowActionInfo(string message)
    {
        ActionErrorText.Text = string.Empty;
        ActionErrorText.Visibility = Visibility.Collapsed;
        ActionInfoText.Text = message;
        ActionInfoText.Visibility = Visibility.Visible;
    }

    private void HideActionError() => HideActionMessages();

    private static string BuildSignature(ModelsPersonasViewState state) =>
        string.Join("|",
            state.UnityConnected, state.ActiveModelId, state.StartupModelId,
            string.Join(";", state.Models.Select(m => m.ToString())),
            string.Join(";", state.AvailablePersonas.Select(p => p.ToString())));

    private void HideActionMessages()
    {
        offlineInfoShown = false;
        ActionErrorText.Text = string.Empty;
        ActionErrorText.Visibility = Visibility.Collapsed;
        ActionInfoText.Text = string.Empty;
        ActionInfoText.Visibility = Visibility.Collapsed;
    }
}
