using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using Microsoft.VisualStudio.PlatformUI;

namespace VisualStudioTranslator.Vsix.Help;

/// <summary>
/// A link in the look of Visual Studio's own: the theme's colour for links, underlined while the mouse is over it or
/// the keyboard's focus is on it, so a user moving through a page with Tab sees where they are.
/// </summary>
internal static class ThemedLink
{
    public static Hyperlink Create(string text, Action click)
    {
        // No dotted frame around it: the underline already shows where the keyboard's focus is.
        Hyperlink link = new(new Run(text)) { TextDecorations = null, Cursor = Cursors.Hand, FocusVisualStyle = null };
        link.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ControlLinkTextBrushKey);

        void Underline() =>
            link.TextDecorations = link.IsMouseOver || link.IsKeyboardFocused ? TextDecorations.Underline : null;

        link.MouseEnter += (_, _) => Underline();
        link.MouseLeave += (_, _) => Underline();
        link.GotKeyboardFocus += (_, _) => Underline();
        link.LostKeyboardFocus += (_, _) => Underline();
        link.Click += (_, _) => click();

        return link;
    }
}