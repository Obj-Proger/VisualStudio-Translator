using System.ComponentModel.Design;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using VisualStudioTranslator.Vsix.Options;
using VisualStudioTranslator.Vsix.Service;
using VisualStudioTranslator.Vsix.Setup;

namespace VisualStudioTranslator.Vsix.Help;

/// <summary>The sections of <see cref="HowToUseDialog"/>, in the order it lists them.</summary>
internal enum HelpSection
{
    Tooltips,
    Selection,
    Window,
    Model,
    Settings,
    Troubleshooting,
}

/// <summary>
/// Opens "How to use" from wherever it is offered: Help &gt; Visual Studio Translator: How to Use, the link in the
/// translator window, and the bar that says the language model is installed. The package attaches itself as it
/// loads, so that the dialog can open the settings page.
/// </summary>
internal static class HowToUse
{
    private const string Source = nameof(HowToUse);

    private static VisualStudioTranslatorPackage? _package;

    public static void Attach(VisualStudioTranslatorPackage package) => Volatile.Write(ref _package, package);

    /// <summary>Shows the dialog from any thread, and returns once it is closed.</summary>
    public static async Task ShowAsync(HelpSection section)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        Show(section);
    }

    /// <summary>Shows the dialog at <paramref name="section"/>, and returns once it is closed.</summary>
    public static void Show(HelpSection section)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            // The way back from "Don't ask again" is offered only to a user who said it.
            HowToUseDialog dialog = new(section, DeclinedModelPrompts.IsAnyDeclined() ? AskAgain : null);
            dialog.ShowModal();

            // Only once the dialog is closed: the settings window is modal too, and would otherwise open over it.
            if (dialog.SettingsRequested)
            {
                OpenSettings();
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error(Source, $"How to use could not be shown: {ex}");
        }
    }

    // The classic page where it is shown. Unified Settings has no documented way to be opened at a category of its
    // own, and asking for the classic page there opens the old Options dialog without it, so there the settings window
    // is opened as Tools > Options opens it, and the help text says where in it to look.
    private static void OpenSettings()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Volatile.Read(ref _package) is not { } package)
        {
            DiagnosticLog.Info(Source, "The settings were not opened: the package has not loaded yet.");
            return;
        }

        if (!TranslatorOptions.Shared.UsesUnifiedSettings)
        {
            package.ShowOptionPage(typeof(GeneralOptionsPage));
            return;
        }

        if (((IServiceProvider)package).GetService(typeof(IMenuCommandService)) is IMenuCommandService commands)
        {
            commands.GlobalInvoke(
                new CommandID(VSConstants.GUID_VSStandardCommandSet97, (int)VSConstants.VSStd97CmdID.ToolsOptions));
        }
    }

    // Forgets every "don't ask again", in the file and in this session, so the next translation that needs the model
    // offers it. False when the file could not be deleted, in which case nothing changes.
    private static bool AskAgain()
    {
        if (!DeclinedModelPrompts.Clear())
        {
            DiagnosticLog.Info(Source, "The declined languages could not be forgotten: the file could not be deleted.");
            return false;
        }

        ModelSetupPrompt.Shared.ForgetAnswers();
        DiagnosticLog.Info(Source, "The language model is to be offered again.");
        return true;
    }
}