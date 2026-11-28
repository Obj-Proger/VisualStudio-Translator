using System.Windows;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Shell;
using VisualStudioTranslator.Vsix.Options;
using VisualStudioTranslator.Vsix.Service;
using LegacyCompletion = Microsoft.VisualStudio.Language.Intellisense.Completion;

namespace VisualStudioTranslator.Vsix.Completion;

/// <summary>
/// The translation of the description an older completion list, such as C++'s, shows beside its selected item. Such
/// a list gives its description only as plain text, if at all, and draws it its own way, so the description's popup is
/// told by its text, a line of the description or else the item's name, and what it shows is read off the screen and
/// translated in place, as signature help is.
/// </summary>
internal sealed class LegacyCompletionTranslation
{
    private const string Source = nameof(LegacyCompletionTranslation);

    // Lines shorter than this tell no popup from another.
    private const int MinKeyLength = 12;

    // The list shows the description a little after the selection settles.
    private const int MaxAttempts = 10;
    private static readonly TimeSpan AttemptInterval = TimeSpan.FromMilliseconds(200);

    private static readonly HashSet<string> Told = [];

    private readonly ICompletionSession _session;
    private CompletionSet? _set;
    private DispatcherTimer? _timer;
    private bool _enabled;
    private int _generation;

    public LegacyCompletionTranslation(ICompletionSession session)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        _session = session;
        session.SelectedCompletionSetChanged += OnSelectedCompletionSetChanged;
        session.Dismissed += OnDismissed;
        Watch(session.SelectedCompletionSet);

        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            TranslatorSettings settings = await TranslatorOptions.Shared.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _enabled = settings.TranslateTooltips && settings.ResolvedTargetLanguage is not null && !_session.IsDismissed;
            FindWhenShown();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Starting the completion translation failed: {ex}");
        }
    }

    private void OnSelectedCompletionSetChanged(object sender, ValueChangedEventArgs<CompletionSet> e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Watch(e.NewValue);
        FindWhenShown();
    }

    private void OnSelectionStatusChanged(object sender, ValueChangedEventArgs<CompletionSelectionStatus> e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        FindWhenShown();
    }

    private void OnDismissed(object sender, EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        _enabled = false;
        StopTimer();
        _session.SelectedCompletionSetChanged -= OnSelectedCompletionSetChanged;
        _session.Dismissed -= OnDismissed;
        Watch(null);
    }

    private void Watch(CompletionSet? next)
    {
        if (_set is not null)
        {
            _set.SelectionStatusChanged -= OnSelectionStatusChanged;
        }

        _set = next;

        if (_set is not null)
        {
            _set.SelectionStatusChanged += OnSelectionStatusChanged;
        }
    }

    private void FindWhenShown()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (!_enabled)
        {
            return;
        }

        _generation++;
        Schedule(_generation, attempt: 1);
    }

    private void Schedule(int generation, int attempt)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        StopTimer();
        _timer = new DispatcherTimer(DispatcherPriority.ContextIdle, Dispatcher.CurrentDispatcher) { Interval = AttemptInterval };
        _timer.Tick += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            StopTimer();
            Find(generation, attempt);
        };
        _timer.Start();
    }

    private void Find(int generation, int attempt)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            CompletionSet? completions = _set;
            if (!IsCurrent(generation) || completions?.SelectionStatus?.Completion is not { } completion)
            {
                return;
            }

            List<string> keys = Keys(completion);
            if (keys.Count == 0)
            {
                TellOnce($"An item of {completions.GetType().FullName} has neither description nor name to find its popup by.");
                return;
            }

            // The list's own popup holds the item's name too, but no sentence, so it is never the one taken.
            DependencyObject? shown = DescriptionPopups.Visible().FirstOrDefault(popup =>
                keys.Any(key => DescriptionPopups.Holds(popup, key)) && DescriptionPopups.HasSentences(popup));

            if (shown is not null)
            {
                _ = DescriptionPopups.TranslateOnScreenAsync(shown, () => IsCurrent(generation));
            }
            else if (attempt < MaxAttempts)
            {
                Schedule(generation, attempt + 1);
            }
            else
            {
                TellOnce($"No popup showed the description of an item of {completions.GetType().FullName}; it is left as it is.");
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Translating an older completion list's description failed: {ex}");
        }
    }

    private bool IsCurrent(int generation) => _enabled && !_session.IsDismissed && generation == _generation;

    // The description's longer lines, then the item's name, as the popup would show them.
    private static List<string> Keys(LegacyCompletion completion)
    {
        List<string> keys =
        [
            .. (completion.Description ?? string.Empty)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length >= MinKeyLength)
                .Take(2),
        ];

        if (!string.IsNullOrWhiteSpace(completion.DisplayText))
        {
            keys.Add(completion.DisplayText);
        }

        return keys;
    }

    private static void TellOnce(string told)
    {
        if (Told.Add(told))
        {
            DiagnosticLog.Info(Source, told);
        }
    }

    private void StopTimer()
    {
        _timer?.Stop();
        _timer = null;
    }
}