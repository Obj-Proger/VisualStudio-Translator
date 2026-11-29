using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using VisualStudioTranslator.Core.Languages;
using VisualStudioTranslator.Core.Rpc;
using VisualStudioTranslator.Vsix.Help;
using VisualStudioTranslator.Vsix.Options;
using VisualStudioTranslator.Vsix.Resources;
using VisualStudioTranslator.Vsix.Service;

namespace VisualStudioTranslator.Vsix.Setup;

/// <summary>
/// Offers to download the language model that translating needs, and does it if the user agrees.
/// Nothing is downloaded, and nothing is even looked up on the network, until they press the button:
/// what is shown first is only the Engine's own knowledge that no model is installed. Once it is installed, a bar says
/// so, with a link to How to Use, since that is the moment the user starts to wonder what the extension does. When a
/// model chosen before is still on disk, the same bar asks whether to delete it: gigabytes nothing uses are worth a
/// question, but never deleted unasked, since going back to that model would mean downloading it again.
/// <para>
/// A direction is dealt with at most once per session for each model chosen: once the question has been asked,
/// or turned out not to apply, or been declined for good. Choosing another model in the settings makes it a new
/// question, since that model may not be downloaded yet. An attempt that did not get that far (the Engine was not
/// reachable yet, Visual Studio had nowhere to put the bar) is tried again after a short wait, so a hiccup does
/// not cost the user the offer for the rest of the session.
/// </para>
/// </summary>
internal sealed class ModelSetupPrompt(EngineConnection connection)
{
    private const string Source = nameof(ModelSetupPrompt);
    // One model serves every direction; the documentation's own language is told apart by it.
    private const string SourceLanguage = LanguageTag.Undetermined;
    // The bar tells which button was pressed by its text, so each label is read once and compared as it was shown.
    private static string DownloadLabel => UiText.DownloadButton;

    private static string NotNowLabel => UiText.NotNowButton;

    private static string NeverLabel => UiText.NeverButton;

    private static string TryAgainLabel => UiText.TryAgainButton;

    private static string RemoveUnusedLabel => UiText.RemoveUnusedButton;

    private static string KeepUnusedLabel => UiText.KeepUnusedButton;

    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private readonly object _sync = new();

    // Per model: null once it has been dealt with this session, or the time of an attempt that has not got that
    // far, which blocks another attempt until RetryAfter has passed. Per model and not per language, since one model
    // serves every language: tooltips asking for "ru-RU" and the translator window for "ru" once put up two bars for
    // the same download.
    private readonly Dictionary<string, DateTime?> _state = [];

    public static ModelSetupPrompt Shared { get; } = new(EngineConnection.Shared);

    /// <summary>
    /// Raised, on any thread, once a download the user agreed to has installed everything translating needs.
    /// </summary>
    public event EventHandler? Installed;

    /// <summary>
    /// Called when translating into <paramref name="targetLanguage"/> with <paramref name="localModel"/> found no
    /// provider that could. Returns at once.
    /// </summary>
    public void Offer(string targetLanguage, LocalModelSettings localModel)
    {
        string key = "model|" + localModel.Model;

        lock (_sync)
        {
            if (_state.TryGetValue(key, out DateTime? attempted)
                && (attempted is null || DateTime.UtcNow - attempted.Value < RetryAfter))
            {
                return;
            }

            _state[key] = DateTime.UtcNow;
        }

        DiagnosticLog.Info(Source, $"No provider could translate into {targetLanguage}; checking whether a language model is missing.");
        _ = Task.Run(() => OfferAsync(targetLanguage, localModel, key));
    }

    /// <summary>
    /// Forgets what this session asked and was told, so the next translation that needs the model offers it again.
    /// For a user who takes back their "Don't ask again" in How to Use.
    /// </summary>
    public void ForgetAnswers()
    {
        lock (_sync)
        {
            _state.Clear();
        }
    }

    private void MarkHandled(string key)
    {
        lock (_sync)
        {
            _state[key] = null;
        }
    }

    private async Task OfferAsync(string targetLanguage, LocalModelSettings localModel, string key)
    {
        try
        {
            if (DeclinedModelPrompts.IsDeclined(targetLanguage))
            {
                DiagnosticLog.Info(Source, $"Not offering a model for {targetLanguage}: the user said not to ask again.");
                MarkHandled(key);
                return;
            }

            // The status is about the model the Engine was last told to use, so it is told first.
            ITranslatorService service = await connection.GetServiceAsync(CancellationToken.None).ConfigureAwait(false);
            await connection.SendLocalModelSettingsAsync(service, localModel, CancellationToken.None).ConfigureAwait(false);
            ModelInstallStatus status = await service
                .GetModelStatusAsync(SourceLanguage, targetLanguage, CancellationToken.None).ConfigureAwait(false);

            DiagnosticLog.Info(Source, $"The Engine says the model for {targetLanguage} is: {status.State}.");

            // Only "no model yet" is worth asking about. A language the server has no model for, or a
            // download already running, is not a question for the user.
            if (status.State != ModelInstallState.NotInstalled)
            {
                MarkHandled(key);
                return;
            }

            // A user who has the model is asked only about the program that runs it, which is what is missing.
            string message = status.RuntimeOnly
                ? UiText.Format(UiText.RuntimeOffer, DescribeSize(status.TotalBytes), DescribeHosts(status.SourceHosts))
                : UiText.Format(
                    UiText.ModelOffer,
                    DisplayName(targetLanguage),
                    DescribeSize(status.TotalBytes),
                    DescribeHosts(status.SourceHosts));

            InfoBarHandle? bar = null;
            bar = await InfoBars.ShowAsync(
                message,
                [DownloadLabel, NotNowLabel, NeverLabel],
                async label =>
                {
                    if (bar != null)
                    {
                        await bar.CloseAsync().ConfigureAwait(false);
                    }

                    if (label == DownloadLabel)
                    {
                        await InstallAsync(targetLanguage, localModel).ConfigureAwait(false);
                    }
                    else if (label == NeverLabel)
                    {
                        DeclinedModelPrompts.Decline(targetLanguage);
                    }
                }).ConfigureAwait(false);

            // No bar means Visual Studio had nowhere to show one. That is worth another go later, not worth giving up on.
            if (bar != null)
            {
                MarkHandled(key);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Offering a language model failed: {ex}");
        }
    }

    // The user has agreed. The Engine does the work; this just starts it and keeps the user informed.
    private async Task InstallAsync(string targetLanguage, LocalModelSettings localModel)
    {
        try
        {
            ITranslatorService service = await connection.GetServiceAsync(CancellationToken.None).ConfigureAwait(false);
            await connection.SendLocalModelSettingsAsync(service, localModel, CancellationToken.None).ConfigureAwait(false);

            // Whether only the program that runs the model is fetched, for the words the end is told in.
            bool runtimeOnly = (await service
                .GetModelStatusAsync(SourceLanguage, targetLanguage, CancellationToken.None).ConfigureAwait(false)).RuntimeOnly;

            ModelInstallStatus status = await service
                .StartModelInstallAsync(SourceLanguage, targetLanguage, CancellationToken.None).ConfigureAwait(false);

            DiagnosticLog.Info(Source, $"Installing the model for {targetLanguage} was started: {status.State}.");

            for (int round = 0; ; round++)
            {
                // No time limit: gigabytes over a slow connection take hours. The Engine gives up on a download that
                // has stopped moving, and the state then says so.
                while (status.State == ModelInstallState.Installing)
                {
                    await ShowStatusAsync(DescribeProgress(status)).ConfigureAwait(false);
                    await Task.Delay(750).ConfigureAwait(false);

                    status = await service
                        .GetModelStatusAsync(SourceLanguage, targetLanguage, CancellationToken.None).ConfigureAwait(false);
                }

                // Not installed once an installation has ended means it was for the model chosen before; the one
                // chosen now is installed next, once.
                if (status.State != ModelInstallState.NotInstalled || round > 0)
                {
                    break;
                }

                status = await service
                    .StartModelInstallAsync(SourceLanguage, targetLanguage, CancellationToken.None).ConfigureAwait(false);
            }

            DiagnosticLog.Info(Source, $"Installing the model for {targetLanguage} ended: {status.State}.");

            if (status.State == ModelInstallState.Installed)
            {
                Installed?.Invoke(this, EventArgs.Empty);
                await ShowStatusAsync(string.Empty).ConfigureAwait(false);
                await ShowInstalledAsync(
                    runtimeOnly ? UiText.RuntimeInstalled : UiText.ModelInstalled, localModel, status.UnusedBytes).ConfigureAwait(false);
                return;
            }

            await ShowStatusAsync(string.Empty).ConfigureAwait(false);
            await OfferRetryAsync(
                targetLanguage, localModel, status.Detail ?? UiText.ModelInstallFailed).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Installing a language model failed: {ex}");
            await OfferRetryAsync(targetLanguage, localModel, UiText.ModelInstallFailed).ConfigureAwait(false);
        }
    }

    // The model is ready: said on a bar rather than in the status bar, where the end of a long download is easily
    // missed, with the way to what the extension now does, and the question about a model chosen before if one is
    // still on disk.
    private async Task ShowInstalledAsync(string message, LocalModelSettings localModel, long unusedBytes)
    {
        bool askAboutUnused = unusedBytes > 0;
        string[] buttons = [];

        if (askAboutUnused)
        {
            message += " " + UiText.Format(UiText.UnusedModelOffer, DescribeSize(unusedBytes));
            buttons = [RemoveUnusedLabel, KeepUnusedLabel];
        }

        InfoBarHandle? bar = null;
        bar = await InfoBars.ShowAsync(
            message,
            buttons,
            links: [UiText.HowToUseLink],
            async label =>
            {
                // The guide leaves an unanswered question on the bar, to be answered after reading.
                if (label == UiText.HowToUseLink)
                {
                    if (!askAboutUnused && bar != null)
                    {
                        await bar.CloseAsync().ConfigureAwait(false);
                    }

                    await HowToUse.ShowAsync(HelpSection.Tooltips).ConfigureAwait(false);
                    return;
                }

                if (bar != null)
                {
                    await bar.CloseAsync().ConfigureAwait(false);
                }

                if (label == RemoveUnusedLabel)
                {
                    await RemoveUnusedAsync(localModel).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);

        // Nowhere to put a bar: the status bar says it, as it did before.
        if (bar is null)
        {
            await ShowStatusAsync(message).ConfigureAwait(false);
        }
    }

    // The bar may have waited a long time for its answer. The Engine deletes every model but the one it was last told
    // to use, so it is told the one chosen now, and nothing is deleted if that is no longer the one just installed:
    // the "model used before" the bar spoke of would then be the one the user went back to.
    private async Task RemoveUnusedAsync(LocalModelSettings installed)
    {
        try
        {
            LocalModelSettings chosen = (await TranslatorOptions.Shared.ReadAsync(CancellationToken.None).ConfigureAwait(false)).LocalModel;

            if (chosen.Model != installed.Model)
            {
                DiagnosticLog.Info(Source, $"Not removing the models no longer used: the model chosen changed to {chosen.Model} meanwhile.");
                return;
            }

            ITranslatorService service = await connection.GetServiceAsync(CancellationToken.None).ConfigureAwait(false);
            await connection.SendLocalModelSettingsAsync(service, chosen, CancellationToken.None).ConfigureAwait(false);
            long freed = await service.RemoveUnusedModelsAsync(CancellationToken.None).ConfigureAwait(false);
            DiagnosticLog.Info(Source, $"Removing the models no longer used freed {freed} bytes.");

            if (freed > 0)
            {
                await ShowStatusAsync(UiText.Format(UiText.UnusedModelsRemoved, DescribeSize(freed))).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"Removing the models no longer used failed: {ex}");
        }
    }

    private async Task OfferRetryAsync(string targetLanguage, LocalModelSettings localModel, string reason)
    {
        InfoBarHandle? bar = null;
        bar = await InfoBars.ShowAsync(
            reason,
            [TryAgainLabel],
            async label =>
            {
                if (bar != null)
                {
                    await bar.CloseAsync().ConfigureAwait(false);
                }

                await InstallAsync(targetLanguage, localModel).ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    private static string DescribeProgress(ModelInstallStatus status)
    {
        if (status.TotalBytes <= 0)
        {
            return UiText.Downloading;
        }

        return UiText.Format(UiText.DownloadingProgress, ToMegabytes(status.DoneBytes), ToMegabytes(status.TotalBytes));
    }

    // Gigabytes for the model, megabytes when only the server is missing: "about 0.0 GB" said nothing.
    private static string DescribeSize(long bytes) => bytes switch
    {
        <= 0 => UiText.SizeUnknown,
        < 1073741824 => UiText.Format(
            UiText.SizeMegabytes, Math.Max(1, Math.Round(bytes / 1048576.0)).ToString("0", UiText.Culture)),
        _ => UiText.Format(UiText.SizeGigabytes, (bytes / 1073741824.0).ToString("0.0", UiText.Culture)),
    };

    // "huggingface.co and github.com", joined in the language of Visual Studio.
    private static string DescribeHosts(IReadOnlyList<string> hosts) => hosts.Count switch
    {
        0 => string.Empty,
        1 => hosts[0],
        _ => UiText.Format(UiText.HostsJoined, string.Join(", ", hosts.Take(hosts.Count - 1)), hosts[hosts.Count - 1]),
    };

    private static string ToMegabytes(long bytes) =>
        (bytes / 1048576.0).ToString("0.0", UiText.Culture);

    // The language by its own name and without a region, as the language list shows it: "русский", not "русский (Россия)".
    private static string DisplayName(string language) => TargetLanguages.NativeName(
        TargetLanguages.Choices.FirstOrDefault(choice => TargetLanguages.IsSameLanguage(choice, language)) ?? language);

    // The status bar is the quiet place for progress; a bar over the editor for every percent would be a nuisance.
    // The service is fetched before the main thread is entered, for the reason given in InfoBars.ShowAsync.
    private static async Task ShowStatusAsync(string text)
    {
        object? service = await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(SVsStatusbar));

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        if (service is IVsStatusbar statusBar)
        {
            statusBar.SetText(text);
        }
    }
}