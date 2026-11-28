using System.Collections.Specialized;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense;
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
// file, since that is the first moment a completion list can open. Lists some language services still show the older
// way, such as C++'s, never reach that broker: they are found among each view's IntelliSense sessions instead.
[Export(typeof(IWpfTextViewCreationListener))]
[ContentType("any")]
[TextViewRole(PredefinedTextViewRoles.Interactive)]
internal sealed class CompletionTranslationListener : IWpfTextViewCreationListener
{
    private const string Source = nameof(CompletionTranslationListener);

    private readonly IAsyncCompletionBroker _broker;
    private readonly IIntellisenseSessionStackMapService _stacks;
    private bool _watching;

    [ImportingConstructor]
    public CompletionTranslationListener(IAsyncCompletionBroker broker, IIntellisenseSessionStackMapService stacks)
    {
        _broker = broker;
        _stacks = stacks;
    }

    public void TextViewCreated(IWpfTextView textView)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            WatchSessions(textView);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Watching a view's IntelliSense sessions failed: {ex}");
        }

        if (_watching)
        {
            return;
        }

        _watching = true;
        _broker.CompletionTriggered += OnCompletionTriggered;
        DiagnosticLog.Info(Source, $"Listening to the completion broker, {_broker.GetType().FullName}.");
    }

    private static int _toldTriggered;
    private static int _toldLegacy;

    private void WatchSessions(IWpfTextView textView)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (_stacks.GetStackForTextView(textView)?.Sessions is not INotifyCollectionChanged sessions)
        {
            return;
        }

        NotifyCollectionChangedEventHandler onChanged = (_, e) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OnSessionsChanged(textView, e);
        };
        sessions.CollectionChanged += onChanged;
        textView.Closed += (_, _) => sessions.CollectionChanged -= onChanged;
    }

    private static void OnSessionsChanged(IWpfTextView textView, NotifyCollectionChangedEventArgs e)
    {
        try
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            foreach (ICompletionSession session in e.NewItems?.OfType<ICompletionSession>() ?? [])
            {
                if (Interlocked.Exchange(ref _toldLegacy, 1) == 0)
                {
                    DiagnosticLog.Info(
                        Source, $"An older completion list opened in a view of {textView.TextBuffer.ContentType.TypeName}.");
                }

                _ = new LegacyCompletionTranslation(session);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Watching an older completion list failed: {ex}");
        }
    }

    private static void OnCompletionTriggered(object sender, CompletionTriggeredEventArgs e)
    {
        try
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (Interlocked.Exchange(ref _toldTriggered, 1) == 0)
            {
                DiagnosticLog.Info(Source, $"A completion list opened in a view of {e.TextView.TextBuffer.ContentType.TypeName}.");
            }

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

    private static int _watchedOnce;
    private static int _toldDisabled;

    // The outcomes already told in the log, by the item source's kind, so each is told once.
    private static readonly HashSet<string> Told = [];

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
            if (!_enabled && Interlocked.Exchange(ref _toldDisabled, 1) == 0)
            {
                DiagnosticLog.Info(
                    Source,
                    $"A completion list is not watched: translate tooltips {settings.TranslateTooltips}, " +
                    $"target language {settings.ResolvedTargetLanguage ?? "none"}, dismissed {_session.IsDismissed}.");
            }

            if (_enabled)
            {
                if (Interlocked.Exchange(ref _watchedOnce, 1) == 0)
                {
                    DiagnosticLog.Info(Source, "Watching completion lists.");
                }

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

            if (description is null)
            {
                TellOnce(item, "has no description");
                return;
            }

            if (!IsCurrent(generation))
            {
                return;
            }

            if (TooltipContent.IsOpaque(description))
            {
                TellOnce(item, $"has its description drawn by {description.GetType().FullName}; it is left as it is");
                return;
            }

            IReadOnlyList<TooltipLine> lines = TooltipContent.Read([description]);
            List<TooltipLine> prose = [.. lines.Where(line => TooltipText.IsProse(line.Runs))];
            if (prose.Count == 0)
            {
                TellOnce(item, $"has nothing to translate in the {lines.Count} lines of its description");
                return;
            }

            IReadOnlyList<TranslatedLine> translated = await LineTranslation.TranslateAsync(lines, prose).ConfigureAwait(false);
            if (translated.Count == 0)
            {
                TellOnce(item, "has a description that came back unchanged");
                return;
            }

            if (!IsCurrent(generation))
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

        List<DependencyObject> popups = [.. DescriptionPopups.Visible()];

        // The list tells of the same selection more than once as it is filtered: once one telling has put the
        // translation in, the others find it there and have nothing left to do.
        if (popups.Any(popup => DescriptionPopups.Holds(popup, translated[0].Text)))
        {
            return;
        }

        foreach (DependencyObject popup in popups)
        {
            if (InPlaceTranslation.TryApplyWithin(popup, translated) is not null)
            {
                return;
            }
        }

        // Some lists draw the description otherwise than its source gives it, with lines broken or captions added:
        // the popup is then told by its text, and what it shows is read off the screen and translated instead.
        if (popups.FirstOrDefault(popup => DescriptionPopups.Holds(popup, translated[0].Original.Text)) is { } shown)
        {
            _ = DescriptionPopups.TranslateOnScreenAsync(shown, () => IsCurrent(generation));
            return;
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
            DiagnosticLog.Info(
                Source,
                $"No popup showed the completion item's description exactly; it is left as it is. {DescriptionPopups.Lines(translated)}");
        }
    }

    private static void TellOnce(CompletionItem item, string outcome)
    {
        string told = $"A completion item of {item.Source.GetType().FullName} {outcome}.";
        bool first;

        lock (Told)
        {
            first = Told.Add(told);
        }

        if (first)
        {
            DiagnosticLog.Info(Source, told);
        }
    }
}