# 02. Commenting, Fill & Sign, Forms, Content editing, Signatures

Reference product: Adobe Acrobat DC 21.007 (32-bit). Target stack: PDFium `162.0.8244` and PDFsharp `6.2.4`, both as pinned in the repo.

**Source codes**

| Code | Meaning |
|---|---|
| O | Observed in the install: command names in `Acrobat\AcroApp\ENU\*.aapp`, plug-in and resource file names. Proves the command exists, not how it behaves. |
| S | Read in library source or headers: PDFium branch `chromium/8244`, PDFsharp tag `v6.2.4` |
| D | Public documentation (list at the end) |
| K | Prior knowledge of Acrobat or ISO 32000-1; not re-checked. Confirm in the UI before treating as exact parity. |

**Priority**: P0 must, P1 should, P2 nice. Section numbers refer to ISO 32000-1:2008.

**Shortcuts**: single-letter keys work only when *Preferences > General > Use single-key accelerators to access tools* is on (D). They must never fire while a text control has focus. "none" means no shortcut found.

## 1. Rules that apply to every row

### 1.1 Common annotation dictionary (12.5.2, 12.5.6.2)

Write these on every markup annotation we create:

| Key | Value |
|---|---|
| `Type`, `Subtype` | `/Annot`, name per row |
| `Rect` | Encloses the whole appearance, including line width and arrowheads |
| `P` | Reference to the page |
| `NM` | Unique text string (GUID). Our stable ID for undo and replies |
| `M`, `CreationDate` | `D:YYYYMMDDHHmmSS+hh'mm'` |
| `T` | Author. User-editable preference; do not silently use the Windows account name |
| `Contents` | Comment text, or alternate text |
| `C` | RGB array 0..1. An empty array means transparent |
| `CA` | Opacity 0..1 |
| `F` | 4 (Print). Sticky notes: 28 (Print, NoZoom, NoRotate) |
| `BS` | `<</W w /S /S>>`, or `/S /D /D [..]` for dashed |
| `AP` | `<</N ref>>`, a form XObject. Always write it |
| `Popup` | Optional reference to a `/Popup` annotation whose `Parent` points back |

**Appearance streams.** Viewers may synthesise a missing `AP`, but results differ and some draw nothing. Always write `AP/N` with correct `BBox`, `Matrix` and `Resources`. Opacity must be in the stream (`ExtGState` `ca`/`CA`) as well as in `/CA`. When a property changes, regenerate `AP`; a stale one wins over the dictionary.

**QuadPoints order.** ISO text says counter-clockwise, but Acrobat writes and expects top-left, top-right, bottom-left, bottom-right (K). Write that order; accept either.

**Page rotation and CropBox.** Store all coordinates in unrotated default user space. Test every tool on pages with `/Rotate 90` and a non-zero CropBox origin.

### 1.2 Library routes

| Route | Meaning |
|---|---|
| **PF** | PDFium public API is enough |
| **PS** | PDFsharp high-level API is enough |
| **PS-raw** | Build `PdfDictionary` / `PdfArray` / form XObject by hand in PDFsharp. Can express any PDF object |
| **NET** | .NET Framework (`SignedCms`, `X509Chain`) |

### 1.3 Library gaps that shape the design

| # | Gap | Consequence |
|---|---|---|
| G1 | `FPDFPage_CreateAnnot` supports only circle, fileattachment, freetext, highlight, ink, link, popup, square, squiggly, stamp, strikeout, text, underline (S) | Line, Polygon, PolyLine, Caret, Widget need PS-raw |
| G2 | `FPDFAnnot_SetStringValue` always writes a *string* object (S). There is no public setter for names, numbers, arrays or references | PDFium cannot write `IRT`, `RT`, `Popup`, `IT`, `LE`, `L`, `Vertices`, `CL`, `BS`, `BE`, `Name`, `AS`. Never use it for those keys: the type would be wrong |
| G3 | `FPDFAnnot_SetAP` sets only stream text; `Resources` gets just an ExtGState, and only when `CA` < 1 (S) | No fonts or images through this call. Object-based appearances (`FPDFAnnot_AppendObject`) work only for ink and stamp |
| G4 | PDFium generates missing appearances for circle, freetext, highlight, ink, popup, square, squiggly, strikeout, text, underline (S). Not for line, polygon, polyline, stamp, caret | Unsupported types with no `AP` are invisible in our own viewer too |
| G5 | `FPDFAnnot_SetColor` fails once `AP` exists (S) | Clear with `FPDFAnnot_SetAP(annot, NORMAL, NULL)`, set colour, regenerate |
| G6 | `FPDFPage_Flatten` ends by removing the page's whole `/Annots` array, and skips popups and hidden annotations (S) | Links are lost. It also zeroes the skew terms of the placement matrix, so rotated appearances may flatten wrongly. Do not use for "flatten form only" (AN-55) |
| G7 | PDFsharp 6.2.4 has typed classes only for Text, Link, RubberStamp, Widget and generic annotations (S). FreeText and Line classes exist only in later, AGPL-licensed lines | Use PS-raw |
| G8 | PDFsharp always rewrites and renumbers the whole file on save (S). No incremental update | Any PDFsharp save invalidates existing digital signatures. Detect and warn (AN-79) |
| G9 | `PdfTextField.Text` setter draws the appearance itself in Courier New 10, top-left, ignoring `DA`, `Q`, multiline and comb (S). `PdfComboBoxField` and `PdfListBoxField` set `V` but not `AP`. `PdfRadioButtonField.SelectedIndex` does not update each kid's `AS` | Do not fill forms with PDFsharp's typed setters. Fill with PDFium form-fill, or set `V`/`AS`/`AP` raw |
| G10 | PDFium's signature API is read-only: contents, byte range, subfilter, reason, time, DocMDP (S). It does no cryptographic check | Validate with NET |
| G11 | PDFium builds without V8 run no document JavaScript (K; `bblanchon.PDFium.Win32` is the non-V8 package) | Calculated and formatted fields do not update. Show a notice (AN-54) |
| G12 | PDFium has no annotation undo. `FORM_Undo/Redo` covers only the focused text field (S) | Undo is ours (AN-32) |

**Recommended split.** Keep an in-memory annotation model as the source of truth. Draw drags and previews as an overlay in the app. Write annotations with one PS-raw writer that also builds `AP`. Use PDFium for rendering, text quads, form filling and page objects. Never let both libraries hold unsaved changes to the same document: save from one, reload in the other. `FPDF_SaveAsCopy` with `FPDF_INCREMENTAL` is the only append-style save available.

## 2. Commenting

| ID | Feature | Behaviour | Shortcut | Priority | PDF representation | Library route/gap | Acceptance criterion | Source |
|---|---|---|---|---|---|---|---|---|
| AN-01 | Highlight text | Drag over text; one annotation spans all selected lines. With text already selected, the command applies at once | U | P0 | `/Highlight`, `QuadPoints` one quad per line run. `AP` fill uses `/BM /Multiply` | PF: quads from `FPDFText_CountRects`/`GetRect`, `AppendAttachmentPoints`; G4 generates `AP` | 3-line selection saves 1 annotation with 3 quads; text under it stays readable in a second viewer | O D S K |
| AN-02 | Underline | As AN-01 | Shift+U cycles highlight tools | P0 | `/Underline`, `QuadPoints`, stroke near baseline | PF | Reopened file shows a line under exactly the selected glyphs | O D S |
| AN-03 | Strikethrough | As AN-01. Acrobat calls it Cross Out | Shift+U cycle; Del on selection is K | P0 | `/StrikeOut`, `QuadPoints` | PF | Line passes through mid x-height; subtype is `StrikeOut` | O D S K |
| AN-04 | Squiggly | Underline variant, chosen in the underline's properties | none | P1 | `/Squiggly`, `QuadPoints`, zigzag stroke | PF | Subtype is `Squiggly`; wave visible at 100% | S K |
| AN-05 | Replace text / insert text | Strike selected text and attach replacement; or caret at a point with text to insert | Not confirmed | P2 | `/Caret` with `RD`, `Sy`. Replace = `/StrikeOut` with `IT /StrikeOutTextEdit`, `IRT` to the caret, `RT /Group` | PS-raw (G1, G2) | Replacement appears as one grouped comment in Acrobat | O K |
| AN-06 | Sticky note | Click places icon and opens a pop-up for text. Icon keeps its size when zooming | S; Ctrl+6 | P0 | `/Text`, `Name` (`/Note`, `/Comment`, `/Help`, `/Key`, `/Insert`, `/Paragraph`, `/NewParagraph`), `Open`, `F` 28 | PF creates it, but icon `Name` needs PS-raw (G2). Draw our own icon in `AP` | Text round-trips including Cyrillic and line breaks; icon stays constant size from 50% to 400% | O D S K |
| AN-07 | Pop-up note editor | Double-click or Enter opens; Esc closes; shows author, date, text. Available on every markup type | Enter, Esc | P0 | `/Popup` with `Parent`, `Open`, `Rect`. Text lives in the parent's `Contents` | Editor is a WinForms panel. Popup annotation is optional; link needs PS-raw | Editing text updates parent `Contents` and `M`; no orphan popup after delete | D K |
| AN-08 | Text box | Drag a box, type; font, size, colour, alignment, border, fill | X | P0 | `/FreeText`; `DA` (required), `Q` 0/1/2, `Contents`, optional `DS`, `RC`, `BS`. `C` is the *background* | PF creates and generates `AP` from `DA`, but border width needs `BS` (G2). Non-Latin text needs an embedded font, so use PS-raw | Text incl. Cyrillic renders the same in a second viewer; `DA` size matches UI | O D S K |
| AN-09 | Typewriter text | Click and type, no border or fill. Same as Fill & Sign text | none | P0 | `/FreeText`, `IT /FreeTextTypeWriter`, `BS /W 0`, no `C` | PS-raw for `IT` | Box has no border; grows with text | O K |
| AN-10 | Callout | Text box with a leader line and arrowhead. Moving the box keeps the tip in place | none | P1 | `/FreeText`, `IT /FreeTextCallout`, `CL` with 4 or 6 numbers, `LE`, `RD` (box inset inside `Rect`) | PS-raw (G2). PDFium's generated `AP` has no leader (S) | Tip stays fixed when box moves; `Rect` encloses box, knee and tip | O K |
| AN-11 | Freehand ink | Drag to draw; strokes made in succession join one annotation; smoothed | D selects current drawing tool; Shift+D cycles | P0 | `/Ink`, `InkList` = array of stroke arrays, `BS`; `AP` uses round caps and joins | PF: `AddInkStroke`; or path objects with `AppendObject`. Line width needs `BS`, or set it on the path object | 2 strokes save as `InkList` length 2; width matches UI within 0.1 pt | O D S |
| AN-12 | Eraser | Rubs out parts of ink only; other types untouched | Shift+D cycle | P1 | Rewrite `InkList`, splitting strokes at erased spans; delete annotation when empty | PF `RemoveInkList` then `AddInkStroke`; geometry is ours | Erasing mid-stroke leaves 2 strokes; erasing all removes the annotation | O D S |
| AN-13 | Rectangle | Drag; Shift gives a square; optional fill | D / Shift+D | P0 | `/Square`, `C` stroke, `IC` fill, `BS`, `RD` | PF; width via PS-raw or `SetBorder` | Stroke not clipped at `Rect`; fill independent of stroke | O D S K |
| AN-14 | Ellipse | Drag; Shift gives a circle | D / Shift+D | P0 | `/Circle`, as AN-13; `AP` is 4 Béziers | PF as AN-13 | Shift-drag gives equal width and height within 0.5 pt | O D S K |
| AN-15 | Line | Drag; Shift snaps to 45 degrees | D / Shift+D | P0 | `/Line`, `L [x1 y1 x2 y2]`, `LE [/None /None]`, `BS` | PS-raw (G1). PDFium reads it (`FPDFAnnot_GetLine`) and renders its `AP` | `L` equals drawn endpoints within 0.5 pt | O D S K |
| AN-16 | Arrow | Line with head at the end; styles selectable | D / Shift+D | P0 | `/Line`, `IT /LineArrow`, `LE [/None /OpenArrow]`. Also Square, Circle, Diamond, ClosedArrow, Butt, Slash, reversed arrows. `IC` fills heads | PS-raw; draw heads in `AP` | Head at drag end, not start; `Rect` includes head | O D K |
| AN-17 | Polygon | Click vertices; click start or double-click closes | D / Shift+D | P1 | `/Polygon`, `Vertices [x1 y1 ...]`, `C`, `IC`, `BS` | PS-raw (G1); PDFium reads `GetVertices` | N clicks save 2N numbers; shape closed | O D S |
| AN-18 | Connected lines | As AN-17, left open | D / Shift+D | P1 | `/PolyLine`, `Vertices`, `LE` | PS-raw (G1) | Path not closed; Esc cancels with no annotation | O D S |
| AN-19 | Cloud | Polygon with scalloped edge | Q | P2 | `/Polygon`, `IT /PolygonCloud`, `BE <</S /C /I 1>>` (or 2) | PS-raw; scallops generated by us in `AP` | Opens in Acrobat as a cloud; edges scalloped in other viewers | O D K |
| AN-20 | Standard stamps | Palette; click places at default size, then resize. Acrobat ships sets for standard, business, sign-here and others | K; J current stamp/attach | P1 | `/Stamp`, `Name` (`/Approved`, `/Draft`, `/Final`, `/Confidential`, ...), `AP` required in practice | PF `AppendObject` for art; `Name` needs PS-raw. PDFsharp `PdfRubberStampAnnotation` sets `Icon` but creates no `AP`. Draw our own designs | "Approved" stamp visible in a viewer that has no built-in stamps | O D S |
| AN-21 | Dynamic stamps | Text with author and current date/time, fixed at placement. Acrobat uses JavaScript inside its stamp file | as AN-20 | P1 | As AN-20; values baked into `AP` as text | Compose in C#; no JavaScript needed | Date equals placement time and does not change on reopen | O K |
| AN-22 | Custom image stamp | Pick PNG/JPG; saved to a personal palette; aspect ratio kept | as AN-20 | P1 | `/Stamp`, `AP` holding an image XObject, alpha in `SMask` | PF: `NewImageObj`, `SetBitmap` (BGRA) or `LoadJpegFileInline`, `AppendObject`. Or PS `XImage` in a form | Transparent PNG shows page behind; aspect error under 1% | O K S |
| AN-23 | Attach file as comment | Click a point, pick a file; double-click opens or saves it | J / Shift+J cycle | P1 | `/FileAttachment`, `FS` filespec (`F`, `UF`, `EF`), `EmbeddedFile` stream, `Name` `/PushPin`, `/Paperclip`, `/Graph`, `/Tag` | PF: `FPDFAnnot_AddFileAttachment` + `FPDFAttachment_SetFile`; no `AP` generated, so add icon by PS-raw | Extracted bytes have the same SHA-256; warn before opening executable types | O D S K |
| AN-24 | Audio comment | Records sound | Shift+J cycle | P2 | `/Sound` (deprecated in PDF 2.0) | Do not create. Leave existing ones untouched | Existing sound annotation survives save | O D K |
| AN-25 | Comments pane | List grouped by page with icon, author, date, text. Click goes to the comment, and selecting on page selects in list | none | P0 | Reads all pages' `Annots`; excludes `Popup`, `Widget`, `Link` and state replies | PF read: `GetSubtype`, `GetStringValue`, `GetLinkedAnnot("IRT")` | 500 comments on 200 pages list in under 2 s without blocking the UI | O K S |
| AN-26 | Reply | Threaded replies under a comment | R in the list | P1 | `/Text` with `IRT` ref to parent, `RT /R`, `Contents`, `T`, own `NM` | PS-raw write (G2) | Reply is threaded in Acrobat; no second icon drawn on page | D K S |
| AN-27 | Sort | Page, author, date, type, unread, colour | none | P1 | UI only | None needed | Each key gives a stable order; replies stay with parents | O D |
| AN-28 | Filter and search | By status, reviewer, type, colour; plus text search | none | P1 | UI only; never writes to the file | None needed | Filter shows "n of m"; clearing restores all; file unchanged | O D K |
| AN-29 | Review status | None, Accepted, Cancelled, Completed, Rejected | none | P1 | Reply `/Text` with `IRT`, `StateModel (Review)`, `State (Accepted)` etc., hidden (`F` includes 2). Latest per author wins (12.5.6.3) | PS-raw for `IRT` | Status set by us shows in Acrobat, and the reverse | D K |
| AN-30 | Checkmark | Personal tick per comment | Shift+K | P2 | `StateModel (Marked)`, `State (Marked)`/`(Unmarked)` | As AN-29 | Tick persists after reopen | D K |
| AN-31 | Delete | Del, context menu, or list. Locked comments cannot be deleted | Del | P0 | Remove from `Annots` with its popup, replies and state replies | PF `FPDFPage_RemoveAnnot` by index, highest first. Indexes shift: re-resolve by `NM` | No object left with `IRT` or `Parent` to the deleted item | K S |
| AN-32 | Undo / redo | Multi-level over create, edit, move, resize, delete, property changes | Ctrl+Z; Ctrl+Shift+Z, also Ctrl+Y | P0 | Not stored in PDF | Ours: command stack on the model (G12) | 20 mixed actions undone then redone give identical model state; delete+undo restores replies | K S |
| AN-33 | Select, move | Click selects; drag moves; arrows nudge; Shift+click multi-select | Arrows; Tab / Shift+Tab next/previous | P0 | Translate `Rect` plus every coordinate array: `QuadPoints`, `InkList`, `L`, `Vertices`, `CL` | PS-raw for arrays. `FPDFAnnot_SetRect` alone leaves them stale | After move, `Rect` and geometry agree. Text markups are not movable | D K S |
| AN-34 | Resize | Handles; Shift keeps ratio. Lines move by endpoint, polygons by vertex | none | P0 | Scale geometry and rebuild `AP`. Text box re-wraps at the same font size; stamp scales | PS-raw | Border width unchanged after 2x resize; stamp ratio kept | K |
| AN-35 | Properties | Colour, opacity, thickness, dash, fill, font, icon, author, subject. "Make properties default" per tool | Ctrl+E properties bar (K) | P0 | `C`, `IC`, `CA`, `BS`, `DA`, `Name`, `T`, `Subj` | PF for colour and opacity only without `AP` (G5); others PS-raw | 50% opacity red looks the same in a second viewer; default used for the next object | O K S |
| AN-36 | Lock | Locked comment cannot be moved, edited or deleted | none | P2 | `F` bit 8 (128) Locked; bit 10 (512) LockedContents | PF `SetFlags` | Drag and Del have no effect on a locked item | K S |
| AN-37 | Keep tool selected | Off: tool reverts after one use. On: stays until Esc | Esc | P1 | UI only | None needed | Both modes behave as stated for every tool | O K |
| AN-38 | Import / export comments | FDF or XFDF | none | P2 | FDF (12.7.7), XFDF (ISO 19444-1) | Neither library: write XFDF with `XmlWriter` | Exported file imports into Acrobat at the right positions | K |

## 3. Fill & Sign

These marks are for flat documents without form fields. The simplest portable output is annotations while editing, with an optional flatten on save. The visual signature here is **not** a digital signature; the UI must say so.

| ID | Feature | Behaviour | Shortcut | Priority | PDF representation | Library route/gap | Acceptance criterion | Source |
|---|---|---|---|---|---|---|---|---|
| AN-40 | Add text | Click, type; small toolbar for size and delete. Acrobat also offers comb spacing | none | P0 | As AN-09, or page text when flattened | As AN-08 | Typed text lands within 1 pt of the click baseline | O K |
| AN-41 | Cross, check, dot | Click places the mark; last size reused | none | P0 | `/Stamp` with a vector path `AP` | PF `CreateNewPath` + `AppendObject`. Draw paths; do not depend on a symbol font | Mark is centred on the click within 1 pt and stays sharp at 400% | O S |
| AN-42 | Circle, line | Circle an option; strike a line of text | none | P1 | `/Circle` and `/Line`, or `/Stamp` paths | As AN-14, AN-15 | Resizable; survives reopen | O |
| AN-43 | Date | Inserts today's date, editable. No dedicated button seen in the 21.007 tool list | none | P1 | As AN-40 | As AN-40 | Uses the user's regional short date by default | K O |
| AN-44 | Signature by typing | Name shown in a script-like face; choice of styles | none | P0 | `/Stamp`; text converted to paths or embedded font | Use an installed or open-licensed font. GDI+ `GraphicsPath` to PDF path avoids embedding | Looks identical on a PC without the font | O K |
| AN-45 | Signature by drawing | Mouse, pen or touch in a dialog; clear and retry | none | P0 | `/Stamp` with vector path | PF path objects | Vector, not bitmap; no background box | O K |
| AN-46 | Signature from image | Pick an image; background removed | none | P0 | `/Stamp`, image with `SMask` | PF `SetBitmap` with alpha, or PS `XImage`. Background removal is ours (luminance threshold) | White paper becomes transparent; text under it is visible | O K S |
| AN-47 | Initials | Separate saved item, same three methods | none | P1 | As AN-44 to AN-46 | As above | Signature and initials stored and placed separately | K |
| AN-48 | Saved signature | Reused in later sessions; can be removed | none | P1 | Not in PDF | Store per user, encrypted with DPAPI (`ProtectedData`). Never log it or write it to the repo | Remove deletes the file; "do not save" leaves nothing on disk | K |
| AN-49 | Flatten marks | Marks become page content. Acrobat locks signed content on save | none | P1 | Form XObject drawn from page `Contents`; annotation removed | PS-raw: append `q cm /Fx Do Q` for chosen annotations. Avoid G6 | Marks not selectable after flatten; links still work; pixel diff under 1% | K S |

## 4. AcroForm filling

Common representation (12.7): `Catalog/AcroForm` with `Fields`, `DR`, `DA`, `NeedAppearances`. Each field has `FT`, `T`, `V`, `DV`, `Ff`; attributes inherit through `Parent`. One field may have several widgets. After changing `V`, regenerate every widget's `AP`; do not rely on `NeedAppearances`.

| ID | Feature | Behaviour | Shortcut | Priority | PDF representation | Library route/gap | Acceptance criterion | Source |
|---|---|---|---|---|---|---|---|---|
| AN-50 | Text field | Click and type; multiline, password, comb, max length, auto font size | Tab / Shift+Tab | P0 | `FT /Tx`; `Ff` bits 13 multiline, 14 password, 25 comb; `MaxLen`, `Q`, `DA` | PF: `FORM_OnLButtonDown/Up`, `FORM_OnChar`, `FORM_OnKeyDown`; draw with `FPDF_FFLDraw`. Not PDFsharp (G9). Test Cyrillic: the field font may lack glyphs | Value and look round-trip in a second viewer; `MaxLen` enforced | S K |
| AN-51 | Check box | Click or Space toggles | Space | P0 | `FT /Btn`; `V` and widget `AS` are *names* equal to an `AP/N` state; `/Off` when clear | PF mouse/key events. Do not assume the on-state is `/Yes` | `V` equals `AS`; unticking gives `/Off` | S K |
| AN-52 | Radio group | One choice per group; arrows move inside the group | Arrows, Space | P0 | `FT /Btn`, `Ff` bit 16; bit 15 NoToggleToOff; bit 26 RadiosInUnison. Parent `V`, each kid's `AS` | PF events. G9 for PDFsharp | Exactly one kid has `AS` not `/Off` | S K |
| AN-53 | Combo and list box | Drop-down, optional free text; list with multi-select | Arrows, Alt+Down | P0 | `FT /Ch`; bit 18 combo, 19 edit, 22 multiselect; `Opt` [export, display] pairs, `V`, `I`, `TI` | PF: events, `FORM_SetIndexSelected`, `FORM_IsIndexSelected` | `V` holds the *export* value; multi-select saves an array | S K |
| AN-54 | Push button, calculated fields | Runs action: reset, submit, URI, JavaScript | Space, Enter | P1 | `FT /Btn`, `Ff` bit 17; `A`, `AA`; `AcroForm/CO` calculation order | PF raises callbacks for URI and named actions. No JavaScript (G11). Ask before any URI; block submit in v1 | Form with calculations shows a visible notice that totals are not updated | S K |
| AN-55 | Flatten form | Fields become page content. Acrobat has no single menu item; users print to PDF or use Preflight | none | P1 | Draw widget `AP/N` (the `AS` state) in page content; remove widgets and `AcroForm` | PS-raw per widget, same code as AN-49. `FPDFPage_Flatten` also deletes links and comments (G6), so only for "flatten everything" | No `/Widget` or `/AcroForm` left; links and comments intact | S K |
| AN-56 | Tab order | Tab visits fields in page order, across pages, skipping hidden and read-only | Tab / Shift+Tab | P0 | Page `Tabs` `/R`, `/C`, `/S`; otherwise `Annots` order | PF: `FORM_OnKeyDown(VK_TAB)`. Crossing pages is ours: `FORM_SetFocusedAnnot`. `Tabs` is not exposed publicly | Tab from the last field on page 1 focuses the first on page 2 and scrolls to it | D S K |
| AN-57 | Reset form | All fields return to defaults, after confirmation | none | P1 | `V` := `DV`, or remove `V`; check boxes to `DV` or `/Off`; rebuild `AP` | No public reset call in PDFium: loop over fields through form events, or PS-raw | Fields with `DV` show it; others are empty; one undo step restores all | O S K |
| AN-58 | Highlight fields | Tint fields; required fields outlined. View only | Shift+L in form editing | P0 | None; must not be saved. Required = `Ff` bit 2 | PF: `FPDF_SetFormFieldHighlightColor/Alpha`; required outline is our overlay | Toggle changes view at once; saved or printed file has no tint | O D S |
| AN-59 | Field flags and tooltip | Read-only fields reject input; tooltip on hover | none | P1 | `Ff` bit 1; `TU` | PF `GetFormFieldFlags`, `GetFormFieldAlternateName` | Read-only field keeps its value after typing | S K |
| AN-60 | Import / export form data | FDF, XFDF, XML, CSV | none | P2 | FDF (12.7.7) | Neither library; ours | Export, reset, import restores all values | O K |
| AN-61 | XFA forms | Acrobat fills them | none | P2 | `AcroForm/XFA` | Not in the standard PDFium build. Detect with `FPDF_GetFormType`; show notice. Static XFA usually has usable AcroForm fields | Dynamic XFA file shows a clear message, no crash | S K |
| AN-62 | Create and edit fields | Prepare Form: draw fields, auto-detect, align, distribute, match size, tab order | A; F; Shift+F | P2 | New `/Widget` merged with field; `AP`, `MK`, `DA`; `AcroForm/DR` fonts | PS-raw only (G1) | A created text field can be filled in Acrobat | O D S |
| AN-63 | Unicode input and IME | Any keyboard layout, paste, undo within a field | Ctrl+C/V/Z | P0 | As AN-50 | PF: `FORM_OnChar` takes one code; `FORM_ReplaceSelection` for paste; `FORM_Undo/Redo` | Cyrillic typed and pasted shows correctly after reopen | S |

## 5. Content editing

| ID | Feature | Behaviour | Shortcut | Priority | PDF representation | Library route/gap | Acceptance criterion | Source |
|---|---|---|---|---|---|---|---|---|
| AN-65 | Add text | Click or drag, type; font, size, bold/italic, colour, alignment | none | P0 | Page `Contents` text operators; font in `Resources`, subset embedded with `ToUnicode` | PS `XGraphics.FromPdfPage(page, Append)` + `XTextFormatter`; or PF `LoadFont` (CID) + `SetText`, `InsertObject`, `GenerateContent` | Text is searchable and copies correctly incl. Cyrillic; font embedded | O S |
| AN-66 | Add image | Pick file, place, resize; ratio kept | none | P0 | Image XObject, `cm ... Do`, `SMask` for alpha | PS `DrawImage`, or PF `NewImageObj` + `SetMatrix` | JPEG embedded without re-encoding; upright on rotated pages | O S |
| AN-67 | Edit existing text | Acrobat groups glyphs into boxes and re-wraps the paragraph. See 5.1 | T (older tool list) | P1, limited | Text objects in `Contents` | PF: `FPDFText_SetText`, `SetCharcodes`, `SetPositions`, `GenerateContent`. No paragraph model in either library | Replacing one word on one line changes only that line; missing glyph gives a font prompt, not blanks | O D S K |
| AN-68 | Move, resize, delete object | Select text or image; handles; delete | Del | P1 | `cm` / `Tm` changes, or operators removed | PF: `FPDFPageObj_GetRotatedBounds`, `SetMatrix`, `FPDFPage_RemoveObject`, `GenerateContent` | Other objects unchanged (pixel diff outside the area under 0.1%) | O S |
| AN-69 | Edit image | Replace, flip, rotate, crop; edit in external app | none | P2 | Replace XObject; crop = clip path | PF `SetBitmap`, `SetMatrix`; crop through clip path | Replaced image keeps position and size | O S |
| AN-70 | Links | Draw rectangle; target page, file or URL. Edit and delete | L | P0 | `/Link`, `Border [0 0 0]` or `BS`, `H`, `Dest [page /XYZ x y z]` or `A` `/URI`, `/GoTo`, `/GoToR` | PS `AddWebLink`, `AddDocumentLink` (page number is 1-based). PF `SetURI` for URI only. No `AP` needed | Web and page links both work in a second viewer; URL shown before opening | O D S |
| AN-71 | Header and footer | Left/centre/right text, page number, date, margins, page range; update or remove later | none | P1 | Text in `Contents`, wrapped as `/Artifact <</Type /Pagination /Subtype /Header>> BDC ... EMC` | PS `Append` draws it; markers PS-raw. Add our own private tag so it can be removed. Acrobat's private data is undocumented | "Page n of m" correct on every page; Remove restores the original look | O K S |
| AN-72 | Watermark | Text or image, rotation, opacity, scale, in front or behind, page range | none | P1 | Form XObject shared by pages, `ExtGState` `ca`; optional `OCG` for screen/print; `/Artifact` marker | PS: `Prepend` or `Append`, `XColor` alpha, `DrawImage(XForm)` | 100-page file grows by one XObject, not 100; removable | O K S |
| AN-73 | Background | Colour or image behind content | none | P2 | Fill or XObject at start of `Contents` | PS `Prepend`. Pages that paint their own white will hide it | Colour covers the full CropBox; text on top | O K S |
| AN-74 | Bates numbering | Sequential ID across files | none | P2 | As AN-71 | As AN-71 | Numbers continue across two files | O |

### 5.1 What editing existing text entails

PDF stores positioned glyph codes, not paragraphs. An editor must handle:

1. **Fonts.** Embedded fonts are usually subsets. A new letter may have no glyph, so the edited run needs a substitute font. Check before writing; ask the user or fall back visibly.
2. **Encoding.** Character codes may have no usable `ToUnicode`. Then the text cannot be edited safely: refuse with a message.
3. **Layout.** One line may be many text objects with kerning. `FPDFText_SetText` replaces the whole object and loses per-glyph spacing. Reflow needs our own line and paragraph detection.
4. **Rewriting.** `FPDFPage_GenerateContent` regenerates changed page content. Check that shadings, forms, clips and marked content survive on the test corpus. Text inside a form XObject may be shared across pages.
5. **Scans.** There is no text to edit without OCR.

**Scope for v1:** edit or delete a single text object or line, no reflow, original font only if it has all glyphs. Covering text with a white box is not editing and is **not redaction**: the original stays extractable. Do not present it as either.

## 6. Digital signatures (certificates)

| ID | Feature | Behaviour | Shortcut | Priority | PDF representation | Library route/gap | Acceptance criterion | Source |
|---|---|---|---|---|---|---|---|---|
| AN-75 | List and view signatures | Panel: signer, time, reason, location, covers whole file or not | none | P1 | `FT /Sig`; `V` dict with `Filter`, `SubFilter`, `ByteRange`, `Contents`, `M`, `Reason`, `Location` (12.8) | PF: `FPDF_GetSignatureCount`, `FPDFSignatureObj_*`. Signer comes from the CMS certificate, not from `/Name` | Signed sample lists the right signer and time | O S |
| AN-76 | Validate integrity | Valid, altered, or changed after signing | none | P1 | Digest over `ByteRange`; CMS in `Contents`. `adbe.pkcs7.detached`, `ETSI.CAdES.detached`; legacy `adbe.pkcs7.sha1` | NET `SignedCms(content, detached).CheckSignature(true)` (G10). Trim zero padding by DER length. Verify that `ByteRange` starts at 0, its gap is exactly `Contents`, and whether it reaches end of file | Flipping one signed byte gives "altered"; appended revision gives "signed revision intact, later changes" | S K |
| AN-77 | Validate trust | Identity trusted or unknown | none | P2 | Certificate chain; revocation; `DSS`, timestamps | NET `X509Chain` with the Windows store. Differs from Adobe's AATL/EUTL lists, so results can differ. Revocation needs network: ask first | Self-signed gives "integrity OK, identity not verified", never a plain green tick | K |
| AN-78 | Create signature | Choose a certificate, draw a box, reason, save as new file | none | P2 | `/Sig` field + widget with `AP`; `AcroForm/SigFlags` 3; padded `Contents` | PS: `DigitalSignatureHandler.ForDocument` + `PdfSharpDefaultSigner` (`PdfSharp.Cryptography.dll`, already inside the PDFsharp NuGet package), SHA-256. Limits below | Acrobat shows the document as unmodified since signing | O S D |
| AN-79 | Protect existing signatures | Warn before an edit that would invalidate them; offer Save As | none | P0 | `SigFlags` bit 2 AppendOnly; `DocMDP` permission `P` 1, 2, 3 | Detect with `FPDF_GetSignatureCount`, `GetDocMDPPermission`. PDFsharp save always breaks them (G8). PF incremental save may keep them valid; test it | Saving a signed file never silently breaks a signature | S K |
| AN-80 | Certify, timestamp, validate all | Certify with permitted changes; document timestamp | none | P2 | `Reference` with `TransformMethod /DocMDP`, `Perms`; `/DocTimeStamp`, `ETSI.RFC3161` | No support in 6.2.4. Out of v1 | Not offered in the UI | O S K |

**Limits of signature creation with PDFsharp 6.2.4 (S):**
- Field name is hard-coded to `Signature1`, and signing rewrites the file. Adding a second signature therefore collides and breaks the first. Allow it only on documents without signatures.
- The signature widget gets no `F` flag (the code puts 132 in `Ff` instead), so a visible signature may not print. Test, and set `F` 132 raw if needed.
- Timestamp server URI throws on .NET Framework. Signing time is only the PC clock.
- `SubFilter` is fixed to `adbe.pkcs7.detached` (not PAdES).
- The interaction of encryption and signing is marked as an open question in PDFsharp's own source. Block signing of encrypted files until tested.

## 7. Suggested build order

1. Annotation model, PS-raw writer with `AP` builder, undo stack: AN-31 to AN-35. Everything else depends on it.
2. P0 tools: AN-01 to AN-03, 06 to 09, 11, 13 to 16, 25.
3. P0 forms through PDFium: AN-50 to AN-53, 56, 58, 63.
4. P0 Fill & Sign: AN-40, 41, 44 to 46. P0 content: AN-65, 66, 70. Signature protection: AN-79.
5. P1 items, then P2.

**Interoperability check for every write feature:** save, reopen in our app, open in at least two unrelated viewers (for example Acrobat and a pdf.js browser), compare appearance, then run a structural checker such as `qpdf --check`.

## 8. Not verified

- Acrobat was not launched. Behaviour marked K, including defaults, drag modifiers, eraser details and Fill & Sign locking on save, needs a UI check.
- `helpx.adobe.com` refused automated reading. Shortcuts come from a third-party copy of Adobe's table; sort and filter fields come from search extracts. Status labels come from a third-party page and prior knowledge.
- No library code was run. S rows come from reading source, so rendering quality, incremental save on signed files and `GenerateContent` fidelity still need prototypes.
- ISO clause numbers and flag bits are from memory, not checked against the standard's text.

## 9. Sources

- PDFium public headers and source, branch `chromium/8244`: https://pdfium.googlesource.com/pdfium/
- PDFsharp source, tag `v6.2.4`: https://github.com/empira/PDFsharp
- PDFsharp signatures: https://docs.pdfsharp.net/PDFsharp/Topics/PDF-Features/Signatures.html
- Shortcut table (copy of Adobe's list): https://www.wssb.wa.gov/sites/default/files/2021-11/Adobe%20PDF%20%20Keyboard%20Shortcuts.docx
- Comments help (search extract only): https://helpx.adobe.com/acrobat/current/comments.html
