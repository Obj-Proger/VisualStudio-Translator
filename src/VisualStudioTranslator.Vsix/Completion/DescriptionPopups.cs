using System.Windows;
using System.Windows.Interop;
using Microsoft.VisualStudio.Shell;
using VisualStudioTranslator.Core.Documentation;
using VisualStudioTranslator.Vsix.QuickInfo;
using VisualStudioTranslator.Vsix.Service;

namespace VisualStudioTranslator.Vsix.Completion;

/// <summary>
/// The popups a completion list shows its item's description in, which no extension point reaches: they are found
/// among the popups open in Visual Studio's process by the text they hold, and only such a popup is ever changed.
/// </summary>
internal static class DescriptionPopups
{
    private const string Source = nameof(DescriptionPopups);

    /// <summary>The popups open in Visual Studio's own process and shown, never one of its windows.</summary>
    public static IEnumerable<DependencyObject> Visible()
    {
        foreach (PresentationSource source in PresentationSource.CurrentSources)
        {
            if (source is HwndSource { IsDisposed: false, RootVisual: UIElement { IsVisible: true } root }
                && root.GetType().Name == "PopupRoot")
            {
                yield return root;
            }
        }
    }

    /// <summary>Whether the popup's text holds the line, spaces and line breaks aside.</summary>
    public static bool Holds(DependencyObject popup, string line)
    {
        string wanted = Flattened(line);
        string text = Flattened(string.Join(" ", TooltipVisuals.Within(popup).Select(block =>
            string.Concat(block.Inlines.Select(TooltipVisuals.TextOf)))));
        return wanted.Length > 0 && text.Contains(wanted);
    }

    /// <summary>Whether the popup shows any sentence to translate, as <see cref="TranslateOnScreenAsync"/> reads it.</summary>
    public static bool HasSentences(DependencyObject popup) => Sentences(Read(popup)).Count > 0;

    /// <summary>
    /// Translates what the popup shows, read off the screen as signature help is: runs in a colour other than the
    /// text, or in bold, are code, and only lines with two words in a row are sentences.
    /// </summary>
    /// <param name="isCurrent">Whether the popup still shows what was read, asked once the translation is ready.</param>
    public static async Task TranslateOnScreenAsync(DependencyObject popup, Func<bool> isCurrent)
    {
        try
        {
            IReadOnlyList<TooltipLine> lines = Read(popup);
            List<TooltipLine> prose = Sentences(lines);
            if (prose.Count == 0)
            {
                return;
            }

            IReadOnlyList<TranslatedLine> translated = await LineTranslation.TranslateAsync(lines, prose).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (translated.Count > 0 && isCurrent() && InPlaceTranslation.TryApplyWithin(popup, translated) is null)
            {
                DiagnosticLog.Info(
                    Source, $"A completion item's description, read off the screen, could not be put back. {Lines(translated)}");
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Translating a completion item's description off the screen failed: {ex}");
        }
    }

    /// <summary>The lines as read, each in quotes, cut short, to compare in the log with what a popup shows.</summary>
    public static string Lines(IReadOnlyList<TranslatedLine> translated)
    {
        const int MaxLength = 60;
        return string.Join(" ", translated.Select(line =>
        {
            string text = line.Original.Text.Replace("\n", "\\n");
            return "\"" + (text.Length <= MaxLength ? text : text.Substring(0, MaxLength) + "...") + "\"";
        }));
    }

    private static IReadOnlyList<TooltipLine> Read(DependencyObject popup) =>
        ScreenText.Read(TooltipVisuals.Within(popup), [], codeByLook: true);

    private static List<TooltipLine> Sentences(IReadOnlyList<TooltipLine> lines) =>
        [.. lines.Where(line => TooltipText.IsProse(line.Runs) && TooltipText.HasSentence(line.Runs))];

    private static string Flattened(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}