using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;
using VisualStudioTranslator.Vsix.QuickInfo;
using VisualStudioTranslator.Vsix.Resources;
using VisualStudioTranslator.Vsix.Translation;

namespace VisualStudioTranslator.Vsix.TranslatorWindow;

/// <summary>
/// The translation of what is selected in the editor, in a tooltip beside it: the strip of work in progress first,
/// then the translation, with links to copy it and to open it in the translator window. It goes away as a tooltip
/// does, on Escape, when the caret or the selection moves, or when the text is edited, and a request still under way
/// is then dropped. One is shown at a time.
/// </summary>
internal sealed class SelectionTranslation : IDisposable
{
    /// <summary>
    /// The longest selection translated in a tooltip; a longer one goes to the translator window, where it can be read
    /// and scrolled.
    /// </summary>
    public const int MaxLength = 1500;

    private static SelectionTranslation? _current;

    private readonly IWpfTextView _view;
    private readonly IToolTipPresenter _presenter;
    private readonly IViewElementFactoryService _viewElements;
    private readonly ITrackingSpan _span;
    private readonly string _text;
    private readonly Action<string> _openInWindow;
    private readonly CancellationTokenSource _cancel = new();
    private bool _dismissed;

    private SelectionTranslation(
        IWpfTextView view,
        IToolTipService tooltips,
        IViewElementFactoryService viewElements,
        SnapshotSpan span,
        string text,
        Action<string> openInWindow)
    {
        _view = view;
        _viewElements = viewElements;
        _span = span.Snapshot.CreateTrackingSpan(span, SpanTrackingMode.EdgeInclusive);
        _text = text;
        _openInWindow = openInWindow;

        // Not tied to the mouse: it was asked for from the keyboard, and stays until the user moves on.
        _presenter = tooltips.CreatePresenter(view, new ToolTipParameters(trackMouse: false, ignoreBufferChange: false));
    }

    /// <summary>
    /// Shows the tooltip for <paramref name="text"/>, selected at <paramref name="span"/>, and translates it into
    /// <paramref name="targetLanguage"/>. <paramref name="openInWindow"/> opens the translator window with a text.
    /// </summary>
    public static async Task ShowAsync(
        IWpfTextView view,
        IToolTipService tooltips,
        IViewElementFactoryService viewElements,
        SnapshotSpan span,
        string text,
        string targetLanguage,
        Action<string> openInWindow)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        _current?.Dispose();

        SelectionTranslation shown = new(view, tooltips, viewElements, span, text, openInWindow);
        _current = shown;
        await shown.RunAsync(targetLanguage).ConfigureAwait(true);
    }

    private async Task RunAsync(string targetLanguage)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        _presenter.Dismissed += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Dismiss();
        };
        _view.Caret.PositionChanged += OnCaretMoved;
        _view.Selection.SelectionChanged += OnSelectionChanged;
        _view.VisualElement.PreviewKeyDown += OnKeyDown;
        _view.Closed += OnViewClosed;

        Show(Pending());

        TextTranslation translation;

        try
        {
            translation = await TextTranslator.Shared.TranslateAsync(_text, targetLanguage, _cancel.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Dismissed before the answer came: nothing left to show it in.
            return;
        }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        if (!_dismissed)
        {
            Show(Result(translation));
        }
    }

    /// <summary>Takes the tooltip away and drops a request still under way.</summary>
    public void Dispose()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Dismiss();
    }

    private void Show(UIElement content)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _presenter.StartOrUpdate(_span, [content]);
    }

    private void Dismiss()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (_dismissed)
        {
            return;
        }

        _dismissed = true;
        _cancel.Cancel();
        _cancel.Dispose();

        _view.Caret.PositionChanged -= OnCaretMoved;
        _view.Selection.SelectionChanged -= OnSelectionChanged;
        _view.VisualElement.PreviewKeyDown -= OnKeyDown;
        _view.Closed -= OnViewClosed;
        _presenter.Dismiss();

        if (ReferenceEquals(_current, this))
        {
            _current = null;
        }
    }

    private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Dismiss();
    }

    private void OnSelectionChanged(object sender, EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Dismiss();
    }

    private void OnViewClosed(object sender, EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Dismiss();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    // The words in the grey of code left out, over the strip, as a tooltip still being translated shows them.
    private StackPanel Pending()
    {
        StackPanel pending = new();
        AddText(pending, UiText.Translating, PredefinedClassificationTypeNames.ExcludedCode, ClassifiedTextRunStyle.Italic);
        pending.Children.Add(new TranslationProgress { Margin = new Thickness(0, 4, 0, 2) });
        return pending;
    }

    // The translation a paragraph a line, then why part of it may be missing, then the links. Without a translation,
    // only why.
    private StackPanel Result(TextTranslation translation)
    {
        StackPanel result = new();

        if (translation.Text is { } text)
        {
            foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
            {
                AddText(result, paragraph, PredefinedClassificationTypeNames.NaturalLanguage, ClassifiedTextRunStyle.Plain);
            }
        }

        if (translation.Problem is { } problem)
        {
            AddText(result, problem, PredefinedClassificationTypeNames.ExcludedCode, ClassifiedTextRunStyle.Italic);
        }

        TextBlock links = new() { Margin = new Thickness(0, 6, 0, 0) };
        links.SetResourceReference(TextBlock.FontFamilyProperty, VsFonts.EnvironmentFontFamilyKey);
        links.SetResourceReference(TextBlock.FontSizeProperty, VsFonts.EnvironmentFontSizeKey);

        if (translation.Text is { } copied)
        {
            links.Inlines.Add(Link(UiText.CopyButton, () =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Clipboard.SetText(copied);
                Dismiss();
            }));
            links.Inlines.Add(new Run("    "));
        }

        links.Inlines.Add(Link(UiText.OpenInTranslator, () =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Dismiss();
            _openInWindow(_text);
        }));

        result.Children.Add(links);
        return result;
    }

    // A line in the look the editor gives that kind of text in its tooltips; an empty one keeps a paragraph's gap.
    private void AddText(Panel panel, string text, string classification, ClassifiedTextRunStyle style)
    {
        UIElement? line = _viewElements.CreateViewElement<UIElement>(
            _view,
            new ClassifiedTextElement(new ClassifiedTextRun(classification, text.Length == 0 ? " " : text, style)));

        if (line is not null)
        {
            panel.Children.Add(line);
        }
    }

    // A link in the look of Visual Studio's own, underlined under the mouse.
    private static Hyperlink Link(string words, Action click)
    {
        Hyperlink link = new(new Run(words)) { TextDecorations = null, Cursor = Cursors.Hand };
        link.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ControlLinkTextBrushKey);
        link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
        link.MouseLeave += (_, _) => link.TextDecorations = null;
        link.Click += (_, _) => click();
        return link;
    }
}