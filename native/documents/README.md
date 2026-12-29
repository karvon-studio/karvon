# karvon-documents

The document engines Karvon's Documents module loads (`src/Karvon.Documents`): the MCP servers of
[PdfCraft](https://github.com/storytold/pdfcraft), [WordCraft](https://github.com/storytold/wordcraft),
[GridCraft](https://github.com/storytold/gridcraft) and [DeckCraft](https://github.com/storytold/deckcraft), headless,
at the commits `Cargo.toml` and `prepare.py` pin, behind a C ABI (`src/lib.rs`).

```sh
python3 prepare.py               # the patched engines, in engines/ (not in git); again after a patch changes
cargo build --release --locked   # target/release/libkarvon_documents.so; the tests' live tests use it
```

GridCraft's PDF writer comes from `vendor/gridcraft-pdf`, which embeds fonts for text like Cyrillic (see its README).

## Patches

WordCraft, GridCraft, DeckCraft and craft-libs (what reads and writes WordCraft's files) are built with `patches/` on them:
they lost or changed something in a user's file, or answered Claude that a thing was done which was not. Upstream's newest
commits (looked at on 2026-12-29) have only the dates and the chart's style of these. To change one, edit it in
`engines/<name>`, then `python3 prepare.py --diff`. To take a newer commit, put it in `COMMITS`, delete what upstream has by
then from the patch, and this list is what to look for:

- **gridcraft**
  - A style toggle, an alignment, a font size and decimal places start from the named range's own first cell, not from the
    selected one; `format_range` is one undo step and aligns rather than toggles.
  - `merge` says which cells it emptied (`cleared`, `clearedCount`), and Merge & Center that it unmerged.
  - `05.04.2026` is a date, day first, wherever Karvon runs; Cyrillic text sorts by its alphabet, Ў Қ Ғ Ҳ and all.
  - A chart has style 2, Excel's own default: it had 1, which Excel draws in grays. One another program made, and nobody
    changed, is written with its own XML and the values of now (`file_charts`): it lost what GridCraft has no model of.
  - Opening and saving keeps a row's height, no page setup where there was none, and the scale; a new sheet has the paper
    of the others.
  - An error of a formula names its cell; one of an unknown argument lists those there are.
- **wordcraft**
  - `edit.replace` without `with` is an error: it deleted what it found.
  - `table.borders` outside and inside leave the other sides.
  - A header, a footer and a page number go to the first section when no section has one: they were on the last pages only.
  - Page borders measured from the text, a link's tooltip: kept.
  - Without Aptos, Calibri or Cambria installed a line is as high as theirs, not as the font's in their place
    (`office_lines`, which `src/lib.rs` turns on): a page has as many lines as in Word and in Karvon's preview.
  - `select.range` with a place that is not there is an error, not the nearest place.
  - A batch is one undo step.
- **craft-libs**
  - RTF has the headers and footers, Markdown the footnotes and endnotes.
  - Shading by a pattern (`pct25`) is read as its mixed colour; `offsetFrom` and a text box's shape are kept.
- **deckcraft**
  - Text shrunk to fit is saved as shrunk (`fontScale`): PowerPoint showed it running over.
  - `slide.new` is an error when the layout has no place for the title or the body; the body is not put in a picture's place.
  - `add_shape` and a batch are one undo step.
  - `slide.inspect` lists the shapes of a slide master and its layouts too (`master`, `layout`).

A new version: raise `version`, run the `documents` workflow, upload its zips (and their `SHA256SUMS`) to a
`documents-<version>` prerelease, and pin the version and hashes in `DocumentEnginesLocator`.
