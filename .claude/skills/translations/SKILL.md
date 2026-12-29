---
name: translations
description: Add or change Karvon's user-facing text with its Russian and Uzbek translations (src/Karvon.Core/Lang/{ru,uz}/ide.json), keeping what is sent to Claude and other agents in English. Use whenever UI text is added, reworded or removed.
---

# Karvon's text and its translations

## Where the text lives

- **In code, in English.** Use `L.T("...")`, `L.F("... {0}", value)`, `Loc.SetText(...)`, or in XAML `v:Loc.Text`,
  `v:Loc.Tip` and `v:Loc.Header`. The text must be a plain literal, not an interpolated string.
- **Translations** are in `src/Karvon.Core/Lang/ru/ide.json` and `src/Karvon.Core/Lang/uz/ide.json`. The key is the
  English text, word for word.

## What is checked

`LanguageTests.Every_text_of_Karvon_has_its_Russian_and_its_Uzbek` fails when a text has no Russian or no Uzbek, or when
the placeholders (`{0}`...) or the access key (`_`) differ from the English. Run `-class Karvon.Tests.LanguageTests`
after any text change.

## Changing a text

- **Reworded:** the key changes. Replace the old entry in both files rather than adding a second one, and remove the
  entries of text that is gone.
- **Uzbek** is in Latin script. Write `o‘` and `g‘` with U+2018, and the apostrophe as `’`, as the existing entries do.

## Never translated

Text sent to Claude or other agents stays in English whatever the UI language: tool descriptions, prompts, tool results,
messages between agents, and the `<ide_context>` block. Only what the user reads in Karvon's own windows is translated.
