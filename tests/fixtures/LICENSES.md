# Fixture licences and provenance

All files here are created by this project and released under CC0 1.0. No third-party PDF is included.

| File | Produced by | Purpose |
|---|---|---|
| `simple-text.pdf` | `make-fixtures.ps1` | 1 page, text "Hello VersoPDF fixture" |
| `three-pages.pdf` | `make-fixtures.ps1` | 3 pages, "Page one/two/three" |
| `javascript.pdf` | `make-fixtures.ps1` | OpenAction `app.alert` + calculation scripts on text field `t` (initial value `initial`) |
| `malformed-garbage.pdf` | `make-fixtures.ps1` | starts with `%PDF-` but no structure; pdf.js must report an invalid PDF |
| `not-a-pdf.pdf` | `make-fixtures.ps1` | no `%PDF-` signature; the host must refuse it |
| `links.pdf` | `make-fixtures.ps1` | 3 link annotations: `https://example.com/`, `javascript:alert(1)`, `file:///C:/Windows/win.ini` |
| `form.pdf` | `make-fixtures.ps1` | AcroForm: text field `name`, checkbox `agree` (`/Yes`, `/Off` appearances); no JavaScript |

Regenerate: `powershell -File tests/fixtures/make-fixtures.ps1`.
Validation: `qpdf --check` passes on all PDFs except the deliberately broken ones; `mutool draw -F txt` extracts the expected text.
| `annotated.pdf` | `make-fixtures.ps1` | FreeText and Stamp with appearances, plus a Square without one |
| `outlines.pdf` | `make-fixtures.ps1` | `/PageMode /UseOutlines`, `/PageLayout /TwoColumnLeft` and one outline entry |
| `signature-source.pdf` | `make-fixtures.ps1` | 600 x 200 pt page rendered to a 600 x 200 px signature PNG |
| `signed-fake.pdf` | `make-fixtures.ps1` | signature field whose `/V` has `/ByteRange` and `/Contents` (fake, never valid); saves must stay incremental (F14 exception) |
| `pages-plain.pdf` | `make-fixtures.ps1` | F21: 5 pages `MARKER-P1..P5`, page 2 `/Rotate 90`, fields `name = Alice` (page 2) and `agree` (page 4), 3-entry outline, named destinations `ch3`/`ch4`, links, `/PageLabels` `i ii A-1 A-2 A-3`, hidden layer "SECRET LAYER", XMP, `/Lang`, `/Info`, `/ID`; no markup annotation |
| `pages-rich.pdf` | `make-fixtures.ps1` | `pages-plain.pdf` plus a `/Text` note without appearance, its `/Popup` and a `/FreeText` with appearance (`EXISTING-NOTE`) on page 3 |
| `pages-rich-flattenable.pdf` | `make-fixtures.ps1` | `pages-plain.pdf` plus a `/FreeText` and a `/Stamp`, both with appearance, on page 3 (qpdf can flatten everything) |
| `pages-hidden-highlight.pdf` | `make-fixtures.ps1` | `pages-plain.pdf` plus one hidden `/Highlight` (`/F 2`) without appearance on page 3 (needed by E-F21-03) |
| `pages-other.pdf` | `make-fixtures.ps1` | 2 pages `MARKER-O1/O2`, fields `name = Zed` and `other = O-VALUE`, one outline entry; the file inserted into the pages fixtures |
