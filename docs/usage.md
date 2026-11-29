# Using Visual Studio Translator

The same guide is in Visual Studio, in its language: *Help > Visual Studio Translator: How to Use*, or the *How to use*
link at the top of the translator window.

## Tooltips in the editor

The extension translates the documentation Visual Studio shows as you write code. There is nothing to press.

- **When you hover over code**, the description of a type, method or parameter is replaced by its translation. While
  it is on its way, a thin strip slides under the tooltip; then a *Show original* link switches between the two. Where
  the extension cannot match the tooltip's lines exactly, it shows the translation below the original instead. The
  messages of errors and warnings over underlined code are translated too.
- **When you type a call's arguments**, the popup with the method's signatures shows the descriptions of the method and
  of the current parameter translated; the signatures themselves stay as they are. The popup has no room for a link
  back to the original, and where the extension cannot match its lines exactly it leaves the popup as it is.
- **In the completion list** (IntelliSense), the description shown beside the selected item is translated in place,
  once the list shows it. Like signature help, it has no link back, and a description that cannot be matched exactly is
  left as it is.

Code and names are not translated. This works in any programming language for which Visual Studio shows such tooltips:
C#, Visual Basic, F#, C++, JavaScript, TypeScript, Python and others. All three follow the *Translate tooltips* setting.

## Translating a selection

Select text in the editor, such as a comment, and press Ctrl+Shift+Alt+T or choose *Translate Selection* from the
context menu. The translation appears in a tooltip beside the selection, with links to copy it or open it in the
translator window; Escape, or moving the caret, closes it.

Comment markers and documentation tags are left out, so only the text is translated. A selection longer than 1,500
characters opens in the translator window instead.

## The translator window

*View > Other Windows > Translator*, or Ctrl+Shift+Alt+T when nothing is selected in the editor. Type or paste text,
then select *Translate* or press Ctrl+Enter; the translation appears next to it. The language to translate into is
chosen at the top of the window.

In the Error List, select entries and choose *Translate Message* from the context menu.

## The model

The Gemma 4 language model translates on your own computer. The first time something is to be translated, the extension
offers to download the model and the runtime that runs it; after that, everything works offline, and nothing from your
code or text is sent anywhere. Which model depends on your computer's memory:

- **Gemma 4 E4B**, about 5.4 GB: the better translations, with 16 GB of memory or more;
- **Gemma 4 E2B**, about 3.5 GB: faster and lighter, with less.

Each comes with its draft model, about 100 MB of the size above: a small model that guesses a few words ahead for the
big one to check, so translations come sooner and are no different. The model uses a graphics card when there is one
(AMD, Intel or NVIDIA, built-in ones included) and the processor otherwise. The first translation after Visual Studio
starts, or after a break, takes a few seconds while the model loads into memory.

Choosing the other model in the settings downloads it the first time it is needed. Once it is in place, the bar that
says so also offers to delete the model used before, to free its gigabytes; nothing is deleted without asking, and
going back to that model later downloads it again.

A text translated once comes from a cache on your disk the next time, and text already in the language you translate
into is left as it is.

## Settings

*Tools > Options > Visual Studio Translator*, or *Open Settings* in How to Use:

| Setting | Default |
|---|---|
| Translate tooltips | On |
| Translate into: one of 13 languages | Same as Visual Studio |
| Translate error messages | On |
| Replace the original with the translation (when off, the translation is shown below the original) | On |
| Language model: quality or light | Automatic, by the computer's memory |
| Use the graphics card (turn it off to keep the card free for other work) | On |

## Troubleshooting

- **Tooltips are not translated.** Check that the model is downloaded (until it is, a bar at the top of Visual Studio
  offers to download it) and that *Translate tooltips* is on. If you chose *Don't ask again* on that bar, How to Use
  offers the download again in its *Troubleshooting* section; deleting
  `%LOCALAPPDATA%\VisualStudioTranslator\declined-models.txt` and restarting Visual Studio does the same.
- **Part of the text stays untranslated.** Single words and code are not translated, and text already in the language
  you translate into stays as it is. A translation that fails the extension's checks is replaced by the original.
- **Translations appear slowly.** On the processor, the model is several times slower: turn on *Use the graphics card*,
  or choose the light model.

When something does not work, the logs say why. They hold states and reasons for errors, never the text being
translated:

- `%LOCALAPPDATA%\VisualStudioTranslator\logs\vsix.log`, the extension's;
- the Engine's, in the same folder.

Problems can be reported on [GitHub](https://github.com/Obj-Proger/VisualStudio-Translator/issues).