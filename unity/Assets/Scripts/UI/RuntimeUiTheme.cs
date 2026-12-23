using UnityEngine;
using UnityEngine.UI;

// White, plain colors for the 3D window's panels, matching the desktop settings window
// (desktop/Serene.App/Themes/Settings.xaml). Kept in one place so the designer can change them later.
internal static class RuntimeUiTheme
{
    internal static readonly Color PanelBackground = Hex(0xFFFFFF, 0.96f);
    internal static readonly Color HeaderBackground = Hex(0xF7F8FA);
    internal static readonly Color Border = Hex(0xE2E5EC);
    internal static readonly Color ButtonBackground = Hex(0xEEF1F6);
    internal static readonly Color InputBackground = Hex(0xF7F8FA);
    internal static readonly Color Text = Hex(0x0F1216);
    internal static readonly Color MutedText = Hex(0x3C4250);
    internal static readonly Color SelectedText = Hex(0x1F4F80);
    internal static readonly Color ErrorText = Hex(0x993636);
    internal static readonly Color WarningBackground = Hex(0xFFF4E0, 0.96f);

    // A thin border around a panel, button or field.
    internal static void AddBorder(Graphic graphic)
    {
        if (graphic == null) return;
        if (!graphic.TryGetComponent(out Outline outline)) outline = graphic.gameObject.AddComponent<Outline>();
        outline.effectColor = Border;
        outline.effectDistance = new Vector2(1f, -1f);
        outline.useGraphicAlpha = false;
    }

    private static Color Hex(int rgb, float alpha = 1f) =>
        new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);
}
