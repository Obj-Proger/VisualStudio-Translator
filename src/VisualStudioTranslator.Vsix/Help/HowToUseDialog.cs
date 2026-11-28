using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using VisualStudioTranslator.Vsix.Resources;
using VisualStudioTranslator.Vsix.Service;
using VisualStudioTranslator.Vsix.TranslatorWindow;

namespace VisualStudioTranslator.Vsix.Help;

/// <summary>
/// "How to use": what the extension does and where, in six short sections listed on the left, in the language
/// Visual Studio is shown in. Built in code with Visual Studio's own colours, styles and font, as the translator window
/// is, so it follows the theme.
/// <para>
/// Its words are in Strings.resx. In them a key to press is written as [[Ctrl+Enter]] and drawn as a key, and {0} is
/// what the code puts in: a number, or a link. The names of what the texts point to (menus, links, settings) are the
/// ones Visual Studio and the extension show in that language, which HelpTextsTests checks where it can.
/// </para>
/// </summary>
internal sealed class HowToUseDialog : DialogWindow
{
    private const double Gap = 8;

    private const string Source = nameof(HowToUseDialog);

    // The folder of the logs as the user can type it into Explorer; the folder itself is DiagnosticLog's.
    private const string LogsFolderShown = @"%LOCALAPPDATA%\VisualStudioTranslator\logs";

    private const string IssuesAddress = "https://github.com/Obj-Proger/VisualStudio-Translator/issues";

    private static readonly Regex KeyPattern = new(@"\[\[(.+?)\]\]", RegexOptions.CultureInvariant);

    private static readonly HelpSection[] Sections =
    [
        HelpSection.Tooltips,
        HelpSection.Selection,
        HelpSection.Window,
        HelpSection.Model,
        HelpSection.Settings,
        HelpSection.Troubleshooting,
    ];

    private readonly ListBox _sections = new();
    private readonly ScrollViewer _page = new();
    private readonly Func<bool>? _askAgain;

    // Set once the model has been offered again, so the troubleshooting section says so instead of offering it twice.
    private bool _askedAgain;

    /// <param name="first">The section shown first.</param>
    /// <param name="askAgain">
    /// Forgets the user's "Don't ask again" about the model, true when it did; <see langword="null"/> when they never
    /// said it, and there is nothing to offer.
    /// </param>
    public HowToUseDialog(HelpSection first, Func<bool>? askAgain)
    {
        _askAgain = askAgain;

        Title = UiText.HelpTitle;
        Width = 800;
        Height = 540;
        MinWidth = 560;
        MinHeight = 360;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        HasMinimizeButton = false;
        HasMaximizeButton = true;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        SetResourceReference(FontFamilyProperty, VsFonts.EnvironmentFontFamilyKey);
        SetResourceReference(FontSizeProperty, VsFonts.EnvironmentFontSizeKey);

        // The sections, set off from the page by a line, as Tools > Options lists its pages.
        _sections.ItemContainerStyle = SectionStyle();
        _sections.BorderThickness = new Thickness(0, 0, 1, 0);
        _sections.Padding = new Thickness(0, Gap, 0, Gap);
        _sections.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        _sections.SetResourceReference(Control.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
        ScrollViewer.SetHorizontalScrollBarVisibility(_sections, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_sections, UiText.HelpTitle);

        foreach (HelpSection section in Sections)
        {
            string title = TitleOf(section);
            ListBoxItem item = new()
            {
                Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap },
                Tag = section,
            };
            AutomationProperties.SetName(item, title);
            _sections.Items.Add(item);
        }

        _sections.SelectionChanged += (_, _) => ShowSelected();

        // The page scrolls when it is longer than the window; Tab goes straight to its links and buttons.
        _page.SetResourceReference(StyleProperty, VsResourceKeys.ScrollViewerStyleKey);
        _page.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _page.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _page.Focusable = false;

        Button close = CreateButton(UiText.CloseButton);
        close.IsDefault = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => Close();

        Border bar = new()
        {
            Child = close,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(Gap * 1.5),
        };
        bar.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);

        // A fixed width for the sections, so a long title wraps instead of being cut off.
        Grid layout = new();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Place(layout, _sections, row: 0, column: 0);
        Place(layout, _page, row: 0, column: 1);
        Place(layout, bar, row: 1, column: 0);
        Grid.SetColumnSpan(bar, 2);

        Content = layout;

        // Escape closes it, as it does any dialog; the arrow keys move through the sections from the start.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };

        Loaded += (_, _) => (_sections.SelectedItem as ListBoxItem)?.Focus();

        _sections.SelectedIndex = Array.IndexOf(Sections, first);
    }

    /// <summary>Whether the user asked for the settings, which are opened once the dialog has closed.</summary>
    public bool SettingsRequested { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        PaintTitleBar();
    }

    // The title bar is Windows', light unless told otherwise, so in a dark theme it is told so; Windows 11 also takes
    // the theme's own colours for it and the border. Older Windows ignore what they do not know.
    private void PaintTitleBar()
    {
        if (TryFindResource(EnvironmentColors.ToolWindowBackgroundBrushKey) is not SolidColorBrush background)
        {
            return;
        }

        IntPtr window = new WindowInteropHelper(this).Handle;
        Color back = background.Color;
        int dark = (0.299 * back.R) + (0.587 * back.G) + (0.114 * back.B) < 128 ? 1 : 0;
        _ = NativeMethods.DwmSetWindowAttribute(window, NativeMethods.UseImmersiveDarkMode, ref dark, sizeof(int));

        SetColour(window, NativeMethods.CaptionColor, back);

        if (TryFindResource(EnvironmentColors.ToolWindowTextBrushKey) is SolidColorBrush text)
        {
            SetColour(window, NativeMethods.TextColor, text.Color);
        }

        if (TryFindResource(EnvironmentColors.ToolWindowBorderBrushKey) is SolidColorBrush border)
        {
            SetColour(window, NativeMethods.BorderColor, border.Color);
        }
    }

    private static void SetColour(IntPtr window, int attribute, Color colour)
    {
        int colorRef = colour.R | (colour.G << 8) | (colour.B << 16);
        _ = NativeMethods.DwmSetWindowAttribute(window, attribute, ref colorRef, sizeof(int));
    }

    private static string TitleOf(HelpSection section) => section switch
    {
        HelpSection.Tooltips => UiText.HelpTooltipsTitle,
        HelpSection.Selection => UiText.HelpSelectionTitle,
        HelpSection.Window => UiText.HelpWindowTitle,
        HelpSection.Model => UiText.HelpModelTitle,
        HelpSection.Settings => UiText.HelpSettingsTitle,
        _ => UiText.HelpTroubleshootingTitle,
    };

    private static void Place(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static Button CreateButton(string text)
    {
        Button button = new() { Content = text, MinWidth = 75, Padding = new Thickness(Gap, 2, Gap, 2) };
        button.SetResourceReference(FrameworkElement.StyleProperty, VsResourceKeys.ButtonStyleKey);
        return button;
    }

    // A section in the list in the theme's colours for the items of a tree, which Tools > Options lists its pages
    // with: the selection brighter while the list has the focus, and a frame around the item the keyboard is on.
    private static Style SectionStyle()
    {
        // Under the mouse, a faint wash of the text's own colour: it reads in every theme, where a brush of the theme
        // made for something else may not (one of them turned the item white).
        FrameworkElementFactory hover = new(typeof(Border)) { Name = "Hover" };
        hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        hover.SetValue(UIElement.OpacityProperty, 0.0);
        hover.SetBinding(Border.BackgroundProperty, FromItem(Control.ForegroundProperty));

        FrameworkElementFactory frame = new(typeof(Border));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        frame.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        frame.SetBinding(Border.BackgroundProperty, FromItem(Control.BackgroundProperty));
        frame.SetBinding(Border.BorderBrushProperty, FromItem(Control.BorderBrushProperty));
        frame.SetBinding(Border.BorderThicknessProperty, FromItem(Control.BorderThicknessProperty));
        frame.SetBinding(Border.PaddingProperty, FromItem(Control.PaddingProperty));
        frame.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));

        FrameworkElementFactory item = new(typeof(Grid));
        item.AppendChild(hover);
        item.AppendChild(frame);

        MultiTrigger pointedAt = new();
        pointedAt.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        pointedAt.Conditions.Add(new Condition(ListBoxItem.IsSelectedProperty, false));
        pointedAt.Setters.Add(new Setter(UIElement.OpacityProperty, 0.12, "Hover"));

        ControlTemplate template = new(typeof(ListBoxItem)) { VisualTree = item };
        template.Triggers.Add(pointedAt);

        Style style = new(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(Gap, 1, Gap, 1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(Gap, Gap / 2, Gap, Gap / 2)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowTextBrushKey)));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

        Trigger selected = new() { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(
            Control.BackgroundProperty, new DynamicResourceExtension(TreeViewColors.SelectedItemInactiveBrushKey)));
        selected.Setters.Add(new Setter(
            Control.ForegroundProperty, new DynamicResourceExtension(TreeViewColors.SelectedItemInactiveTextBrushKey)));

        MultiTrigger active = new();
        active.Conditions.Add(new Condition(ListBoxItem.IsSelectedProperty, true));
        active.Conditions.Add(new Condition(Selector.IsSelectionActiveProperty, true));
        active.Setters.Add(new Setter(
            Control.BackgroundProperty, new DynamicResourceExtension(TreeViewColors.SelectedItemActiveBrushKey)));
        active.Setters.Add(new Setter(
            Control.ForegroundProperty, new DynamicResourceExtension(TreeViewColors.SelectedItemActiveTextBrushKey)));

        Trigger focused = new() { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(
            Control.BorderBrushProperty, new DynamicResourceExtension(TreeViewColors.FocusVisualBorderBrushKey)));

        // Later triggers win: the keyboard's frame shows over either selection colour.
        style.Triggers.Add(selected);
        style.Triggers.Add(active);
        style.Triggers.Add(focused);

        return style;
    }

    private static Binding FromItem(DependencyProperty property) =>
        new() { Path = new PropertyPath(property), RelativeSource = RelativeSource.TemplatedParent };

    private static TextBlock Heading(string text)
    {
        TextBlock heading = new()
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, Gap * 1.5),
        };
        heading.SetResourceReference(TextBlock.FontSizeProperty, VsFonts.Environment133PercentFontSizeKey);
        return heading;
    }

    // A paragraph of the page.
    private static TextBlock Body(string text)
    {
        TextBlock paragraph = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, Gap) };
        AddText(paragraph.Inlines, text);
        return paragraph;
    }

    // A paragraph with {0} in it, where the link goes.
    private static TextBlock Body(string text, Hyperlink link)
    {
        TextBlock paragraph = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, Gap) };
        int at = text.IndexOf("{0}", StringComparison.Ordinal);

        if (at < 0)
        {
            AddText(paragraph.Inlines, text + " ");
            paragraph.Inlines.Add(link);
            return paragraph;
        }

        AddText(paragraph.Inlines, text.Substring(0, at));
        paragraph.Inlines.Add(link);
        AddText(paragraph.Inlines, text.Substring(at + 3));
        return paragraph;
    }

    // The text, with each key to press in it drawn as a key.
    private static void AddText(InlineCollection inlines, string text)
    {
        int at = 0;

        foreach (Match key in KeyPattern.Matches(text))
        {
            if (key.Index > at)
            {
                inlines.Add(new Run(text.Substring(at, key.Index - at)));
            }

            inlines.Add(KeyCap(key.Groups[1].Value));
            at = key.Index + key.Length;
        }

        if (at < text.Length)
        {
            inlines.Add(new Run(text.Substring(at)));
        }
    }

    // A key, or keys pressed together, in a thin frame, as on a keyboard.
    private static InlineUIContainer KeyCap(string keys)
    {
        Border cap = new()
        {
            Child = new TextBlock { Text = keys },
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 0, 4, 0),
            Margin = new Thickness(1, 0, 1, 0),
        };
        cap.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
        return new InlineUIContainer(cap) { BaselineAlignment = BaselineAlignment.Center };
    }

    // A heading of its own weight over the paragraph it introduces.
    private static StackPanel Topic(string heading, string text)
    {
        StackPanel topic = new() { Margin = new Thickness(0, Gap / 2, 0, 0) };
        topic.Children.Add(new TextBlock
        {
            Text = heading,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 2),
        });
        topic.Children.Add(Body(text));
        return topic;
    }

    // A paragraph set off by a bar of the theme's highlight, for what holds across the whole section.
    private static Border Note(string text)
    {
        TextBlock paragraph = Body(text);
        paragraph.Margin = new Thickness(0);

        Border note = new()
        {
            Child = paragraph,
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(Gap + 2, 2, 0, 2),
            Margin = new Thickness(0, Gap / 2, 0, Gap),
        };
        note.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.SystemHighlightBrushKey);
        return note;
    }

    // A setting by the name the settings show it under, and what it is for.
    private static StackPanel Setting(string name, string description)
    {
        StackPanel setting = new() { Margin = new Thickness(0, 0, 0, Gap) };
        setting.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        setting.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
        return setting;
    }

    // A web page or a folder, opened as Windows opens it: in the browser, or in Explorer. The browser and Explorer are
    // usually running already, and Windows lets a running program come to the front only when the one in front allows
    // it; without that, they open behind Visual Studio, where they are easily missed.
    private static void Open(string target)
    {
        try
        {
            _ = NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"{target} could not be opened: {ex.Message}");
        }
    }

    private static void OpenLogsFolder()
    {
        string folder = Path.GetDirectoryName(DiagnosticLog.FilePath)!;

        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Error(Source, $"The logs folder could not be created: {ex.Message}");
            return;
        }

        Open(folder);
    }

    private void ShowSelected()
    {
        if (_sections.SelectedItem is ListBoxItem { Tag: HelpSection section })
        {
            _page.Content = BuildPage(section);
            _page.ScrollToTop();
        }
    }

    // A section's page, built when it is chosen. Its lines are no longer than reads comfortably, however wide the window.
    private StackPanel BuildPage(HelpSection section)
    {
        StackPanel page = new()
        {
            Margin = new Thickness(Gap * 3, Gap * 2, Gap * 3, Gap * 2),
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        page.Children.Add(Heading(TitleOf(section)));

        switch (section)
        {
            case HelpSection.Tooltips:
                page.Children.Add(Body(UiText.HelpTooltipsIntro));
                page.Children.Add(Topic(UiText.HelpHoverTitle, UiText.HelpHover));
                page.Children.Add(Topic(UiText.HelpSignatureTitle, UiText.HelpSignature));
                page.Children.Add(Topic(UiText.HelpCompletionTitle, UiText.HelpCompletion));
                page.Children.Add(Note(UiText.HelpTooltipsNote));
                break;

            case HelpSection.Selection:
                page.Children.Add(Body(UiText.HelpSelectionHow));
                page.Children.Add(Body(UiText.HelpSelectionResult));
                page.Children.Add(Body(UiText.Format(
                    UiText.HelpSelectionLimit, SelectionTranslation.MaxLength.ToString("N0", UiText.Culture))));
                break;

            case HelpSection.Window:
                page.Children.Add(Body(UiText.HelpWindowOpen));
                page.Children.Add(Body(UiText.HelpWindowUse));
                page.Children.Add(Body(UiText.HelpWindowErrors));
                break;

            case HelpSection.Model:
                page.Children.Add(Body(UiText.HelpModelLocal));
                page.Children.Add(Body(UiText.HelpModelSpeed));
                page.Children.Add(Body(UiText.HelpModelCache));
                break;

            case HelpSection.Settings:
                AddSettings(page);
                break;

            default:
                AddTroubleshooting(page);
                break;
        }

        return page;
    }

    // Where the settings are, each by its name there, and the way to them.
    private void AddSettings(StackPanel page)
    {
        page.Children.Add(Body(UiText.HelpSettingsWhere));
        page.Children.Add(Setting(UiText.SettingsTranslateTooltips, UiText.HelpSettingTranslateTooltips));
        page.Children.Add(Setting(UiText.SettingsTargetLanguage, UiText.HelpSettingTargetLanguage));
        page.Children.Add(Setting(UiText.SettingsTranslateErrors, UiText.HelpSettingTranslateErrors));
        page.Children.Add(Setting(UiText.SettingsReplaceOriginal, UiText.HelpSettingReplaceOriginal));
        page.Children.Add(Setting(UiText.SettingsModel, UiText.HelpSettingModel));
        page.Children.Add(Setting(UiText.SettingsUseGraphicsCard, UiText.HelpSettingUseGraphicsCard));

        Button open = CreateButton(UiText.OpenSettingsButton);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, Gap / 2, 0, 0);
        open.Click += (_, _) =>
        {
            SettingsRequested = true;
            Close();
        };
        page.Children.Add(open);
    }

    // What to check when something seems wrong, then the logs and where to report a problem.
    private void AddTroubleshooting(StackPanel page)
    {
        StackPanel notTranslated = Topic(UiText.HelpNotTranslatedTitle, UiText.HelpNotTranslated);

        if (_askAgain is { } askAgain)
        {
            notTranslated.Children.Add(_askedAgain ? Body(UiText.HelpAskAgainDone) : AskAgainParagraph(askAgain));
        }

        page.Children.Add(notTranslated);
        page.Children.Add(Topic(UiText.HelpPartlyTitle, UiText.HelpPartly));
        page.Children.Add(Topic(UiText.HelpSlowTitle, UiText.HelpSlow));

        TextBlock logs = Body(UiText.HelpLogs, ThemedLink.Create(LogsFolderShown, OpenLogsFolder));
        logs.Margin = new Thickness(0, Gap, 0, Gap);
        page.Children.Add(logs);

        TextBlock report = new() { TextWrapping = TextWrapping.Wrap };
        report.Inlines.Add(ThemedLink.Create(UiText.HelpReportProblem, () => Open(IssuesAddress)));
        page.Children.Add(report);
    }

    private static class NativeMethods
    {
        public const int UseImmersiveDarkMode = 20;
        public const int BorderColor = 34;
        public const int CaptionColor = 35;
        public const int TextColor = 36;
        public const int AnyProcess = -1;

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AllowSetForegroundWindow(int processId);
    }

    // The user's "Don't ask again", with the link that takes it back; once it is taken back, what happens next.
    private TextBlock AskAgainParagraph(Func<bool> askAgain)
    {
        TextBlock paragraph = null!;
        paragraph = Body(UiText.HelpDeclined, ThemedLink.Create(UiText.HelpAskAgain, () =>
        {
            if (askAgain())
            {
                _askedAgain = true;
                paragraph.Inlines.Clear();
                paragraph.Inlines.Add(new Run(UiText.HelpAskAgainDone));
            }
        }));
        return paragraph;
    }
}