using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using VisualStudioTranslator.Core.Documentation;
using VisualStudioTranslator.Vsix.Options;
using VisualStudioTranslator.Vsix.QuickInfo;
using VisualStudioTranslator.Vsix.Service;

namespace VisualStudioTranslator.Vsix.Completion;

// The completion broker is one for all of Visual Studio; it is watched from the first text view on, of any kind of
// file, since that is the first moment a completion list can open.
[Export(typeof(IWpfTextViewCreationListener))]
[ContentType("any")]
[TextViewRole(PredefinedTextViewRoles.Interactive)]
internal sealed class CompletionTranslationListener : IWpfTextViewCreationListener
{
    private const string Source = nameof(CompletionTranslationListener);

    private readonly IAsyncCompletionBroker _broker;
    private bool _watching;

    [ImportingConstructor]
    public CompletionTranslationListener(IAsyncCompletionBroker broker)
    {
        _broker = broker;
    }

    public void TextViewCreated(IWpfTextView textView)
    {
        if (_watching)
        {
            return;
        }

        _watching = true;
        _broker.CompletionTriggered += OnCompletionTriggered;
    }

    private static void OnCompletionTriggered(object sender, CompletionTriggeredEventArgs e)
    {
        try
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _ = new CompletionTranslation(e.CompletionSession);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Watching the completion list failed: {ex}");
        }
    }
}

/// <summary>
/// The translation of the description a completion list shows beside its selected item. The list draws it in a popup
/// of its own that no extension point reaches, so the description is asked of the item's source, as the list asks it,
/// which gives its lines with their colours, as Quick Info does; the translation then takes the place of the same lines
/// in whichever popup shows them, matched exactly. Nothing is added to the popup, so there is no link back, and a
/// popup whose lines cannot be found is left as it is.
/// </summary>
internal sealed class CompletionTranslation
{
    private const string Source = nameof(CompletionTranslation);

    // How long to look for the description's popup once the translation is ready: the list shows the description a
    // little after the selection settles, and draws it again when it comes back to the same item.
    private const int MaxAttempts = 10;
    private static readonly TimeSpan AttemptInterval = TimeSpan.FromMilliseconds(200);

    private readonly IAsyncCompletionSession _session;
    private volatile bool _enabled;
    private int _generation;
    private bool _toldOpaque;

    public CompletionTranslation(IAsyncCompletionSession session)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        _session = session;
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            TranslatorSettings settings = await TranslatorOptions.Shared.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _enabled = settings.TranslateTooltips && settings.ResolvedTargetLanguage is not null && !_session.IsDismissed;
            if (_enabled)
            {
                _session.ItemsUpdated += OnItemsUpdated;
                _session.Dismissed += OnDismissed;
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Starting the completion translation failed: {ex}");
        }
    }

    // Raised on a background thread whenever the list is filtered or its selection moves.
    private void OnItemsUpdated(object sender, ComputedCompletionItemsEventArgs e)
    {
        if (e.Items.SelectedItem is { } item && !e.Items.SuggestionItemSelected)
        {
            _ = TranslateAsync(item, Interlocked.Increment(ref _generation));
        }
    }

    private void OnDismissed(object sender, EventArgs e)
    {
        _enabled = false;
        _session.ItemsUpdated -= OnItemsUpdated;
        _session.Dismissed -= OnDismissed;
    }

    private async Task TranslateAsync(CompletionItem item, int generation)
    {
        try
        {
            object? description = await item.Source.GetDescriptionAsync(_session, item, CancellationToken.None)
                .ConfigureAwait(false);

            if (description is null || !IsCurrent(generation))
            {
                return;
            }

            if (TooltipContent.IsOpaque(description))
            {
                TellOpaqueOnce(description);
                return;
            }

            IReadOnlyList<TooltipLine> lines = TooltipContent.Read([description]);
            List<TooltipLine> prose = [.. lines.Where(line => TooltipText.IsProse(line.Runs))];
            if (prose.Count == 0)
            {
                return;
            }

            IReadOnlyList<TranslatedLine> translated = await LineTranslation.TranslateAsync(lines, prose).ConfigureAwait(false);
            if (translated.Count == 0 || !IsCurrent(generation))
            {
                return;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ApplyWhenShown(translated, generation, attempt: 1);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Translating a completion item's description failed: {ex}");
        }
    }

    private bool IsCurrent(int generation) => _enabled && !_session.IsDismissed && generation == Volatile.Read(ref _generation);

    private void ApplyWhenShown(IReadOnlyList<TranslatedLine> translated, int generation, int attempt)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (!IsCurrent(generation))
        {
            return;
        }

        foreach (DependencyObject popup in VisiblePopups())
        {
            if (InPlaceTranslation.TryApplyWithin(popup, translated) is not null)
            {
                return;
            }
        }

        if (attempt < MaxAttempts)
        {
            DispatcherTimer timer = new(DispatcherPriority.ContextIdle, Dispatcher.CurrentDispatcher) { Interval = AttemptInterval };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                ApplyWhenShown(translated, generation, attempt + 1);
            };
            timer.Start();
        }
        else
        {
            DiagnosticLog.Info(Source, "No popup showed the completion item's description exactly; it is left as it is.");
        }
    }

    // The popups open in Visual Studio's own process: the description is drawn in one, and only the one that holds its
    // very lines is changed, never a window of Visual Studio's or another popup's text.
    private static IEnumerable<DependencyObject> VisiblePopups()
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

    private void TellOpaqueOnce(object description)
    {
        if (!_toldOpaque)
        {
            _toldOpaque = true;
            DiagnosticLog.Info(
                Source, $"A completion item's description is drawn by {description.GetType().FullName}; it is left as it is.");
        }
    }
}