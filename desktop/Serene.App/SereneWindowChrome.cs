#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shell;

namespace Serene.Desktop;

// Applies MainWindow's frameless double-gold rounded frame and top caption band to secondary windows and dialogs.
internal static class SereneWindowChrome
{
    private const double BandMinHeight = 44;

    public static void Apply(
        Window window,
        bool showMinimize = false,
        string? minimizeLabel = null,
        string? closeLabel = null)
    {
        ArgumentNullException.ThrowIfNull(window);

        window.WindowStyle = WindowStyle.None;
        window.AllowsTransparency = true;
        var transparentHitBrush = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0));
        transparentHitBrush.Freeze();
        window.Background = transparentHitBrush;

        bool canResize = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            ResizeBorderThickness = canResize ? new Thickness(8) : new Thickness(0),
            CaptionHeight = canResize ? BandMinHeight + 4 : BandMinHeight + 12,
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        double innerRadius = ReadInnerCornerRadius(window);

        var dock = new DockPanel { LastChildFill = true };

        var closeButton = CreateBandButton("IconCloseStroke", closeLabel ?? ChatStrings.Default.CloseWindowButton);
        closeButton.Click += (_, _) => window.Close();
        DockPanel.SetDock(closeButton, Dock.Right);
        dock.Children.Add(closeButton);

        if (showMinimize)
        {
            var minimizeButton = CreateBandButton("IconMinimizeStroke", minimizeLabel ?? ChatStrings.Default.MinimizeWindowButton);
            minimizeButton.Margin = new Thickness(0, 0, 4, 0);
            minimizeButton.Click += (_, _) => window.WindowState = WindowState.Minimized;
            DockPanel.SetDock(minimizeButton, Dock.Right);
            dock.Children.Add(minimizeButton);
        }

        var titleText = new TextBlock
        {
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0)
        };
        titleText.SetBinding(TextBlock.TextProperty, new Binding(nameof(Window.Title)) { Source = window });
        titleText.SetResourceReference(TextBlock.FontFamilyProperty, "SereneTitleFontFamily");
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "SereneGoldBrush");
        dock.Children.Add(titleText);

        var topBand = new Border
        {
            MinHeight = BandMinHeight,
            Padding = new Thickness(14, 6, 10, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(innerRadius, innerRadius, 0, 0),
            Child = dock
        };
        topBand.SetResourceReference(Border.BackgroundProperty, "SereneBandBackgroundBrush");
        topBand.SetResourceReference(Border.BorderBrushProperty, "SereneGoldLineBrush");

        UIElement? body = window.Content as UIElement;
        window.Content = null;

        var frameContent = new Grid();
        frameContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        frameContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Add body before topBand so keyboard Tab traversal visits window controls before the caption buttons.
        if (body is not null)
        {
            Grid.SetRow(body, 1);
            frameContent.Children.Add(body);
        }
        Grid.SetRow(topBand, 0);
        frameContent.Children.Add(topBand);

        frameContent.SizeChanged += (_, e) =>
        {
            double r = ReadInnerCornerRadius(window);
            frameContent.Clip = new RectangleGeometry(new Rect(e.NewSize), r, r);
        };

        var innerBorder = new Border
        {
            BorderThickness = new Thickness(1),
            Child = frameContent
        };
        innerBorder.SetResourceReference(Border.CornerRadiusProperty, "SereneInnerCornerRadius");
        innerBorder.SetResourceReference(Border.BorderBrushProperty, "SereneGoldLineBrush");
        innerBorder.SetResourceReference(Border.BackgroundProperty, "SereneMainBackgroundBrush");

        var outerBorder = new Border
        {
            BorderThickness = new Thickness(1.4),
            Padding = new Thickness(4),
            Child = innerBorder
        };
        outerBorder.SetResourceReference(Border.CornerRadiusProperty, "SereneOuterCornerRadius");
        outerBorder.SetResourceReference(Border.BackgroundProperty, "SereneOuterBackgroundBrush");
        outerBorder.SetResourceReference(Border.BorderBrushProperty, "SereneGoldBrush");

        var windowRoot = new Border
        {
            Padding = new Thickness(6),
            Child = outerBorder
        };

        window.Content = windowRoot;
        window.StateChanged += (_, _) =>
        {
            windowRoot.Padding = window.WindowState == WindowState.Maximized
                ? new Thickness(10)
                : new Thickness(6);
        };
    }

    private static Button CreateBandButton(string iconResourceKey, string label)
    {
        var button = new Button
        {
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = label
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "SereneBandIconButtonStyle");
        button.SetResourceReference(ContentControl.ContentProperty, iconResourceKey);
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        AutomationProperties.SetName(button, label);
        return button;
    }

    private static double ReadInnerCornerRadius(Window window) =>
        window.TryFindResource("SereneInnerCornerRadius") is CornerRadius cr
            ? Math.Max(0, cr.TopLeft - 1)
            : 12;
}
