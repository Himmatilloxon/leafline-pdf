# 04 – Performance baseline, budgets and robustness

Reference: Adobe Acrobat DC 21.007 (file version 21.7.20099), observed from outside only (timers and OS process counters).
Test files come from `tests/corpus/make_corpus.py`; expected facts are in the generated `manifest.json`.

## 1. Measured baseline

Machine: Intel i5-8365U (4 cores / 8 threads, 1.6 GHz), 16 GB RAM, NVMe SSD, Windows 11, Balanced power plan, on AC.
**This is faster than our low-spec target.** Three warm runs; median, with range in brackets.

| Metric | 5-page text PDF | 1000-page text PDF (1.4 MB) |
|---|---|---|
| First top-level window | 441 ms (372–462) | 381 ms (355–636) |
| Window ready (title shows the file, message loop answers) | **552 ms** (474–572) | **2295 ms** (2272–2884) |
| Main process CPU settled | 818 ms (738–1377) | 6492 ms (3688–10556) |
| Processes started | 6 (6–7) | 6 |
| Private memory, all processes | **150 MB** (146–172) | **229 MB** (227–230) |
| Working set, summed | 280 MB (267–282) | 349 MB (348–351) |
| Private working set | 95 MB (92–109) | 174 MB (173–176) |
| of which main process, private bytes | 37 MB (37–38) | 119 MB (119–120) |
| "Idle" CPU over 10 s, % of one core | 6.9 % (4.2–9.7) | 5.9 % (0.2–6.4) |
| CPU time used from launch to the end of sampling (about 45 s) | 7.2 s (7.1–11.1) | 10.4 s (9.8–12.0) |

Installed size: **1405 MB** in 4612 files, plus 366 MB in the shared Adobe folder under Common Files (which may also serve other Adobe products).

Readings:
- The window appears quickly. The cost is in what follows: five embedded-browser helper processes, 7–12 s of CPU time, and CPU use that has not stopped 30 s later.
- The main process grows by about 82 MB and startup by about 1.7 s when going from 5 to 1000 pages, so some of its work scales with page count. Ours should not.

### Method

- PowerShell launched `Acrobat.exe "<file>"` and polled every 25 ms. "Ready" is the first moment the main window title starts with the file name and `SendMessageTimeout(WM_NULL)` returns.
- "Settled" is the start of the first full second in which the main process used at most 16 ms CPU per 250 ms sample.
- Memory and idle CPU were read 30 s after settling, summed over every Adobe process that did not exist before launch. The resident tray and update services were already running and are excluded.
- Each run ended with a normal window close, and every main process exited on its own. No settings were changed.

### Caveats

- **"Ready" is not "first page painted".** The title can change before the page is drawn, so true time to first page is probably later. We did not measure paint.
- **Warm start only.** Nobody rebooted or flushed the file cache; a cold start will be slower. The resident tray helper may also help Acrobat start.
- Summed working set counts shared pages more than once. Compare private memory.
- Idle CPU varies widely between runs. It shows activity 30–45 s after opening, not after hours.
- An earlier three-run set overlapped with other work on the machine and is excluded. Its ready times were similar (485–869 ms and 2343–2560 ms in the runs we saw), but in one run the helper processes never started and the total was a single process with 32 MB private. The helpers are therefore not always present.
- Only text documents were measured. No scan, form or scrolling measurements were taken in Acrobat.

## 2. PDFium feasibility probe

A Python binding of PDFium (build 161.0.8216, x64) ran on the same machine against the corpus, three processes per file. Pages were rendered whole at 144 dpi (150 % zoom at 96 dpi).
This shows what the engine costs; it is **not** a measurement of our app.

| File | Open | Read all page sizes | Render, median / worst page | Extra private memory after sampling |
|---|---|---|---|---|
| simple_text | < 1 ms | < 1 ms | 6 / 21 ms | 8.5 MB |
| thousand_pages | 1.5 ms | 18–22 ms for 1000 | 6 / 10 ms | 10 MB |
| scan_images | < 1 ms | 1 ms | 46–51 / 214 ms | 22 MB |
| vector_heavy (60 000 curves) | < 1 ms | < 1 ms | **1040–1270 / 1283 ms** | 15 MB |
| unicode_text | < 1 ms | < 1 ms | 4 / 80 ms | **36 MB** (CJK fonts) |
| big_dimensions (scaled to max 4000 px) | < 1 ms | < 1 ms | 27 / 38 ms | 2 MB |

The probe rendered 20 evenly spaced pages for multi-page files. The x64 `pdfium.dll` in that build is 8.1 MB.

Findings that affect the design:
- `damaged_truncated.pdf` fails to load in PDFium ("data format error"), although MuPDF recovers all 5 pages. PDFium alone will not match a repairing reader here.
- `damaged_startxref.pdf` opens normally: PDFium rebuilds the xref.
- `damaged_page_tree_loop.pdf` **opens and reports 100000 pages**, then page access fails. Page count is untrusted input.

## 3. Budgets for our app

Low-spec target: 2 cores around 1.1–1.6 GHz, 4 GB RAM, SATA SSD or eMMC, integrated graphics, 1366×768.
"Reference" is the machine in section 1. Low-spec figures are targets set by judgement (roughly 2–3× the reference); confirm them on real hardware.

| Metric | Reference | Low-spec | Rationale |
|---|---|---|---|
| Warm start to first page painted, small file | ≤ 500 ms | ≤ 1.2 s | At or below Acrobat's 552 ms, against a stricter end point (paint, not title) |
| Cold start to first page painted | ≤ 1.5 s | ≤ 3 s | .NET JIT and disk dominate; use NGen or a small startup path |
| Same, 1000 pages | small file + 100 ms | + 250 ms | PDFium opens it and reads every size in about 25 ms; Acrobat adds about 1.7 s |
| Private memory, small file | ≤ 60 MB | ≤ 60 MB | Acrobat: 150 MB |
| Private memory, 1000 pages, after scrolling end to end | ≤ 150 MB | ≤ 120 MB | Acrobat: 229 MB before any scrolling; the cache cap is the main lever |
| Growth after 10 open/close cycles | ≤ 5 MB | ≤ 5 MB | Catches leaked native handles and GDI bitmaps |
| Render text page, 150 % | ≤ 30 ms | ≤ 80 ms | Probe: 6 ms median, plus copy and paint |
| Render scan page, 150 % | ≤ 250 ms | ≤ 600 ms | Probe: about 50 ms median, 214 ms for 300 dpi RGB |
| Cached page scroll, frame time | ≤ 16 ms | ≤ 33 ms | Painting only blits; never renders |
| Longest UI-thread block | ≤ 50 ms | ≤ 100 ms | Holds even for vector_heavy, whose render takes over 1 s |
| Idle CPU | **0** | **0** | No timers or polling when nothing changes. Test: ≤ 16 ms CPU over 10 s, 5 s after the last input |
| Processes | 1 | 1 | |
| Installed size | ≤ 25 MB | ≤ 25 MB | About 8 MB per PDFium architecture plus managed code; Acrobat is 1405 MB |

## 4. Rendering and caching recommendations

**Threading**
- PDFium is not thread safe, even across documents. Use one background render thread and one engine lock covering every native call.
- The UI thread should never wait on that lock during paint or scroll. Read page sizes, text boxes and links into managed snapshots.
- Serve requests in priority order: visible pages, one page ahead in the scroll direction, visible thumbnails, search. Drop requests that are no longer visible *before* they start.
- Use progressive rendering (`FPDF_RenderPageBitmap_Start` / `_Continue` with a pause callback) so a heavy page can be cancelled and the lock released. A plain render of vector_heavy holds the lock for over a second.
- Tag each request with a document/zoom generation number and discard stale results.

**Bitmaps**
- Full A4 at 150 % is about 8 MB (1191 × 1684 × 4). At 400 % it is about 57 MB, so whole-page bitmaps do not scale.
- Render whole pages up to 4 megapixels (16 MB); above that, render 512 × 512 tiles (1 MB each) for the viewport plus one tile of margin.
- Cap the page cache by **bytes**, not page count, with LRU eviction: 64 MB when RAM is 4 GB or less, 96 MB up to 8 GB, 160 MB above. Visible items are never evicted.
- Reuse pixel buffers: 1–8 MB arrays land on the large object heap and fragment it. Use 32bpp premultiplied (`Format32bppPArgb`), the fast GDI+ path. Dispose bitmaps explicitly.
- On zoom, stretch the old bitmap at once and re-render sharply about 120 ms after the last zoom step.
- When minimised, or on a low-memory notification, trim to the visible pages.

**Lazy loading**
- Lay out from page sizes alone (`FPDF_GetPageSizeByIndexF`), without loading pages. Fill sizes for the first screen, then the rest in chunks off the UI thread so a hostile page count cannot stall opening.
- Keep at most about 8 `FPDF_PAGE` handles open, LRU. Close text pages with their page.
- Open from file, not a full in-memory copy. Load outline, attachments, fields and annotations when their panel or page is first shown.
- Load PDFsharp only on the first edit or save, so reading never pays for it.

**Thumbnails and lists**
- Virtualise: create only visible thumbnails plus one row; never one control per page. Render at final size (about 120 px wide, roughly 80 KB) into a separate 8 MB LRU cache.
- Pause thumbnail work while the user scrolls the main view. Use virtual mode for search results, and fill large outlines on expand.

**Startup**
- Show the window before loading fonts, history or optional panels. No splash screen, network access or background service.

## 5. Robustness and performance test cases

P1 = release blocker, P2 = should pass, P3 = nice to have. File names refer to the corpus.

| ID | Scenario | Expected result | Priority |
|---|---|---|---|
| PQ-01 | Launch with `simple_text.pdf`, 5 warm runs | Median within the start budget; page 1 painted | P1 |
| PQ-02 | Launch with `thousand_pages.pdf` | Within the 1000-page budget; page count 1000 | P1 |
| PQ-03 | Scroll `thousand_pages.pdf` end to end, then wait 5 s | Private memory within budget; cache cap never exceeded | P1 |
| PQ-04 | Drag the scrollbar rapidly through `thousand_pages.pdf` | UI stays responsive; stale renders are dropped; final page is sharp within 500 ms | P1 |
| PQ-05 | Leave each valid file open and untouched for 10 s | CPU ≤ 16 ms over the interval | P1 |
| PQ-06 | Open and close `scan_images.pdf` 10 times | Memory growth ≤ 5 MB; GDI and handle counts stable | P1 |
| PQ-07 | Open `vector_heavy.pdf`, scroll and zoom during the render | No UI block over 100 ms; render cancels; other tabs still draw | P1 |
| PQ-08 | Close the document or app during a render | No crash or deadlock; exits within 1 s | P1 |
| PQ-09 | Zoom `big_dimensions.pdf` to maximum on every page | Tiled rendering; no out-of-memory or integer overflow; within the cache cap | P1 |
| PQ-10 | Open `mixed_geometry.pdf` | Display sizes match the manifest; border fully visible; red square in the correct corner on each page | P1 |
| PQ-11 | Select text, add a highlight and click links on rotated/cropped pages | Hit testing and saved coordinates are right for all rotations and offset boxes | P1 |
| PQ-12 | Open `zero_byte.pdf` and `not_a_pdf.pdf` | Clear "not a valid PDF" message; app stays usable | P1 |
| PQ-13 | Open `damaged_truncated.pdf` | Clear message or partial recovery; no crash | P1 |
| PQ-14 | Open `damaged_startxref.pdf` | Opens with 5 pages | P2 |
| PQ-15 | Open `damaged_page_tree_loop.pdf` | No hang or runaway memory despite the claimed 100000 pages; missing pages show a placeholder | P1 |
| PQ-16 | Open `encrypted_user_aes256.pdf` with wrong, then right password | Wrong one re-prompts; the non-ASCII password works; cancel leaves the app usable | P1 |
| PQ-17 | Open `encrypted_user_rc4.pdf` | Opens with its password | P2 |
| PQ-18 | Open `encrypted_owner_only.pdf` | Opens without a prompt; print, copy and edit are disabled until the owner password is given | P1 |
| PQ-19 | Search and copy in `unicode_text.pdf` | Cyrillic, Greek and CJK are found and copied correctly; the non-embedded font page is legible | P1 |
| PQ-20 | Search `UNIQUENEEDLE777` in `thousand_pages.pdf` | One hit, page 777; results stream in; can be cancelled; scrolling still works | P1 |
| PQ-21 | Open `bookmarks_nested.pdf` | Count, depth and targets match the manifest, including the non-Latin title | P1 |
| PQ-22 | Click every link in `links.pdf` | Internal jumps are right; web and mail links ask first; the launch action never runs | P1 |
| PQ-23 | Extract all from `attachments.pdf` | Names, sizes and SHA-256 match; names cannot escape the target folder; executables are not opened | P1 |
| PQ-24 | View and re-save `annotations.pdf` | All annotation types still present; redaction marks are not treated as applied | P1 |
| PQ-25 | Fill, save and reopen `acroform.pdf` | Values persist; only one radio choice active; displays properly in another reader | P1 |
| PQ-26 | Open and edit `object_streams.pdf` | Opens; still valid after saving | P1 |
| PQ-27 | Save fails (disk full, read-only, file locked) or the process is killed mid-save | Original file intact (write to temp, then replace); clear error | P1 |
| PQ-28 | Source file is deleted or changed by another program while open | No crash; user is offered a reload | P2 |
| PQ-29 | Run at 100, 150 and 200 % display scaling, and move between monitors | Sharp pages; layout intact; cache re-rendered once | P2 |
| PQ-30 | Repeat PQ-01 to PQ-07 on low-spec hardware (4 GB RAM, 2 cores) | Low-spec budgets met | P1 |
| PQ-31 | Open a file from a slow or disconnected network drive | Window stays responsive; clear error on timeout | P2 |
| PQ-32 | Sleep and resume, or a remote session reconnect, with a file open | Repaints properly; no crash | P3 |

## 6. Not verified

- Acrobat cold start, time to first painted page, and scrolling or scan memory.
- Any figure on low-spec hardware, on battery, or with an HDD.
- PDFium through .NET interop: the probe used Python and an x64 build, so app overhead is not included.
- PDFsharp memory and speed on large files.
