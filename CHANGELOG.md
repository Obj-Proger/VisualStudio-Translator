# Changelog

What changes from one version of Visual Studio Translator to the next. Versions follow
[Semantic Versioning](https://semver.org): a fix raises the last number, a new feature the middle one.

## [1.0.0] - 2026-11-29

The first release.

### Translates

- Tooltips in the editor, for every language Visual Studio shows them for: documentation on hover, the method and
  parameter descriptions while typing a call, the description beside the completion list, and error and warning
  messages. Code in a tooltip keeps its colours and is not translated; *Show original* brings back the English text.
- Selected text in the editor: Ctrl+Shift+Alt+T or *Translate Selection* in the context menu shows the translation
  beside it.
- Error List messages: *Translate Message* in the context menu.
- Any text, in the translator window: *View > Other Windows > Translator*.
- Into English, Russian, German, French, Spanish, Italian, Portuguese (Brazil), Polish, Czech, Turkish, Chinese
  (Simplified), Japanese or Korean; by default, the language Visual Studio is shown in.

### On your computer

- A Gemma 4 model translates locally through llama.cpp: no account, no subscription, nothing of your code sent
  anywhere. The quality model (about 5.4 GB) or the light one (about 3.5 GB) is chosen by the computer's memory, or
  in the settings.
- The model and its runtime are downloaded only after you agree, from the bar the extension shows the first time it
  needs them. Switching models later offers to delete the one no longer used.
- A graphics card is used when there is one (AMD, Intel or NVIDIA, built-in ones included), the processor otherwise.
- Translations are cached on disk, so text translated once comes back at once.

### In Visual Studio

- Visual Studio 2022 17.14 or later, and Visual Studio 2026, with its new settings window.
- Settings under *Tools > Options > Visual Studio Translator*.
- A guide in Visual Studio's own language: *Help > Visual Studio Translator: How to Use*.
- The extension's own texts in the same 13 languages it translates into.

[1.0.0]: https://github.com/Obj-Proger/VisualStudio-Translator/releases/tag/v1.0.0
