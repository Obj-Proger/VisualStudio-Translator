using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using VisualStudioTranslator.Core.Languages;
using VisualStudioTranslator.Vsix.Resources;

namespace VisualStudioTranslator.Vsix.Options;

/// <summary>
/// The settings page for a Visual Studio that has the new settings experience (Unified Settings) turned off,
/// as Visual Studio 2022 has by default. Where it is on, Visual Studio hides this page and shows the same
/// settings from <c>Options\registration.json</c> instead; <see cref="TranslatorOptions"/> reads whichever is in use.
/// The GUID is fixed because registration.json names it as the page the new settings take the place of, so that
/// opening this page, as How to Use does, opens them there.
/// </summary>
[Guid("0bd859d0-9ad5-4721-a5af-b0940d7192aa")]
public sealed class GeneralOptionsPage : DialogPage
{
    // The names of UiText's texts, which the attributes below show in the language of Visual Studio.
    private const string Category = nameof(UiText.SettingsGeneral);
    private const string LocalCategory = nameof(UiText.SettingsLocalTranslation);

    [LocalizedCategory(Category)]
    [LocalizedDisplayName(nameof(UiText.SettingsTranslateTooltips))]
    [LocalizedDescription(nameof(UiText.SettingsTranslateTooltipsDescription))]
    [DefaultValue(true)]
    public bool TranslateTooltips { get; set; } = true;

    [LocalizedCategory(Category)]
    [LocalizedDisplayName(nameof(UiText.SettingsTargetLanguage))]
    [LocalizedDescription(nameof(UiText.SettingsTargetLanguageDescription))]
    [DefaultValue(TargetLanguages.FollowVisualStudio)]
    [TypeConverter(typeof(LanguageChoiceConverter))]
    public string TargetLanguage { get; set; } = TargetLanguages.FollowVisualStudio;

    [LocalizedCategory(Category)]
    [LocalizedDisplayName(nameof(UiText.SettingsTranslateErrors))]
    [LocalizedDescription(nameof(UiText.SettingsTranslateErrorsDescription))]
    [DefaultValue(true)]
    public bool TranslateErrors { get; set; } = true;

    [LocalizedCategory(Category)]
    [LocalizedDisplayName(nameof(UiText.SettingsReplaceOriginal))]
    [LocalizedDescription(nameof(UiText.SettingsReplaceOriginalDescription))]
    [DefaultValue(true)]
    public bool ReplaceOriginal { get; set; } = true;

    [LocalizedCategory(LocalCategory)]
    [LocalizedDisplayName(nameof(UiText.SettingsModel))]
    [LocalizedDescription(nameof(UiText.SettingsModelDescription))]
    [DefaultValue(ModelChoiceConverter.Automatic)]
    [TypeConverter(typeof(ModelChoiceConverter))]
    public string Model { get; set; } = ModelChoiceConverter.Automatic;

    [LocalizedCategory(LocalCategory)]
    [LocalizedDisplayName(nameof(UiText.SettingsUseGraphicsCard))]
    [LocalizedDescription(nameof(UiText.SettingsUseGraphicsCardDescription))]
    [DefaultValue(true)]
    public bool UseGraphicsCard { get; set; } = true;
}