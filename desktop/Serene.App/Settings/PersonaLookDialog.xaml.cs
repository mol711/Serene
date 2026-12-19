#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Serene.Desktop.Settings;

// Persona look page (2026-12-15, the user's request), opened from a model's "見た目" button in 「モデルと人格」.
// Edits the persona folder's theme.json, icon.ico, face.png and background.png (Services/PersonaLookEditor.cs) with a
// preview of the chat window. Nothing is written until 保存; saving repaints the app at once when the persona is in use.
public partial class PersonaLookDialog : Window
{
    private const string DefaultId = "default";
    private const string CustomId = "custom";
    private const int FaceMaxSide = 512;
    private const int BackgroundMaxSide = 2560;

    private sealed record PresetChoice(string Id, string Label);
    private sealed record ShapeChoice(string Id, string Label, Geometry? Fill, Geometry? Stroke, string? PathData);

    // One colour group (gold, background, ...): its text boxes and swatches.
    private sealed class ColorGroup
    {
        public required string Key { get; init; }
        public required List<TextBox> Boxes { get; init; }
        public required List<Border> Swatches { get; init; }
        public List<string> Values() => Boxes.Select(b => (b.Text ?? string.Empty).Trim()).Where(v => v.Length > 0).ToList();
        public void Set(IReadOnlyList<string>? values)
        {
            for (int i = 0; i < Boxes.Count; i++)
                Boxes[i].Text = values is not null && i < values.Count ? values[i] : string.Empty;
        }
    }

    // One icon slot (power, settings, chat).
    private sealed class IconSlot
    {
        public required string Key { get; init; }
        public required ComboBox Combo { get; init; }
        public required TextBox CustomBox { get; init; }
        public required UIElement CustomPanel { get; init; }
        public string? PathData()
        {
            if (Combo.SelectedItem is not ShapeChoice choice || choice.Id == DefaultId) return null;
            if (choice.Id == CustomId)
            {
                string text = (CustomBox.Text ?? string.Empty).Trim();
                return text.Length == 0 ? null : text;
            }
            return choice.PathData;
        }
    }

    // One picture (app icon, face, background): what is there now and what saving will do.
    private sealed class PictureSlot
    {
        public required string FileKind { get; init; }
        public required TextBlock Status { get; init; }
        public required Button RemoveButton { get; init; }
        public PersonaPictureState Current { get; set; } = new(PersonaPictureSource.None, null);
        public PersonaPictureChange Change { get; set; } = PersonaPictureChange.Keep;
        public ImageSource? CurrentImage { get; set; }
        public ImageSource? StagedImage { get; set; }
        public ImageSource? Effective => Change.Kind switch
        {
            PersonaPictureChangeKind.Replace => StagedImage,
            PersonaPictureChangeKind.Remove => null,
            _ => CurrentImage,
        };
    }

    private readonly ISettingsHost host;
    private readonly SettingsStrings s;
    private readonly string personaId;
    private readonly List<ColorGroup> colorGroups = new();
    private readonly List<IconSlot> iconSlots = new();
    private readonly Dictionary<string, PictureSlot> pictures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CheckBox Use, Slider Value, TextBlock Text)> traitRows = new(StringComparer.Ordinal);
    private PersonaProfileEditState? profileState;
    private Slider opacitySlider = null!;
    private TextBlock opacityValueText = null!;
    private bool updating;

    internal PersonaLookDialog(ISettingsHost host, string personaId)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        this.personaId = personaId;
        s = host.SettingsStrings;
        InitializeComponent();
        SereneWindowChrome.Apply(this, showMinimize: false);

        profileState = host.GetPersonaProfile(personaId);
        string personaName = profileState.Draft.Name;
        Title = s.FormatPersonaLookTitle(personaName);
        DescriptionText.Text = s.PersonaLookDescription;
        ProfileHeadingText.Text = s.PersonaProfileHeading;
        LoadBundledButton.Content = s.PersonaProfileLoadBundledButton;
        LoadBundledButton.ToolTip = s.PersonaProfileLoadBundledHint;
        LoadBundledButton.Visibility = profileState.Bundled is null ? Visibility.Collapsed : Visibility.Visible;
        NameLabelText.Text = s.PersonaProfileNameLabel;
        DescriptionLabelText.Text = s.PersonaProfileDescriptionLabel;
        DescriptionHintText.Text = s.PersonaProfileDescriptionHint;
        TraitsLabelText.Text = s.PersonaProfileTraitsLabel;
        TraitsHintText.Text = s.PersonaProfileTraitsHint;
        TopicsLabelText.Text = s.PersonaProfileTopicsLabel;
        TopicsHintText.Text = s.PersonaProfileTopicsHint;
        MemoryLabelText.Text = s.PersonaMemoryLabel;
        OpenMemoryButton.Content = s.PersonaMemoryOpenButton;
        MemoryHintText.Text = s.PersonaMemoryHint;
        AppearanceHeadingText.Text = s.PersonaLookAppearanceHeading;
        ColorsHeadingText.Text = s.PersonaLookColorsHeading;
        PresetLabelText.Text = s.PersonaLookPresetLabel;
        ColorsHintText.Text = s.PersonaLookColorsHint;
        IconsHeadingText.Text = s.PersonaLookIconsHeading;
        PicturesHeadingText.Text = s.PersonaLookPicturesHeading;
        PreviewHeadingText.Text = s.PersonaLookPreviewHeading;
        PreviewTitleText.Text = personaName;
        PreviewSidebarText.Text = s.PersonaLookPreviewSidebar;
        PreviewMessageText.Text = s.PersonaLookPreviewMessage;
        ResetButton.Content = s.PersonaLookResetButton;
        CancelButton.Content = s.PersonaLookCancelButton;
        SaveButton.Content = s.PersonaLookSaveButton;

        var presets = new List<PresetChoice> { new(DefaultId, s.PersonaLookPresetName(DefaultId)) };
        presets.AddRange(PersonaLookPresets.Colors.Select(p => new PresetChoice(p.Id, s.PersonaLookPresetName(p.Id))));
        presets.Add(new PresetChoice(CustomId, s.PersonaLookPresetCustom));
        PresetCombo.ItemsSource = presets;

        BuildTraitRows();
        BuildColorRows();
        BuildIconRows();
        BuildPictureRows();
        LoadProfile(profileState.Draft);
        LoadState(host.GetPersonaLook(personaId));
    }

    // ---------- persona (persona.json) ----------

    // Opens the persona's memory folder (kb) in Explorer; nothing in this dialog is saved by it.
    private void OpenMemory_Click(object sender, RoutedEventArgs e) => host.OpenPersonaMemoryFolder(this, personaId);

    private void BuildTraitRows()
    {
        foreach (string key in PersonaTraitKeys.All)
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var use = new CheckBox { Content = s.PersonaTraitName(key), Width = 140, VerticalAlignment = VerticalAlignment.Center };
            ApplyStyle(use, "SettingsFormCheckBoxStyle");
            use.Foreground = (Brush)FindResource("SettingsValueTextBrush");
            DockPanel.SetDock(use, Dock.Left);
            row.Children.Add(use);
            var valueText = new TextBlock { Width = 44, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
            ApplyStyle(valueText, "SettingsValueTextStyle");
            DockPanel.SetDock(valueText, Dock.Right);
            row.Children.Add(valueText);
            var slider = new Slider
            {
                Minimum = 0, Maximum = 1, SmallChange = 0.05, LargeChange = 0.1, Width = 240, Value = 0.5,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
            };
            slider.ValueChanged += (_, _) => { valueText.Text = slider.Value.ToString("0.00"); if (!updating) use.IsChecked = true; };
            use.Checked += (_, _) => slider.Opacity = 1;
            use.Unchecked += (_, _) => slider.Opacity = 0.4;
            row.Children.Add(slider);
            TraitRowsPanel.Children.Add(row);
            traitRows[key] = (use, slider, valueText);
        }
    }

    private void LoadProfile(PersonaProfileDraft draft)
    {
        updating = true;
        try
        {
            NameTextBox.Text = draft.Name;
            DescriptionTextBox.Text = draft.Description;
            TopicsTextBox.Text = string.Join(Environment.NewLine, draft.SearchTopics);
            foreach ((string key, (CheckBox use, Slider slider, TextBlock text)) in traitRows)
            {
                bool has = draft.Traits.TryGetValue(key, out double value);
                use.IsChecked = has;
                slider.Value = has ? value : 0.5;
                slider.Opacity = has ? 1 : 0.4;
                text.Text = slider.Value.ToString("0.00");
            }
        }
        finally
        {
            updating = false;
        }
    }

    private PersonaProfileDraft BuildProfileDraft() => new(
        NameTextBox.Text ?? string.Empty,
        DescriptionTextBox.Text ?? string.Empty,
        traitRows.Where(r => r.Value.Use.IsChecked == true).ToDictionary(r => r.Key, r => Math.Round(r.Value.Value.Value, 2), StringComparer.Ordinal),
        PersonaProfileEditor.ParseTopics(TopicsTextBox.Text));

    private void Profile_Changed(object sender, TextChangedEventArgs e)
    {
        if (updating || opacitySlider is null) return;
        UpdatePreview();
    }

    private void LoadBundled_Click(object sender, RoutedEventArgs e)
    {
        if (profileState?.Bundled is { } bundled) LoadProfile(bundled);
        UpdatePreview();
    }

    // ---------- building the form ----------

    private void BuildColorRows()
    {
        AddColorGroup("gold", s.PersonaLookGoldLabel, 3);
        AddColorGroup("background", s.PersonaLookBackgroundLabel, 2);
        AddColorGroup("sidebar", s.PersonaLookSidebarLabel, 2);
        AddColorGroup("band", s.PersonaLookBandLabel, 1);
        AddColorGroup("outer", s.PersonaLookOuterLabel, 1);
    }

    private void AddColorGroup(string key, string label, int count)
    {
        var group = new ColorGroup { Key = key, Boxes = new List<TextBox>(), Swatches = new List<Border>() };
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var labelText = new TextBlock { Text = label, Width = 140, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        ApplyStyle(labelText, "SettingsFormInlineFieldLabelStyle");
        DockPanel.SetDock(labelText, Dock.Left);
        row.Children.Add(labelText);

        var boxes = new WrapPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < count; i++)
        {
            var swatch = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("SettingsInputBorderBrush"), Margin = new Thickness(i == 0 ? 0 : 10, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var box = new TextBox { Width = 88, VerticalAlignment = VerticalAlignment.Center, MaxLength = 9 };
            ApplyStyle(box, "SettingsFormTextBoxStyle");
            box.Margin = new Thickness(0);
            box.TextChanged += (_, _) => OnColorEdited();
            group.Boxes.Add(box);
            group.Swatches.Add(swatch);
            boxes.Children.Add(swatch);
            boxes.Children.Add(box);
        }
        row.Children.Add(boxes);
        ColorRowsPanel.Children.Add(row);
        colorGroups.Add(group);
    }

    private void BuildIconRows()
    {
        AddIconSlot("power", s.PersonaLookPowerIconLabel, null, DefaultGeometry("IconPowerStroke"));
        AddIconSlot("settings", s.PersonaLookSettingsIconLabel, DefaultGeometry("IconGearFill"), DefaultGeometry("IconGearStroke"));
        AddIconSlot("chat", s.PersonaLookChatIconLabel, null, DefaultGeometry("IconChatStroke"));
    }

    private void AddIconSlot(string key, string label, Geometry? defaultFill, Geometry? defaultStroke)
    {
        var choices = new List<ShapeChoice> { new(DefaultId, s.PersonaLookShapeDefault, defaultFill, defaultStroke, null) };
        choices.AddRange(PersonaLookPresets.Shapes.Select(shape =>
            new ShapeChoice(shape.Id, s.PersonaLookShapeName(shape.Id), null, ParseGeometry(shape.PathData), shape.PathData)));
        choices.Add(new ShapeChoice(CustomId, s.PersonaLookShapeCustom, null, null, null));

        var container = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var row = new DockPanel();
        var labelText = new TextBlock { Text = label, Width = 140, VerticalAlignment = VerticalAlignment.Center };
        ApplyStyle(labelText, "SettingsFormInlineFieldLabelStyle");
        DockPanel.SetDock(labelText, Dock.Left);
        row.Children.Add(labelText);
        var combo = new ComboBox
        {
            ItemsSource = choices, ItemTemplate = (DataTemplate)FindResource("ShapeChoiceTemplate"),
            Width = 240, HorizontalAlignment = HorizontalAlignment.Left
        };
        ApplyStyle(combo, "SettingsFormComboBoxStyle");
        row.Children.Add(combo);
        container.Children.Add(row);

        var customPanel = new StackPanel { Margin = new Thickness(140, 6, 0, 0), Visibility = Visibility.Collapsed };
        var customBox = new TextBox();
        ApplyStyle(customBox, "SettingsFormTextBoxStyle");
        var hint = new TextBlock { Text = s.PersonaLookCustomPathHint, TextWrapping = TextWrapping.Wrap };
        ApplyStyle(hint, "SettingsMutedTextStyle");
        customPanel.Children.Add(customBox);
        customPanel.Children.Add(hint);
        container.Children.Add(customPanel);
        IconRowsPanel.Children.Add(container);

        var slot = new IconSlot { Key = key, Combo = combo, CustomBox = customBox, CustomPanel = customPanel };
        combo.SelectionChanged += (_, _) =>
        {
            customPanel.Visibility = combo.SelectedItem is ShapeChoice { Id: CustomId } ? Visibility.Visible : Visibility.Collapsed;
            if (!updating) UpdatePreview();
        };
        customBox.TextChanged += (_, _) => { if (!updating) UpdatePreview(); };
        iconSlots.Add(slot);
    }

    private void BuildPictureRows()
    {
        AddPictureRow(PersonaLookEditor.IconFileName, s.PersonaLookAppIconLabel, s.PersonaLookAppIconHint);
        AddPictureRow(PersonaLookParser.FaceFileName, s.PersonaLookFaceLabel, s.PersonaLookFaceHint);
        AddPictureRow(PersonaLookParser.BackgroundFileName, s.PersonaLookBackgroundImageLabel, null);

        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var labelText = new TextBlock { Text = s.PersonaLookOpacityLabel, Width = 140, VerticalAlignment = VerticalAlignment.Center };
        ApplyStyle(labelText, "SettingsFormInlineFieldLabelStyle");
        DockPanel.SetDock(labelText, Dock.Left);
        row.Children.Add(labelText);
        opacityValueText = new TextBlock { Width = 44, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        ApplyStyle(opacityValueText, "SettingsValueTextStyle");
        DockPanel.SetDock(opacityValueText, Dock.Right);
        row.Children.Add(opacityValueText);
        opacitySlider = new Slider
        {
            Minimum = 0, Maximum = 1, SmallChange = 0.01, LargeChange = 0.1, Width = 240,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
        };
        opacitySlider.ValueChanged += (_, _) =>
        {
            opacityValueText.Text = $"{Math.Round(opacitySlider.Value * 100)}%";
            if (!updating) UpdatePreview();
        };
        row.Children.Add(opacitySlider);
        PictureRowsPanel.Children.Add(row);
    }

    private void AddPictureRow(string fileKind, string label, string? hint)
    {
        var container = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var row = new DockPanel();
        var labelText = new TextBlock { Text = label, Width = 140, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        ApplyStyle(labelText, "SettingsFormInlineFieldLabelStyle");
        DockPanel.SetDock(labelText, Dock.Left);
        row.Children.Add(labelText);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var choose = new Button { Content = s.PersonaLookChooseButton };
        ApplyStyle(choose, "ChatSecondaryButtonStyle");
        var remove = new Button { Content = s.PersonaLookRemoveButton, Margin = (Thickness)FindResource("SettingsButtonGapMargin") };
        ApplyStyle(remove, "ChatSecondaryButtonStyle");
        remove.Margin = (Thickness)FindResource("SettingsButtonGapMargin");
        buttons.Children.Add(choose);
        buttons.Children.Add(remove);
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        ApplyStyle(status, "SettingsMutedTextStyle");
        status.Margin = new Thickness(12, 0, 0, 0);
        buttons.Children.Add(status);
        row.Children.Add(buttons);
        container.Children.Add(row);

        if (hint is not null)
        {
            var hintText = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap };
            ApplyStyle(hintText, "SettingsMutedTextStyle");
            hintText.Margin = new Thickness(140, 4, 0, 0);
            container.Children.Add(hintText);
        }
        PictureRowsPanel.Children.Add(container);

        var slot = new PictureSlot { FileKind = fileKind, Status = status, RemoveButton = remove };
        choose.Click += (_, _) => ChoosePicture(slot);
        remove.Click += (_, _) =>
        {
            // A picture chosen here and not saved is simply dropped; the user's saved one is marked for removal.
            slot.Change = slot.Change.Kind == PersonaPictureChangeKind.Replace && slot.Current.Source != PersonaPictureSource.User
                ? PersonaPictureChange.Keep
                : PersonaPictureChange.Remove;
            slot.StagedImage = null;
            UpdatePreview();
        };
        pictures[fileKind] = slot;
    }

    // ---------- state ----------

    private void LoadState(PersonaLookEditState state)
    {
        updating = true;
        try
        {
            PersonaLookDraft d = state.Draft;
            Group("gold").Set(d.Gold);
            Group("background").Set(d.Background);
            Group("sidebar").Set(d.Sidebar);
            Group("band").Set(d.Band is null ? null : new[] { d.Band });
            Group("outer").Set(d.Outer is null ? null : new[] { d.Outer });
            PresetCombo.SelectedValue = PersonaLookPresets.MatchColors(d) ?? CustomId;
            SetShape(Slot("power"), d.PowerIcon);
            SetShape(Slot("settings"), d.SettingsIcon);
            SetShape(Slot("chat"), d.ChatIcon);
            opacitySlider.Value = d.BackgroundOpacity;
            opacityValueText.Text = $"{Math.Round(d.BackgroundOpacity * 100)}%";

            SetPicture(PersonaLookEditor.IconFileName, state.Icon);
            SetPicture(PersonaLookParser.FaceFileName, state.Face);
            SetPicture(PersonaLookParser.BackgroundFileName, state.BackgroundImage);
        }
        finally
        {
            updating = false;
        }
        UpdatePreview();
    }

    private void SetShape(IconSlot slot, string? pathData)
    {
        string id = PersonaLookPresets.MatchShape(pathData) ?? CustomId;
        slot.Combo.SelectedItem = ((IEnumerable<ShapeChoice>)slot.Combo.ItemsSource).First(c => c.Id == id);
        slot.CustomBox.Text = id == CustomId ? pathData ?? string.Empty : string.Empty;
    }

    private void SetPicture(string fileKind, PersonaPictureState current)
    {
        PictureSlot slot = pictures[fileKind];
        slot.Current = current;
        slot.Change = PersonaPictureChange.Keep;
        slot.StagedImage = null;
        slot.CurrentImage = current.Path is null ? null : LoadImage(ReadBytes(current.Path));
    }

    private PersonaLookDraft BuildDraft() => new(
        NullIfEmpty(Group("gold").Values()),
        NullIfEmpty(Group("background").Values()),
        NullIfEmpty(Group("sidebar").Values()),
        Group("band").Values().FirstOrDefault(),
        Group("outer").Values().FirstOrDefault(),
        Slot("power").PathData(),
        Slot("settings").PathData(),
        Slot("chat").PathData(),
        opacitySlider.Value);

    private static IReadOnlyList<string>? NullIfEmpty(List<string> values) => values.Count == 0 ? null : values;

    // Validation errors, including path data that passes the character check but WPF cannot draw.
    private List<string> CollectErrors(PersonaLookDraft draft)
    {
        var errors = PersonaProfileEditor.Validate(BuildProfileDraft()).ToList();
        errors.AddRange(PersonaLookEditor.Validate(draft));
        foreach (IconSlot slot in iconSlots)
        {
            string errorKey = "icons." + slot.Key;
            string? data = slot.PathData();
            if (data is not null && !errors.Contains(errorKey) && ParseGeometry(data) is null) errors.Add(errorKey);
        }
        return errors;
    }

    // ---------- events ----------

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || PresetCombo.SelectedValue is not string id || id == CustomId) return;
        updating = true;
        try
        {
            PersonaColorPreset? preset = PersonaLookPresets.Colors.FirstOrDefault(p => p.Id == id);
            Group("gold").Set(preset?.Gold);
            Group("background").Set(preset?.Background);
            Group("sidebar").Set(preset?.Sidebar);
            Group("band").Set(preset is null ? null : new[] { preset.Band });
            Group("outer").Set(preset is null ? null : new[] { preset.Outer });
        }
        finally
        {
            updating = false;
        }
        UpdatePreview();
    }

    private void OnColorEdited()
    {
        if (updating) return;
        updating = true;
        try { PresetCombo.SelectedValue = PersonaLookPresets.MatchColors(BuildDraft()) ?? CustomId; }
        finally { updating = false; }
        UpdatePreview();
    }

    private void ChoosePicture(PictureSlot slot)
    {
        var dialog = new OpenFileDialog { Title = s.PersonaLookChooseButton, Filter = s.ModelsIconDialogFilter };
        if (dialog.ShowDialog(this) != true) return;

        byte[]? bytes = slot.FileKind switch
        {
            PersonaLookEditor.IconFileName => CharacterIconImporter.TryConvert(dialog.FileName),
            PersonaLookParser.FaceFileName => CharacterIconImporter.TryConvertPng(dialog.FileName, FaceMaxSide),
            _ => CharacterIconImporter.TryConvertPng(dialog.FileName, BackgroundMaxSide),
        };
        ImageSource? image = bytes is null ? null : LoadImage(bytes);
        if (bytes is null || image is null)
        {
            ShowErrors(new[] { s.ModelsErrorInvalidIcon });
            return;
        }
        slot.Change = PersonaPictureChange.Replace(bytes);
        slot.StagedImage = image;
        UpdatePreview();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        updating = true;
        try
        {
            foreach (ColorGroup group in colorGroups) group.Set(null);
            PresetCombo.SelectedValue = DefaultId;
            foreach (IconSlot slot in iconSlots) SetShape(slot, null);
            opacitySlider.Value = PersonaLookSpec.DefaultBackgroundOpacity;
            foreach (PictureSlot slot in pictures.Values)
            {
                slot.StagedImage = null;
                // The bundled pictures cannot be removed; they are the default.
                slot.Change = slot.Current.Source == PersonaPictureSource.User ? PersonaPictureChange.Remove : PersonaPictureChange.Keep;
            }
        }
        finally
        {
            updating = false;
        }
        UpdatePreview();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        PersonaLookDraft draft = BuildDraft();
        List<string> errors = CollectErrors(draft);
        if (errors.Count > 0)
        {
            ShowErrors(errors.Select(s.FormatPersonaLookError));
            return;
        }

        PersonaLookSaveResult profileResult = host.SavePersonaProfile(personaId, BuildProfileDraft());
        if (!profileResult.Succeeded)
        {
            ShowErrors(profileResult.Errors.Select(s.FormatPersonaLookError));
            return;
        }

        PersonaLookSaveResult result = host.SavePersonaLook(personaId, new PersonaLookSaveRequest(
            draft,
            pictures[PersonaLookEditor.IconFileName].Change,
            pictures[PersonaLookParser.FaceFileName].Change,
            pictures[PersonaLookParser.BackgroundFileName].Change));
        if (!result.Succeeded)
        {
            ShowErrors(result.Errors.Select(s.FormatPersonaLookError));
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    // ---------- preview ----------

    private void UpdatePreview()
    {
        if (updating) return;
        PersonaLookDraft draft = BuildDraft();
        List<string> errors = CollectErrors(draft);
        if (errors.Count > 0) ShowErrors(errors.Select(s.FormatPersonaLookError)); else HideErrors();

        for (int g = 0; g < colorGroups.Count; g++)
        {
            ColorGroup group = colorGroups[g];
            for (int i = 0; i < group.Boxes.Count; i++)
            {
                string text = (group.Boxes[i].Text ?? string.Empty).Trim();
                group.Swatches[i].Background = PersonaLookParser.IsColor(text) ? Solid(text) : Brushes.Transparent;
            }
        }

        bool valid(string key) => !errors.Contains(key);
        Brush gold = draft.Gold is { } goldColors && valid(PersonaLookEditor.ErrorGold)
            ? Gradient(goldColors, new Point(0, 0), new Point(1, 1)) : DefaultBrush("SereneGoldBrush");
        Brush line = draft.Gold is { } lineColors && valid(PersonaLookEditor.ErrorGold)
            ? Gradient(lineColors, new Point(0, 0), new Point(1, 1)) : DefaultBrush("SereneGoldLineBrush");
        Brush main = draft.Background is { } bg && valid(PersonaLookEditor.ErrorBackground)
            ? Gradient(bg, new Point(0, 0), new Point(1, 1)) : DefaultBrush("SereneMainBackgroundBrush");
        Brush sidebar = draft.Sidebar is { } sb && valid(PersonaLookEditor.ErrorSidebar)
            ? Gradient(sb, new Point(0, 0), new Point(0.6, 1)) : DefaultBrush("SereneSidebarBackgroundBrush");
        Brush band = draft.Band is { } bandColor && valid(PersonaLookEditor.ErrorBand) ? Solid(bandColor) : DefaultBrush("SereneBandBackgroundBrush");
        Brush outer = draft.Outer is { } outerColor && valid(PersonaLookEditor.ErrorOuter) ? Solid(outerColor) : DefaultBrush("SereneOuterBackgroundBrush");

        string previewName = (NameTextBox.Text ?? string.Empty).Trim();
        PreviewTitleText.Text = previewName.Length > 0 ? previewName : personaId;
        PreviewOuter.Background = outer;
        PreviewOuter.BorderBrush = line;
        PreviewInner.BorderBrush = line;
        PreviewBand.Background = band;
        PreviewSidebar.Background = sidebar;
        PreviewMain.Background = main;
        PreviewTitleText.Foreground = gold;
        PreviewSidebarText.Foreground = gold;
        PreviewBubble.BorderBrush = line;
        PreviewUserBubble.BorderBrush = line;
        PreviewFace.Stroke = line;

        PreviewPowerPath.Stroke = gold;
        PreviewPowerPath.Data = ShapeFor(Slot("power"), DefaultGeometry("IconPowerStroke"));
        PreviewChatPath.Stroke = gold;
        PreviewChatPath.Data = ShapeFor(Slot("chat"), DefaultGeometry("IconChatStroke"));
        bool defaultGear = Slot("settings").PathData() is null;
        PreviewGearFillPath.Fill = gold;
        PreviewGearFillPath.Data = defaultGear ? DefaultGeometry("IconGearFill") : null;
        PreviewGearStrokePath.Stroke = gold;
        PreviewGearStrokePath.Data = ShapeFor(Slot("settings"), DefaultGeometry("IconGearStroke"));

        PictureSlot icon = pictures[PersonaLookEditor.IconFileName];
        PictureSlot face = pictures[PersonaLookParser.FaceFileName];
        PictureSlot background = pictures[PersonaLookParser.BackgroundFileName];
        PreviewAppIcon.Source = icon.Effective;
        PreviewAppIcon.Visibility = icon.Effective is null ? Visibility.Collapsed : Visibility.Visible;
        ImageSource? faceImage = face.Effective ?? icon.Effective;
        PreviewFace.Fill = faceImage is null ? Brushes.Transparent : new ImageBrush(faceImage) { Stretch = Stretch.UniformToFill };
        PreviewFace.Visibility = faceImage is null ? Visibility.Collapsed : Visibility.Visible;
        PreviewBackgroundImage.Source = background.Effective;
        PreviewBackgroundImage.Opacity = opacitySlider.Value;

        foreach (PictureSlot slot in pictures.Values)
        {
            slot.Status.Text = slot.Change.Kind switch
            {
                PersonaPictureChangeKind.Replace => s.PersonaLookPictureNew,
                PersonaPictureChangeKind.Remove => s.PersonaLookPictureRemoved,
                _ => slot.Current.Source switch
                {
                    PersonaPictureSource.User => s.PersonaLookPictureUser,
                    PersonaPictureSource.Bundled => s.PersonaLookPictureBundled,
                    _ => s.PersonaLookPictureNone,
                },
            };
            slot.RemoveButton.IsEnabled = slot.Change.Kind == PersonaPictureChangeKind.Replace ||
                (slot.Change.Kind == PersonaPictureChangeKind.Keep && slot.Current.Source == PersonaPictureSource.User);
        }
    }

    private static Geometry? ShapeFor(IconSlot slot, Geometry? fallback)
    {
        string? data = slot.PathData();
        return data is null ? fallback : ParseGeometry(data) ?? fallback;
    }

    private void ShowErrors(IEnumerable<string> messages)
    {
        ErrorText.Text = string.Join(Environment.NewLine, messages.Distinct());
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideErrors()
    {
        ErrorText.Text = string.Empty;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    // ---------- helpers ----------

    private ColorGroup Group(string key) => colorGroups.First(g => g.Key == key);
    private IconSlot Slot(string key) => iconSlots.First(i => i.Key == key);

    private void ApplyStyle(FrameworkElement element, string key)
    {
        if (TryFindResource(key) is Style style) element.Style = style;
    }

    // The built-in value from Themes/Icons.xaml. The application's own resources may hold the persona in use's look
    // (MainWindow.PersonaLook), so the merged dictionaries are searched directly.
    private static object? DefaultResource(string key)
    {
        if (Application.Current is null) return null;
        foreach (ResourceDictionary dictionary in Application.Current.Resources.MergedDictionaries.Reverse())
        {
            if (dictionary.Contains(key)) return dictionary[key];
        }
        return null;
    }

    private static Geometry? DefaultGeometry(string key) => DefaultResource(key) as Geometry;
    private static Brush DefaultBrush(string key) => DefaultResource(key) as Brush ?? Brushes.Transparent;

    private static Geometry? ParseGeometry(string data)
    {
        try
        {
            Geometry geometry = Geometry.Parse(data);
            geometry.Freeze();
            return geometry;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Brush Gradient(IReadOnlyList<string> colors, Point start, Point end)
    {
        if (colors.Count == 1) return Solid(colors[0]);
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        for (int i = 0; i < colors.Count; i++)
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(colors[i]), (double)i / (colors.Count - 1)));
        brush.Freeze();
        return brush;
    }

    private static Brush Solid(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    // Reads a picture without keeping the file open; null when it cannot be read.
    private static byte[]? ReadBytes(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // Decodes PNG or ICO bytes; for an icon, the largest size.
    private static ImageSource? LoadImage(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapFrame frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or FileFormatException or InvalidOperationException)
        {
            return null;
        }
    }
}
