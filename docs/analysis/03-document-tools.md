# 03 – Document manipulation

Reference: Adobe Acrobat DC 21.7.20099 (Windows, 32-bit). This is a behaviour spec for an original implementation. Do not copy Adobe wording, patterns, icons or files.

**Source column**
- `test`: run on this machine. PDFsharp 6.2.4 (netstandard2.0 build) in a net48 process; PDFium 159.0.8149.0 through its public C API. Test files were small and synthetic, plus the PDFs shipped with Acrobat.
- `header`: stated in PDFium's public headers (main branch).
- `obs-static`: a component or setting name exists in the Acrobat installation. Behaviour was not watched.
- `help`: Adobe or PDFsharp public documentation, read directly or as a search excerpt. Adobe help pages refused direct fetching, so those come from excerpts and may describe a newer Acrobat.
- `known`: general knowledge, not checked here. Exact Acrobat defaults marked `known` need a look in the live program if parity matters.

**Priority**: P0 must, P1 should, P2 nice.

## 1. Engine facts that decide the design

| # | Fact | Consequence | Source |
|---|---|---|---|
| E1 | PDFium `FPDF_SaveAsCopy(FPDF_INCREMENTAL)` keeps the original bytes as an exact prefix and appends. | Only route for signed files. It appended unchanged objects too (34 KB file became 66 KB after one rotation), so do not use it as the normal save. | test |
| E2 | PDFium full save (`FPDF_NO_INCREMENTAL`) drops unreferenced objects: the old content stream was gone after removing the text object, and a deleted page's content was gone. | Use for normal save, redaction and page deletion. | test |
| E3 | PDFium incremental save after redaction still contains the original content stream. | **Never save redaction, sanitise or crop-removal incrementally.** | test |
| E4 | PDFium keeps existing encryption on full save (RC4-128, AES-128, AES-256) and strips it with `FPDF_REMOVE_SECURITY`. No API adds encryption or changes passwords. | Adding or changing protection goes through PDFsharp. | test, header |
| E5 | `FPDF_REMOVE_SECURITY` works with only the *user* password. PDFsharp `Import` mode also opens with the user password. | Libraries do not enforce permissions; **our code must**. | test |
| E6 | PDFium reads the Info dictionary but cannot write it. It also has no API to write bookmarks, page labels, named destinations, XMP or viewer preferences (it can only copy the last from another document). It can set `/Lang`. | PDFsharp object model for all of these. | header |
| E7 | PDFsharp opened, saved and reopened all 60 valid PDFs shipped with Acrobat, v1.2 to 2.0, 11 of them with object and xref streams. | Good for well-formed modern files. This checks page count only, not visual equality. | test |
| E8 | PDFsharp failed on every damaged file tried (shifted offsets, missing trailer). PDFium opened files with a bad or missing xref; both failed when the trailer and catalog were cut off. | PDFium is the opener. PDFsharp is only a second stage. | test |
| E9 | After PDFium repaired a file and saved it, the trailer still pointed at an `/Info` object that was not written, and PDFsharp threw `ArgumentNullException` in `PdfTrailer.Finish`. | After repair, remove or fix the dangling `/Info` entry before handing over to PDFsharp. | test |
| E10 | PDFsharp always rewrites the whole file (one `%%EOF`) and its output had no object streams. | It breaks signatures and may enlarge files. | test |
| E11 | PDFsharp `Modify` needs the owner password; with the user password it throws `PdfReaderException`. | Decrypt in memory with PDFium first, after our own permission check, or ask for the owner password. | test |
| E12 | PDFsharp `Pages.RemoveAt` left the deleted page and its text in the file while a bookmark still pointed to it. | Delete pages with PDFium, or remove references first. | test |
| E13 | PDFsharp throws when a page is inserted twice from the same document. Importing it from a second `Import` instance works. | Duplicate pages via PDFium or a second instance. | test |
| E14 | Page import (both libraries) keeps link annotations but loses bookmarks and attachments. Page labels, named destinations and `/AcroForm` are also not merged (`known`). | Combine and extract need our own merge step. | test, known |
| E15 | PDFsharp core build has no fonts: `new XFont("Arial")` throws until `GlobalFontSettings.FontResolver` is set. | Ship a resolver that reads `C:\Windows\Fonts`. | test |
| E16 | `Windows.Media.Ocr` works from an unpackaged 64-bit .NET Framework process, although Microsoft documents package identity as required. Maximum image side is 10000 px. | Usable, but outside documented support: detect failure and disable the command. | test, help |

**Recommended save pipeline**
1. PDFium holds the live document. Page, annotation and content edits go through it.
2. Full save to memory with PDFium.
3. Only if Info/XMP, bookmarks, labels, named destinations or encryption changed: PDFsharp opens that buffer, applies them, saves.
4. Reopen the result with PDFium and compare page count and page sizes. Write to a temp file in the target folder, then `File.Replace`. On any failure keep the original and report.

If the input is encrypted, step 2 uses `FPDF_REMOVE_SECURITY` in memory only, and step 3 must re-apply protection. PDFium gives no passwords or original key settings back, so the app must keep the password entered at open; if the owner password is unknown, block step 3 edits.

## 2. Page range syntax (used by every dialog)

Our parser, not PDFium's. PDFium accepts `1,3,5-7` and `1, 3`, but rejects `2-`, `-2`, `3-1`, `1,,2` and out-of-range pages, and treats an empty string as *all pages* (`test`).

| Input (10 pages) | Result |
|---|---|
| `1,3,5-7` | 1,3,5,6,7 |
| `8-` | 8,9,10 |
| `-3` | 1,2,3 |
| `7-5` | 7,6,5 for print and extract; set 5,6,7 for delete, rotate, crop |
| `2,2` | 2,2 for print and extract; 2 otherwise |
| `9-15`, `0`, `a`, `1,,2`, empty | Error beside the field, OK disabled |

Numbers are physical pages. If the document has labels, an exact label match is tried first (`iv`), then the physical number; the resolved physical range is shown. Odd/even filters by physical page number **after** expansion: `2,7-10` + even gives 2, 8, 10 (`help`).

## 3. Organise pages

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-01 | Thumbnail grid | Resizable thumbnails, Ctrl/Shift multi-select, context menu. All edits undoable until save. | P0 | – | PDFium render; app UI | 1000-page file: grid scrolls while thumbnails load; Ctrl+A selects 1000. | known |
| DOC-02 | Insert blank page | Before/after selected page. Size defaults to the neighbouring page. | P0 | New `/Page` | `FPDFPage_New` | Insert after p2 of 5: 6 pages, p3 empty and the displayed size of p2. | known |
| DOC-03 | Insert from file | File(s), location before/after first/last/page N, page range. Images accepted (DOC-20). | P0 | Copied page objects and resources | `FPDF_ImportPagesByIndex`; gaps E14 | Insert p2-3 of B after p1 of A: order A1,B2,B3,A2…; text extraction matches. | known; test (import) |
| DOC-04 | Delete | Selection, range, odd/even. Confirm. Cannot delete all pages. Bookmarks and links to deleted pages lose their target. | P0 | Page removed from `/Pages`; clean dangling dests | `FPDFPage_Delete` + full save (E2). PDFium leaves bookmarks behind; prune with PDFsharp. | Delete p3: count −1; unique text of p3 absent from every decompressed stream; no bookmark targets a missing page. | test, known |
| DOC-05 | Extract | Range. Options: delete after extracting (off), each page as its own file (off). Result is a new unsaved document or files `name_page N.pdf`. | P0 | New document | New doc + `FPDF_ImportPagesByIndex` | Extract `2,4` of 5: 2-page file; source unchanged. With delete on, source has 3 pages. | help |
| DOC-06 | Replace pages | Pages X–Y replaced by the same number from another file. Only page content is replaced; existing links, comments and fields on the page stay. | P1 | Swap `/Contents`, `/Resources`, boxes; keep `/Annots` | PDFsharp dictionary swap, or import page and move annotations. PDFium has no direct call. | Replace p2 that has a link: new text shown, link still works. | known |
| DOC-07 | Reorder by drag | Drag selection with insertion marker; Ctrl+drag copies; drag between two open documents copies. | P0 | `/Kids` order | `FPDF_MovePages` | Move p3 to front of 3: order 3,1,2; bookmarks still open the same content. | test, known |
| DOC-08 | Rotate | 90° left/right, 180°. All, selection, range; odd/even; portrait/landscape only. | P0 | `/Rotate` (0/90/180/270, inheritable) | `FPDFPage_SetRotation` | Rotate p1 right twice: `/Rotate` = 180; text unchanged. | test, known |
| DOC-09 | Duplicate | Copy inserted after the original. | P1 | New page sharing resources | `FPDF_ImportPagesByIndex` from the same bytes (E13) | Duplicate p1 of 3: 4 pages; annotating the copy leaves p1 unchanged. | test |
| DOC-10 | Crop | Drag rectangle or margins; Crop/Trim/Bleed/Art box; units; page range; odd/even; remove white margins; reset to MediaBox. **Cropping hides, it does not remove**: say so in the dialog. | P0 (crop box) P2 (other boxes) | `/CropBox` inside `/MediaBox` | `FPDFPage_SetCropBox`. White margins: render and scan for non-white pixels. | Crop 72 pt all sides on Letter: displayed 468×648; reset restores 612×792. Works on a page with `/Rotate 90` and MediaBox origin ≠ 0. | known, header |
| DOC-11 | Split | By pages per file, maximum size (MB), or top-level bookmarks. Options: output folder, name label before/after, separator, overwrite policy. | P1 | Several new documents | PDFium import per part. Size: grow part, save to memory, back off when over. Shared fonts mean size is only known after saving. | 10 pages by 3: 3,3,3,1. Size limit: every part ≤ limit unless it is a single page, which is reported. Bookmarks at p1,4,8: 1-3, 4-7, 8-10. Pages before the first bookmark get their own part. | help, known |
| DOC-12 | Page labels | Range; new section with style (none, 1, i, I, a, A), prefix, start; or continue previous section. | P1 | Catalog `/PageLabels` number tree: `/S /D,/r,/R,/a,/A`, `/P`, `/St` | Read `FPDF_GetPageLabel`; write catalog with PDFsharp. Shift entries when pages move. | Pages 1-4 roman, 5+ decimal from 1: labels i,ii,iii,iv,1,2. Delete p1: labels i,ii,iii,1,2. | help, header |

## 4. Combine, create, export

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-13 | Combine files | Add files/folder/open files, reorder, per-file page range, remove. Options: bookmark per file (on), continue on error, size small/default/large. | P0 | Merged page tree; per-file outline item with source outline nested; merged names, labels, fields, attachments | PDFium import + own merge (E14). P0: pages, file bookmarks. P1: nested outlines, fields. | A(2)+B(3): 5 pages, bookmarks A→1, B→3. | help, obs-static |
| DOC-14 | Combine: field name clash | Two files with field `Name` must stay independent. | P1 | Rename parent field per file | PDFsharp object model; own code | Fill `Name` from A: B's field stays empty. | known |
| DOC-15 | Combine: problem inputs | Password file prompts, with skip. Files that forbid copying/assembly need the owner password. Signed inputs: warn that signatures will not survive. Damaged: skip and list. | P0 | – | App logic (E5) | A + damaged + B with continue on: A+B pages, report names the damaged file. | help, known |
| DOC-16 | Export images | PNG, JPEG, TIFF. DPI (default 150), colour/grey, JPEG quality, range, annotations on/off. | P0 | – | `FPDF_RenderPageBitmap` + System.Drawing; tile very large pages | Letter at 150 dpi: 1275×1650 px. 3 pages: 3 files. | known |
| DOC-17 | Extract embedded images | Save image objects at native resolution. | P2 | Image XObjects | `FPDFImageObj_GetImageDataRaw` for pure DCT, otherwise `GetRenderedBitmap`/`GetBitmap` | A JPEG inserted unchanged extracts with identical bytes. | header |
| DOC-18 | Export text | UTF-8 `.txt`, reading order as extracted, page break option. | P0 | – | `FPDFText_*` | Cyrillic and Latin corpus file round-trips; scan-only file reports "no text". | known |
| DOC-19 | Export Word | Acrobat reconstructs layout, tables and images, plus Excel/PowerPoint/HTML/RTF. Ours: paragraphs, bold/italic, size, images, page breaks. No layout fidelity promised. | P2 | – | **Gap.** Own heuristic converter writing OOXML with `System.IO.Packaging` | Two-paragraph page: `.docx` opens in Word, two paragraphs in order. | obs-static (converter plug-in) |
| DOC-20 | Create PDF from images | JPG, PNG, BMP, GIF, multi-frame TIFF. Page size: fit image (default), A4, Letter; margins; one page per frame. Respect EXIF rotation. | P0 | Page + image XObject; JPEG stays `/DCTDecode` | `FPDFImageObj_LoadJpegFileInline` / `SetBitmap` | 1500×1000 px at 300 dpi: page 360×240 pt. 3-frame TIFF: 3 pages. JPEG not recompressed. | known, header |
| DOC-21 | Create PDF from text | `.txt` with font, size, margins, wrapping, encoding detection. | P2 | Text pages, embedded font subset | PDFsharp + resolver (E15) | Long UTF-8 text paginates; extracted text equals input ignoring wraps. | known |
| DOC-22 | Create PDF from Office/web/XPS | Acrobat converts through its components. Ours: Office automation if Office is installed; otherwise point to "Microsoft Print to PDF". | P2 | – | **Gap**: no library. COM late binding only | Without Office: clear message, no crash. | obs-static |
| DOC-23 | Batch actions | Saved sequence of commands over many files. | P2 | – | App logic | – | obs-static (action files) |

## 5. Print

Two parts: a pure layout planner (page list + sheet → placements) that is unit tested, and a thin printer layer.

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-24 | Print dialog | Printer, properties, copies, collate, preview with sheet count, remembered printer. | P0 | Viewer preferences `/NumCopies` etc. may preset | `PrintDocument`; `FPDF_RenderPage(HDC)` for vector/EMF, bitmap fallback ("print as image" + DPI) | Print 3 pages to "Microsoft Print to PDF": 3 pages. Text selectable in vector mode if the driver allows; record actual result. | header, known |
| DOC-25 | Range | All (default), current page, selected pages, range (section 2); odd/even; reverse; current view (P2). | P0 | – | Planner | `2,7-10` + even: 2,8,10; reversed: 10,8,2. | help |
| DOC-26 | Scaling | Fit, Actual size, Shrink oversized (never enlarges), Custom %. Auto-rotate and centre. Paper by PDF page size. | P0 | `/ViewerPreferences /PrintScaling` | Planner; use hard margins from the device | A4 on Letter: Shrink scales <100 %; A5 on Letter: Shrink stays 100 %. Actual size: 100 mm line prints 100 mm ±1 %. | help, known |
| DOC-27 | Multiple per sheet | 2,4,6,9,16 or custom grid (Acrobat up to 99 per sheet); order horizontal, vertical and reversed; border; auto-rotate. | P1 | – | Planner. `FPDF_ImportNPagesToOne` exists but has no order or border control | 5 pages, 4-up: 2 sheets, second has 1 page top left. | help |
| DOC-28 | Booklet | Both sides / front only / back only; binding left/right; sheet range. Pad to a multiple of 4. | P1 | – | Planner | 8 pages, left binding: 8‑1, 2‑7, 6‑3, 4‑5. 6 pages: 2 sheets, 2 blanks. | help |
| DOC-29 | Poster | Tile scale %, overlap, cut marks, labels, only large pages. | P2 | – | Planner | A3 at 100 % on A4: ≥2 tiles covering the page with the set overlap. | help |
| DOC-30 | Duplex | Off, flip long edge, flip short edge. Hidden if unsupported. | P0 | `/ViewerPreferences /Duplex` | `PrinterSettings.Duplex` | Option matches `CanDuplex`; the setting reaches the driver. | known |
| DOC-31 | Comments and forms | Document; document and markups (default); document and stamps; form fields only. Honour annotation Print, Hidden and NoView flags. | P0 (on/off) P2 (rest) | Annotation `/F` bits | `FPDF_ANNOT` + `FPDF_FFLDraw`; subsets need temporary hide flags | Highlight absent with markups off, present with on. A non-print annotation never prints. | help, known |
| DOC-32 | Greyscale; comment summary | Greyscale toggle (P1); separate page listing comments (P2). | P1/P2 | – | `FPDF_GRAYSCALE`; own report | Greyscale output has R=G=B. | help, header |
| DOC-33 | Print permission | Printing disabled without permission bit 3. Without bit 12, print degraded as image ≤150 dpi. | P0 | `/Encrypt /P` | `FPDF_GetDocPermissions` | Print-forbidden file opened with user password: command disabled with reason; with owner password: enabled. | known, test (bits read) |

## 6. Save, size, repair

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-34 | Save | Atomic replace. Acrobat normally appends on Save and rewrites on Save As; ours rewrites by default (smaller, removes deleted data). | P0 | New body + xref | Pipeline in section 1 | Kill the process while saving: original or complete new file, never a partial one. Read-only target: offers Save As. | known, test |
| DOC-35 | Save signed file | Allowed changes are appended. Structural edits: warn that signatures become invalid; suggest saving a copy. | P0 | Appended revision; `/ByteRange` bytes untouched; `/DocMDP`, `/FieldMDP` limit changes | `FPDF_INCREMENTAL` (E1). `FPDF_GetSignatureCount`, `FPDFSignatureObj_GetDocMDPPermission` | Add a comment and save: original bytes are an exact prefix; digest over `/ByteRange` still valid. | test (prefix), known |
| DOC-36 | Save As / copy / autosave | Choose path and name. Copy leaves the active file alone. Recovery copy every few minutes in app data, removed on clean close. | P0 | – | App | Save As then edit: only the new path changes. Crash: recovery offered. | known |
| DOC-37 | Reduce file size | Preset: images above threshold downsampled to 150 dpi, JPEG 75. Shows before/after; keeps original if not smaller. | P1 | Re-encoded images, dropped unused objects | `FPDFImageObj_SetBitmap`; full save. Skip masks, 1-bit, JBIG2, soft-masked and CMYK images unless handled. | 600 dpi scan file shrinks >50 %; text and page sizes unchanged. | known |
| DOC-38 | Optimiser (advanced) | Per colour/grey/mono: downsample target, threshold, method, compression, quality. Font subsetting; flatten transparency; discard thumbnails, private data, bookmarks, comments, scripts, structure; clean up; linearise. | P2 | Object streams, `/FlateDecode`, `/Linearized` | **Gaps**: no re-subsetting of existing fonts, transparency flattening, JBIG2/JPX encoding, object-stream writing or linearisation in either library | Chosen discard items absent after save. | obs-static (optimiser preset) |
| DOC-39 | Damaged files | Open what can be read, tell the user, force Save As. Unrecoverable: clear error. | P0 | Rebuilt xref | PDFium rebuild; `FPDF_DocumentHasValidCrossReferenceTable` = 0 is the signal; E8, E9 | Bad `startxref`: opens 3 of 3 pages with notice; saved copy has a valid xref and opens in PDFium **and** PDFsharp. | test |

## 7. Protection

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-40 | Open encrypted | Prompt, retry, cancel. User or owner password. | P0 | `/Encrypt` V1,2,4,5; R2–R6 | PDFium. PDFsharp docs also claim R5 | Corpus RC4-128, AES-128, AES-256 (R6) open with either password; wrong password gives an error, not a crash. | test (user pw V4/V5, owner V2), help |
| DOC-41 | Set passwords | Open password and/or permissions password, typed twice, strength hint. They must differ. Applied on save. AES-256 default, AES-128 for old readers. Do not offer RC4. | P0 | AES-256: `/V 5 /R 6 /CFM /AESV3`; AES-128: `/V 4 /R 4 /AESV2` | PDFsharp `SecurityHandler.SetEncryptionToV5()` / `SetEncryptionToV4UsingAES()` + `SecuritySettings`. Output header becomes `%PDF-2.0` with V5. PDFsharp's default is AES-128, so set it explicitly. | Protect with AES-256: PDFium needs the password, reports revision 6, text equal. | test |
| DOC-42 | Permissions | Printing: none / low resolution / high. Changes: none / page assembly / fill and sign / comment + fill / all but extraction. Copying on/off. Screen-reader access on/off. | P0 | `/P` bits: 3 print, 4 modify, 5 copy, 6 annotate, 9 fill, 10 accessibility, 11 assemble, 12 high-quality print | PDFsharp `Permit*`; read `FPDF_GetDocUserPermissions` | Deny print: bit 3 clear on reopen; UI disables printing for the user password. Setting permissions without an owner password is refused. | help, known, test (print bit) |
| DOC-43 | Enforce permissions | Commands disabled with a reason; owner password unlocks. | P0 | – | Our code only (E5). Owner unlock = `FPDF_GetDocPermissions` differs from user permissions; do not test for exactly `0xffffffff`, RC4-128 returned `0xfffffffc` | Copy-forbidden file: copy, text export, image export and combine are blocked. | test |
| DOC-44 | Encryption scope | All content; all except metadata; attachments only. | P2 | `/EncryptMetadata false`; `/EFF` crypt filter | PDFsharp can exclude metadata (docs, AES-128). Attachments only: **gap** | Metadata readable without password in that mode. | obs-static, help |
| DOC-45 | Remove security | Requires the owner password when permissions are restricted. Confirm. | P0 | `/Encrypt` removed | `FPDF_REMOVE_SECURITY` or PDFsharp `SetEncryptionToNoneAndResetPasswords()` | Saved file has no `/Encrypt`, opens without password. Refused with user password only. | test |
| DOC-46 | Certificate encryption, policy servers | Not planned. Show "unsupported protection". | P2 | `/Filter /Adobe.PubSec` | **Gap** in both | Such a file gives the message, no password prompt. | known |

## 8. Redaction and sanitising

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-47 | Mark for redaction | Mark text, area, whole pages, page range, search results. Marks are editable and remove nothing yet. Fill colour (black), overlay text, repeat mark on pages. | P0 | `/Subtype /Redact` with `/QuadPoints`, `/IC`, `/OverlayText`, `/Repeat` | PDFium cannot create Redact annotations: keep marks in app state; write through PDFsharp if they must persist (P1) | Unapplied marks: text still extractable and the app warns on save. | known, header |
| DOC-48 | Apply redaction | See algorithm below. Irreversible warning. Saves to a new file by default, full rewrite, undo history cleared. | P0 | Content streams rewritten, box painted after removal | PDFium object editing + full save. **Hardest feature; significant own code.** | See checks below. | test (one whole text object), known |
| DOC-49 | Search and redact | Words, list, or our own patterns (e-mail, phone, card with Luhn check, date). Review with check boxes. Whole word or part. | P1 | – | Text search + DOC-48. Write our own patterns | Corpus with 5 e-mails: 5 found, none left after applying. | obs-static |
| DOC-50 | Remove hidden information | List found items with check boxes: metadata, attachments, bookmarks, comments, form fields, hidden text, hidden layers, deleted/cropped content, links/actions/scripts, search index, overlapping objects. | P1 | Info, `/Metadata`, `/Names`, `/Outlines`, `/Annots`, `/AcroForm`, `/OCProperties`, `/OpenAction`, `/AA`, `/PieceInfo`, `/Thumb`, `/StructTreeRoot` alt text | PDFsharp for dictionaries; PDFium for page objects | After removing all: keys absent, seeded marker strings absent from all streams. | obs-static |
| DOC-51 | Sanitise in one step | Removes everything in DOC-50. Fields and visible comments are flattened or removed; user is told. | P1 | As above | Flatten: `FPDFPage_Flatten`. If hidden layers or cropped content cannot be cleaned, offer page rasterising | Visible page renders the same within tolerance; markers gone. | help, known |

**Apply algorithm**
1. Convert each mark to page user space, allowing for `/Rotate`, crop origin and object matrices. Include form XObjects recursively.
2. **Text**: any glyph whose box intersects a mark is removed. Split the text object; keep remaining glyphs with their original codes and positions. PDFium has experimental `FPDFText_SetCharcodes` and `FPDFText_SetPositions`, but no split call. Never re-type with another font silently.
3. **Images**: decode, paint covered pixels, re-encode, `FPDFImageObj_SetBitmap`; do the same for the soft mask. Fully covered: remove. Copy images and forms shared with other pages before editing.
4. **Paths**: fully covered: remove. Partly covered paths and shadings need clipping of the real geometry.
5. **Annotations and fields** touching the mark: remove, including `/V`, `/Contents`, `/AP`, popups.
6. Strip copies: `/ActualText`, `/Alt`, `/E`, structure text, matching bookmark titles, page thumbnail, `/PieceInfo`, XMP and Info. Attachments: warn.
7. Paint the box and overlay text. Full save (E2, E3), then **verify**: re-extract text in every marked area. Any hit aborts and deletes the output.
8. **Fallback** when an area cannot be edited exactly (inline/Type3 content, partial paths, unknown filters): replace the page by a 300 dpi image and tell the user the page text is gone.

**Release checks for DOC-48** (all required)
- Marker absent from extracted text **and** from every decompressed stream and string of the output. Search both literal and font-encoded codes: subset fonts store glyph IDs, so a plain text search of the bytes can pass falsely.
- One word redacted in the middle of a line: neighbours keep position within 0.1 pt.
- Image: extract the XObject; covered pixels are uniform.
- Same tests on rotated pages, non-zero MediaBox origin, text in a form XObject, text split over several objects, OCR layer under a scan, field value, comment.
- Output has one `%%EOF` and no earlier revision.

## 9. Properties, bookmarks, attachments, links

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-52 | Properties | Editable title, author, subject, keywords. Read-only: creator, producer, dates, version, size, page size, pages, tagged, fonts, security. | P0 | `/Info` **and** XMP `/Metadata`, kept equal | Read `FPDF_GetMetaText`. Write PDFsharp `Info`; the XMP it wrote carried the new title and not the old one. It regenerates XMP: check custom XMP and PDF/A tags are not lost. | Set Cyrillic title: Info and XMP equal after reopen. | test, header |
| DOC-53 | Initial view | Panel, layout, zoom, start page, window options, title bar shows title. | P2 | `/PageMode`, `/PageLayout`, `/OpenAction`, `/ViewerPreferences` | PDFsharp catalog | Set "bookmarks panel": `/PageMode /UseOutlines`. | obs-static |
| DOC-54 | Edit bookmarks | Add (Ctrl+B; selected text becomes the name), rename, delete with children, drag to nest and reorder, set destination to current view, bold/italic/colour, expand/collapse. | P0 | `/Outlines` tree: `/Title /Dest /A /F /C /Count`, `/First /Last /Next /Prev` | Read `FPDFBookmark_*`; write PDFsharp `Outlines` (rename tested). Keep actions we do not understand. | Nest B under A, rename in Cyrillic, save, reopen: same tree and targets. Cyclic outline does not hang. | test, known |
| DOC-55 | Attachments | List name, size, date, description; open, save, add, delete. Warn before opening; block executable types. | P0 | `/Names /EmbeddedFiles`; page-level `FileAttachment` annotations | `FPDFDoc_AddAttachment`, `FPDFAttachment_SetFile` (tested), `GetFile`, `FPDFDoc_DeleteAttachment`. Delete does not erase the data until unreferenced: verify after full save. | Add 1 MB file, reopen, save out: identical hash. Name `..\x.exe` is written only inside the chosen folder. | test, header |
| DOC-56 | Links | Draw rectangle; target page/view, web, file; visible or invisible border; edit, delete. Create from URLs in text; remove all. Ask before opening web links; block launch actions. | P1 | `/Subtype /Link` with `/Dest` or `/A` (`/URI`, `/GoTo`, `/GoToR`, `/Launch`) | URI: PDFium link annotation + `FPDFAnnot_SetURI` (7-bit ASCII, so percent-encode). Page destination: PDFsharp `AddDocumentLink` or dictionaries | Link to p3 follows after p3 is moved to p1. | header, known |

## 10. Page furniture

Items added by these tools must be recognisable later so that "update" and "remove" work. Wrap them in marked content with our own tag. Acrobat uses `/Artifact` with pagination type and private data; reading Acrobat's own settings back is P2.

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-57 | Header/footer | Six text boxes (left/centre/right × top/bottom), font, size, colour, margins, page number and date formats, start number, range, odd/even, shrink page to avoid overlap, saved presets, preview, update, remove. | P1 | Marked content appended to page | PDFium text objects + `FPDFPageObj_AddMark`; or PDFsharp `XGraphics` on a page. Handle rotation and crop offset | "Page {n} of {N}" on p2-5: right numbers, p1 untouched; upright on a `/Rotate 90` page. Remove: page render equals original. | known, help |
| DOC-58 | Bates numbering | Several files in order; prefix, suffix, digits 3–15 (default 6), start (default 1); continues across files; name option. | P2 | As DOC-57 | As DOC-57 + app counter | Files of 2 and 3 pages, prefix `AB`, start 1: AB000001–AB000005. | help |
| DOC-59 | Watermark | Text or image/PDF page; font, colour, rotation, opacity, scale to page or absolute; behind or on top; position offsets; range; show on screen / in print; update, remove. | P1 | Marked content or form XObject; `/ExtGState /ca`; optional content for screen/print | On top: append. Behind: `FPDFPage_InsertObjectAtIndex(0)`. Screen/print visibility needs optional content via PDFsharp | 45° text at 50 %: visible centre, page text unchanged. Behind an opaque scan it is hidden: preview shows this. Remove restores the render. | help, header |
| DOC-60 | Background | Colour or file, range, opacity. | P2 | As DOC-59, behind | As DOC-59 | Yellow background: white areas become yellow. | known |

## 11. OCR, compare, read aloud

| ID | Feature | Behaviour/options | Priority | PDF representation | Library route/gap | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|---|
| DOC-61 | OCR | Range, language, skip pages that already have text (default), deskew (P2). Output: original image + invisible text. Progress and cancel. Acrobat has 40+ language files and an editable-text mode; ours has only installed Windows languages. | P1 | Invisible text, render mode 3 (`3 Tr`), under or over the image | Render ~300 dpi, side ≤10000 px. `OcrEngine` from net48: reference `Microsoft.Windows.SDK.Contracts` or WinMD + `System.Runtime.WindowsRuntime`; `AvailableRecognizerLanguages`; words have pixel boxes. Write text with `FPDFTextObj_SetTextRenderMode`, scaled to the box, using an embedded font covering the script. | Scan reading "Invoice total 12345 due": the search finds "Invoice" and highlights within 3 pt; page render unchanged. Language missing: message says how to install it. | test (engine recognised that text), obs-static |
| DOC-62 | OCR limits | No confidence values, no table/layout data. One language per run. No handwriting promise. | P1 | – | Documented limitation; Tesseract would add size | UI makes no accuracy claim. | known |
| DOC-63 | Compare files | Old/new file, page ranges, text only, result side by side with linked scrolling, list of changes, summary counts. Acrobat also has document-type modes and filters for formatting, comments and background. | P2 | – | Own: page alignment, word diff (Myers) from PDFium text + boxes; optional pixel diff for scans | One word changed, one page inserted: 1 replacement + 1 inserted page, later pages not flagged. | help, obs-static |
| DOC-64 | Read aloud | Start/stop, this page, to end, pause; voice, speed, volume; highlight current word (ours). | P1 | Reading order: structure tree if tagged, otherwise text order | `System.Speech` (in .NET Framework). SAPI voices only; `FPDF_StructTree_*` for order | Pause/resume continues at the word; page advances. Language without a voice: message. Requires copy **or** accessibility permission. | obs-static, test (voices enumerate) |
| DOC-65 | Accessibility check and tagging | Set language and title; report tagged yes/no. Full checker and auto-tagging not planned. | P2 | `/Lang`, `/MarkInfo`, `/StructTreeRoot` | `FPDFCatalog_SetLanguage`; tagging **gap** | Set `en-GB`: catalog `/Lang` equals it. | header, obs-static |

## 12. Rules for every command

- Encrypted: check permission before the dialog opens. Keep protection on save unless the user removes it.
- Signed: any command other than comments, form filling and signing warns first.
- XFA forms: open read-only with a notice; editing through these libraries can lose the form (`known`).
- PDF/A input: after our edits, conformance is no longer assured. Say so once.
- Tagged input: page import and content edits can break the structure tree (`known`).
- Long jobs: progress, cancel, no partial output left behind.
- Limits: refuse `>2 GB` for in-memory steps with a clear message.

## 13. Corpus files needed

Encrypted (RC4-128, AES-128, AES-256, user only / owner only / both, print and copy denied); signed, with and without DocMDP; bad `startxref`, missing trailer, truncated; object + xref streams; labels; nested and cyclic outlines; fields with the same name in two files; attachments with unsafe names; rotated + non-zero MediaBox origin; redaction set from section 8; blank scan with known text; shared image across pages; layers.

## 14. Not verified

- Acrobat dialogs were not opened: defaults marked `known`, output file name patterns, and warning texts.
- PDFium save on signed, form-heavy, tagged or very large real files; PDFsharp visual fidelity after a round trip.
- Redaction was tested for one whole text object only, not for partial text, images, forms or paths.
- PDFsharp with files using only R5, attachment-only or certificate encryption.
- OCR quality on real scans and in 32-bit processes; behaviour on other Windows editions.
- No printer was used.

## 15. Public references

- PDFium headers: https://pdfium.googlesource.com/pdfium/+/refs/heads/main/public/
- PDFsharp encryption: https://docs.pdfsharp.net/PDFsharp/Topics/PDF-Features/Encryption.html and history: https://docs.pdfsharp.net/PDFsharp/History.html
- Windows OCR: https://learn.microsoft.com/uwp/api/windows.media.ocr
- Acrobat help: https://helpx.adobe.com/acrobat/using/ (organise pages, combine, print, passwords, redaction, headers/footers, watermarks, compare)
