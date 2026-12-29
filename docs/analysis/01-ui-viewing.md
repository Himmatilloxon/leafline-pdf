# 01 – UI, viewing and navigation

Reference: Adobe Acrobat DC 21.7.20099 (Windows, 32-bit). This is a behaviour spec for an original implementation; use our own icons, wording and layout.

**Source column**
- `obs-live`: seen in the running program.
- `obs-static`: a matching component or preference *name* exists in the installation; the behaviour itself is from general knowledge.
- `known`: general product knowledge, not checked on this machine.

**Verification status:** live inspection was skipped because the program was reserved for performance measurement for the whole waiting period. There are therefore no `obs-live` rows. Menu names, shortcuts, defaults and dialog contents come from general knowledge of this product generation and should be spot-checked before being used as parity evidence. Acceptance criteria, including all time limits, are our own targets, not measurements of Acrobat.

**Priority**: P0 must, P1 should, P2 nice. "Active document" means the selected tab. Zoom tolerance in tests: ±1 %.

## 1. Window layout

```
+--------------------------------------------------------------+
| Menu bar: File Edit View Window Help                         |
| Home | Tools | doc1.pdf x | doc2.pdf x |                      |  tabs
| Save Print Find | < > page [3]/12 | Select Hand | - + 100% v  |  toolbar
+--+----------+------------------------------------+-----------+
|n | nav pane | page view                          | tools     |
|a | (one     |   grey background, page shadow     | pane      |
|v | panel at |                                    | (collaps- |
|  | a time)  |        floating page controls      |  ible)    |
+--+----------+------------------------------------+-----------+
```

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-01 | Main window | Menu bar, tab row, toolbar, left navigation strip and pane, page view, right tools pane. Resizing goes to the page view; panes keep their width. | – | P0 | Widen the window by 300 px: page view grows by 300 px, pane widths unchanged. | known |
| UI-02 | Window placement | Size, position and maximised state are remembered. | – | P1 | Move, resize, exit, start: same bounds. If that monitor is gone, the window opens fully on a visible one. | obs-static (`SDI` prefs) |
| UI-03 | Document tabs | One tab per file, title is the file name, `*` when modified, close button, full path in tooltip. | Ctrl+Tab / Ctrl+Shift+Tab | P0 | Open 3 files: 3 tabs; Ctrl+Tab cycles and wraps. | known |
| UI-04 | Same file opened twice | Activates the existing tab. | – | P0 | Open the same path twice: one tab, focused. | known |
| UI-05 | Per-tab state | Page, zoom, scroll, layout, rotation, selection, history and open pane belong to the tab. | – | P0 | Tab A at p5/200 %, tab B at p1/fit width: switching keeps both. | known |
| UI-06 | Tab reorder and tear-off | Drag along the row reorders; dragging out makes a new window. | – | P2 | Drag tab 3 to position 1: order updates and stays. | known |
| UI-07 | Close tab / all | Unsaved changes prompt Save / Don't save / Cancel. Closing a window with several tabs asks for confirmation, with "don't ask again". | Ctrl+W (also Ctrl+F4) | P0 | Modified file + Ctrl+W + Cancel: stays open, still modified. | obs-static (`bPromptBeforeClosingMultipleTabs`) |
| UI-08 | Home view | Recent files (name, date, size), Open button. Shown when nothing is open. | – | P1 | Start without a file: Home shown; document-only commands disabled. | obs-static (Home component) |
| UI-09 | Tools centre / tools pane | List of tools; choosing one adds a secondary toolbar under the main toolbar with its own Close. Right pane holds tool shortcuts and is collapsible. | Shift+F4 (pane) | P1 | Shift+F4 hides and restores the pane at the same width. | obs-static (tool components) |
| UI-10 | Drag and drop to open | Dropping PDFs on the window opens each in a tab. | – | P0 | Drop 2 PDFs: 2 new tabs. | known |
| UI-11 | Display theme | Light, dark, or follow the system. Changes the UI, not page colours. | – | P1 | Switch to dark: UI recolours without restart; page pixels unchanged. | obs-static (light and dark theme files, `bHonorOSTheme`) |
| UI-12 | Command enabling | Commands that cannot run are greyed, not hidden. | – | P0 | No document: Save, Print, Find, Zoom disabled; Open, Preferences, Exit enabled. | known |
| UI-13 | UI language | Interface text comes from language resources. | – | P1 | Every visible string is in a resource file; no clipped text in the longest language. | obs-static (English and Russian installed) |

## 2. Menu tree

Structure for parity. Items marked † belong to another analysis document and are listed only for placement.

Whole tree: `known`, not checked on this machine; order and exact names may differ.

```
File
  Open (Ctrl+O) | Reopen files from last session | Create† >
  Save (Ctrl+S) | Save as (Ctrl+Shift+S) | Save as other† > | Export to† >
  Protect with password† | Share / send† | Revert | Close (Ctrl+W)
  Properties (Ctrl+D) | Print† (Ctrl+P) | recent files list | Exit (Ctrl+Q)
Edit
  Undo (Ctrl+Z) | Redo (Ctrl+Shift+Z)
  Cut (Ctrl+X) | Copy (Ctrl+C) | Paste (Ctrl+V) | Delete
  Select all (Ctrl+A) | Deselect all (Ctrl+Shift+A) | Copy file to clipboard
  Edit text and images† | Redact† | Take a snapshot | Check spelling† >
  Find (Ctrl+F) | Advanced search (Ctrl+Shift+F)
  Protection† > | Accessibility > | Manage tools | Preferences (Ctrl+K)
View
  Rotate view >      Clockwise (Ctrl+Shift+Plus), Counterclockwise (Ctrl+Shift+Minus)
  Page navigation >  First (Home), Previous (Left), Next (Right), Last (End),
                     Page... (Ctrl+Shift+N), Previous view (Alt+Left), Next view (Alt+Right),
                     Previous document (Alt+Shift+Left), Next document (Alt+Shift+Right)
  Page display >     Single page, Enable scrolling, Two page, Two page scrolling,
                     Show gaps, Show cover page, Automatically scroll (Ctrl+Shift+H)
  Zoom >             Zoom to (Ctrl+M), Marquee, Dynamic, Actual size (Ctrl+1),
                     Page level (Ctrl+0), Width (Ctrl+2), Height, Visible (Ctrl+3),
                     Pan & zoom, Loupe, Reflow (Ctrl+4)
  Tools† >
  Show/hide >        Navigation panes > (F4), Tools pane (Shift+F4), Toolbar items >,
                     Menu bar (F9), Rulers & grids >, Cursor coordinates
  Display theme >    System, Light, Dark
  Read mode (Ctrl+H) | Full screen (Ctrl+L) | Tracker† | Read aloud > | Compare files†
Window
  New window | Cascade | Tile > | Minimise all | Split | Spreadsheet split | open documents list
Help
  Help (F1) | About | Check for updates
  (Product-specific account, support and repair items: not applicable)
```

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-20 | Menu bar | Five top menus with access keys; shortcuts shown right-aligned. | Alt, F10 | P0 | Alt+F opens File; every action in section 9 shows its shortcut. | known |
| UI-21 | Hide menu bar | Toggles the menu bar. | F9 | P2 | F9 hides, F9 restores; other shortcuts still work while hidden. | known |
| UI-22 | Checked items | Active page layout, open panes and toggles show a check mark. | – | P1 | Choose Two Page View: it is the only checked layout. | known |

## 3. Toolbar

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-30 | Main toolbar | Save, Print, Find; previous/next page, page box and total; Select, Hand; zoom out/in, zoom list; page display; common comment tools. | – | P0 | Every button has a tooltip with its shortcut, and does the same as its menu item. | known |
| UI-31 | Show/hide toolbar | Toggles toolbars. | F8 | P2 | F8 twice returns to the start layout. | known |
| UI-32 | Customise toolbar | Add, remove and reset buttons. | – | P2 | Added button persists after restart; Reset restores defaults. | known |
| UI-33 | Narrow window | Buttons that do not fit move to an overflow menu. | – | P1 | At 800 px width every command is still reachable. | known |
| UI-34 | Floating page controls | Semi-transparent bar near the page bottom: page, zoom, layout; can be docked to the toolbar. | – | P2 | Docking persists after restart. | obs-static (`bShowHUD`, `bPinHUD`) |

## 4. Navigation panes

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-40 | Pane container | Icon strip at left; one panel at a time; clicking the active icon closes it; width adjustable. | F4 | P0 | F4 reopens the last used panel at its last width. | known |
| UI-41 | Thumbnails | One per page with its label. Click goes to the page; current page highlighted; a box shows the visible area and can be dragged. Rendered lazily. | – | P0 | 1000-page file: pane usable in <1 s; click thumbnail 700: page 700 shown. | known |
| UI-42 | Thumbnail size | Enlarge / reduce; columns reflow. | Ctrl+wheel over pane | P1 | Enlarge twice: thumbnails larger, current page still visible. | known |
| UI-43 | Thumbnail selection | Ctrl/Shift multi-select; context menu with page operations†. | Ctrl+A in pane | P1 | Click 2, Shift+click 5: pages 2–5 selected. | known |
| UI-44 | Bookmarks: navigate | Tree; click goes to the destination including its zoom; initial expansion comes from the file; styles (bold, italic, colour) shown. | Arrows, Enter | P0 | Bookmark to p5 with fit-width: p5 shown at fit width. | known |
| UI-45 | Bookmarks: edit | New (from current view, title from selected text), rename, delete, drag to reorder/nest, set destination, properties. | Ctrl+B, F2, Del | P1 | Add, nest, save, reopen: same tree and destinations. | known |
| UI-46 | Bookmarks: options | Expand/collapse all or top level, text size, wrap long titles, highlight bookmark of the current page. | – | P2 | Expand all shows every node. | known |
| UI-47 | Attachments | List with name, description, modified, size; open, save, add, delete, search. Executable types are blocked from opening. | – | P1 | Extracted attachment is byte-identical; an `.exe` attachment cannot be launched. | known |
| UI-48 | Layers | Optional-content tree with visibility toggles; locked layers cannot be toggled; reset to initial state. | – | P1 | Toggle a layer: page redraws <300 ms; file not marked modified. | known |
| UI-49 | Comments list | Right-hand list, by page: author, time, text, replies; click goes to the comment; sort, filter, search. Details in the annotations document. | – | P1 | Clicking an item scrolls to and selects the annotation. | obs-static (Comments component) |
| UI-50 | Signatures, destinations, model tree | Further panels. Signatures appears for signed files. | – | P2 | Signed file: panel lists each signature. | known |
| UI-51 | Initial view | On open, honours the file's pane, layout, page, zoom, title-in-title-bar and hide-UI settings. | – | P1 | `PageMode=UseOutlines` opens the bookmarks pane; `PageLayout=TwoColumnRight` opens as two-up with cover. | known |

## 5. Page display

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-60 | Single page | One page; scrolling past an edge moves to the adjacent page. | – | P0 | At fit page, one wheel notch down on p1 shows p2 only. | known |
| UI-61 | Continuous | Vertical column of pages. Page number is the page occupying most of the view. | – | P0 | Smooth scroll through 500 pages; page box follows. | known |
| UI-62 | Two page | Pages in pairs 1-2, 3-4. Next/previous moves by a spread. | – | P0 | From 1-2, next shows 3-4. | known |
| UI-63 | Two page continuous | Vertical column of pairs. | – | P0 | Pairs stay aligned with mixed page sizes. | known |
| UI-64 | Cover page | In two-page layouts page 1 stands alone on the right, then 2-3, 4-5. | – | P0 | Toggle on: first row 1, second row 2-3. | known |
| UI-65 | Gaps between pages | Shows or removes the spacing. | – | P2 | Off: adjacent pages touch. | known |
| UI-66 | Rotate view | 90° steps, all pages, view only; not saved. Page rotation in the file is a different command†. | Ctrl+Shift+Plus / Ctrl+Shift+Minus | P0 | Rotate, close: no save prompt; reopened file is upright. Selection and links hit the right place when rotated. | known |
| UI-67 | Auto scroll | Steady scroll; Up/Down change speed, digits set it, minus reverses, Esc stops. | Ctrl+Shift+H | P2 | Esc stops within 100 ms. | known |
| UI-68 | Reflow | Text in one column fitted to the window. | Ctrl+4 | P2 | No horizontal scroll at any zoom. | obs-static (reflow plug-in) |
| UI-69 | Rulers, grid, guides, snap, line weights, cursor coordinates | Overlay aids, never printed. | Ctrl+R (rulers), Ctrl+U (grid), Ctrl+Shift+U (snap) | P2 | Ruler shows 210 mm across an A4 page at any zoom. | known |
| UI-70 | Rendering options | Smooth text, line art and images; page shadow; custom resolution. | – | P1 | Page crisp at 100, 150 and 200 % Windows scaling. | known |
| UI-71 | Split, new window | Split the view into 2 or 4 parts, or show the same file in a second window; both share one document. | – | P2 | An edit in one view appears in the other. | known |

## 6. Zoom

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-80 | Zoom range and list | 1–6400 %. Presets 10, 25, 50, 75, 100, 125, 150, 200, 400, 800, 1600, 2400, 3200, 6400 plus fit modes; typed values accepted. | – | P0 | Type 137: 137 %. Type 9000: clamped to 6400 %. Text: previous value restored. | known |
| UI-81 | Zoom in/out | Goes to the next/previous preset, keeping the view centre. | Ctrl+Plus / Ctrl+Minus | P0 | From 110 %, in gives 125 %, out gives 100 %. | known |
| UI-82 | Ctrl+wheel | Zoom anchored at the cursor. | Ctrl+wheel | P0 | Point under the cursor moves ≤2 px. | known |
| UI-83 | Actual size | 100 %. | Ctrl+1 | P0 | A 1-inch line measures 1 inch at the monitor's reported DPI. | known |
| UI-84 | Fit page | Whole page visible. | Ctrl+0 | P0 | No scrollbar in single page layout. | known |
| UI-85 | Fit width | Page width fills the view; keeps applying on resize. | Ctrl+2 | P0 | Resize or open a pane: still fits. | known |
| UI-86 | Fit height / fit visible | Fit height; fit the printed content without margins. | – / Ctrl+3 | P1 | Fit visible on a page with wide margins gives a larger zoom than fit width. | known |
| UI-87 | Zoom to… | Dialog with a value or preset. | Ctrl+M | P2 | Ctrl+M, 175, Enter: 175 %. | known |
| UI-88 | Marquee zoom | Drag a box to fill the view with it; click zooms in one step; Ctrl reverses. | Z* ; Ctrl+Space (temporary) | P1 | Dragged area is centred and fully visible. | known |
| UI-89 | Dynamic zoom, loupe, pan & zoom window | Drag up/down to zoom; magnifier window; overview window. | Shift+Z* cycles | P2 | Loupe shows the area under its box live. | known |
| UI-90 | Touch and precision touchpad | Pinch zooms at the pinch centre, two-finger pan, swipe. | – | P1 | Pinch does not jump on release. | obs-static (`Touch` prefs) |

`*` Single-key shortcuts work only when enabled in Preferences (off by default).

## 7. Tools, navigation, modes, properties

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-100 | Select tool | Default. I-beam over text, arrow elsewhere, hand over links. Drag selects in reading order, across pages; double-click word, triple-click line, quadruple-click page. | V* | P0 | Drag from p1 to p2: text of both, in order, copied. | known |
| UI-101 | Column select | Alt+drag selects a rectangle of text. | Alt+drag | P1 | Selects one column of a two-column page only. | known |
| UI-102 | Keyboard selection | Shift+arrows extends, Ctrl+Shift+arrows by word. | – | P1 | Ctrl+Shift+Right adds exactly one word. | obs-static (`Selection` prefs) |
| UI-103 | Select all / none | All text of the document in continuous layouts, of the page in single page layout. | Ctrl+A / Ctrl+Shift+A | P0 | Continuous: whole document copied. | known |
| UI-104 | Copy | Unicode text, with formatting where possible. Selected image copies as a bitmap. Blocked when the file forbids copying. | Ctrl+C | P0 | Paste equals the source text including non-Latin letters; restricted file: Copy disabled. | known |
| UI-105 | Selection popup | Small toolbar near selected text: highlight, copy, etc. | – | P2 | Appears within 300 ms, never covers the selection, can be turned off. | obs-static (`iContextPopupOption`) |
| UI-106 | Hand tool | Drag pans; links still clickable. | H* ; hold Space | P0 | Space+drag pans, release returns to the former tool. | known |
| UI-107 | Snapshot | Drag a rectangle (or click for the page) to copy it as an image; area can then be printed. | – | P1 | Image on the clipboard matches the area; resolution follows zoom or the set DPI. | known |
| UI-108 | Links | Internal links jump; web links ask first, with a remembered choice per site. | – | P0 | Unknown site: prompt shows the full URL; Block opens nothing. | obs-static (`TrustManager` URL prefs) |
| UI-110 | Page keys | Next/previous page, first, last; PgUp/PgDn by screen; arrows scroll, or change page when nothing to scroll. | Left/Right, Home/End, PgUp/PgDn, Ctrl+PgUp/PgDn | P0 | End shows the last page, Home the first. | known |
| UI-111 | Go to page | Page box accepts a number or label, or a dialog. | Ctrl+Shift+N | P0 | 7: page 7. 999 in a 12-page file: message, page unchanged. | known |
| UI-112 | Page labels | Shows the label with the position, e.g. "iv (4 of 20)". | – | P1 | Typing `iv` goes to position 4. | known |
| UI-113 | View history | Back/forward through views (page, zoom, position) after jumps. | Alt+Left / Alt+Right | P0 | p1, link to p5, Alt+Left: same scroll and zoom on p1; Alt+Right: p5. | known |
| UI-114 | Previous/next document | History across files. | Alt+Shift+Left / Right | P2 | Returns to the file that contained the link. | known |
| UI-120 | Read mode | Hides toolbars and panes, keeps the window, with small floating controls. | Ctrl+H; Esc leaves | P1 | Previous layout restored exactly on exit. | known |
| UI-121 | Full screen | Only the page, black background, fit page. Click or Enter forward, Shift+Enter back. Options: loop, timed advance, transitions, colour, hide cursor. | Ctrl+L; Esc or Ctrl+L leaves | P0 | Covers the taskbar on the current monitor; exit restores page layout and zoom. | known |
| UI-122 | Replace document colours | Accessibility preference: high-contrast scheme or own page and text colours; option for black text/line art only. Use as night mode. | – | P1 | On: white page and black text show in chosen colours; print and save are unaffected. | obs-static (`Accessibility` prefs) |
| UI-123 | Read aloud | Reads page or to the end; pause, stop. | Ctrl+Shift+Y on/off, +V page, +B to end, +C pause, +E stop | P2 | Uses an installed Windows voice; stop is immediate. | obs-static (read-aloud plug-in) |
| UI-130 | Document properties | Tabs: Description (title, author, subject, keywords, dates, producer, version, size, page size, count, tagged, fast web view), Security, Fonts, Initial view, Custom, Advanced. | Ctrl+D | P0 | Fields match a reference reader; edited title survives save and reopen; read-only when the file forbids changes. | known |
| UI-131 | Page size display | Pointer at the bottom-left corner of the view shows the page size. | – | P2 | A4 shows 210 × 297 mm. | known |
| UI-140 | Recent files | In File menu and Home; configurable count; clear; pin/star. | – | P0 | Opening moves to top without duplicates; missing file: message and offer to remove; Clear empties both lists. | obs-static (`cRecentFiles`, `sMRUList`) |
| UI-141 | Restore last view | Reopens a file at its last page and zoom, when enabled. | – | P1 | Close at p7/150 %, reopen: same. Off: opens at the initial view. | obs-static (`RememberedViews`) |
| UI-142 | Reopen last session | Command reopens all tabs of the last session; optional at start. | – | P1 | Exit with 3 tabs, run command: 3 tabs, same order. | obs-static (`SessionManagement` current/previous windows) |
| UI-143 | Crash recovery | Autosave of changes at an interval; offered after an abnormal exit. | – | P1 | Kill the process after the interval: next start offers the changed file; original untouched. | obs-static (`AutoSaveDocs`, `bNormalExit`) |
| UI-144 | Preferences | Categories in a list with a page each; OK applies, Cancel discards. | Ctrl+K | P0 | Cancel leaves every setting unchanged. | known |

## 8. Find and advanced search

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-150 | Find bar | Small box at the top right of the view; Enter goes to the next match, selects it and scrolls to it. | Ctrl+F; Esc closes | P0 | Match is visible, not under the bar; focus stays in the box. | known |
| UI-151 | Next / previous | Continue after the bar closes; wrap at the end. | F3 or Ctrl+G / Shift+F3 or Ctrl+Shift+G | P0 | Last match + F3: first match, with a wrap notice. | known |
| UI-152 | Find options | Whole words, case sensitive, include bookmarks, include comments. | – | P0 | "Alpha" with case on does not match "alpha". | known |
| UI-153 | No result | Clear message; view unchanged. | – | P0 | Unknown word: message, same page. Image-only file: says there is no searchable text. | known |
| UI-154 | Replace | Expands from the find bar; belongs to text editing†. | – | P1 | See the editing document. | known |
| UI-155 | Advanced search window | Scope: this file or a folder. Results grouped by file, with context; click opens and highlights. Can be stopped. | Ctrl+Shift+F | P1 | Folder of 50 PDFs: results appear while running; Stop works <1 s; UI stays responsive. | obs-static (search plug-in) |
| UI-156 | Advanced match modes | Exact phrase, all words, any word, Boolean; whole word, case, proximity, stemming; bookmarks, comments, attachments. | – | P2 | "All words" finds only documents with every word. | known |
| UI-157 | Advanced filters | By date, author, title, subject, keywords, file name. | – | P2 | Author filter excludes other authors. | known |
| UI-158 | Save results | Export the result list as PDF or CSV. | – | P2 | CSV has file, page and context for each hit. | known |

## 9. Shortcut reference

Text boxes take priority over these. All values here are `known`; none was checked live.

| Group | Shortcuts |
|---|---|
| File | Ctrl+O open, Ctrl+S save, Ctrl+Shift+S save as, Ctrl+W close, Ctrl+P print, Ctrl+D properties, Ctrl+Q exit |
| Edit | Ctrl+Z undo, Ctrl+Shift+Z redo (also accept Ctrl+Y), Ctrl+X/C/V, Ctrl+A, Ctrl+Shift+A, Ctrl+K preferences |
| Find | Ctrl+F, F3 / Ctrl+G, Shift+F3 / Ctrl+Shift+G, Ctrl+Shift+F |
| Navigate | Home, End, Left, Right, PgUp, PgDn, Ctrl+Shift+N, Alt+Left, Alt+Right |
| Zoom | Ctrl+Plus, Ctrl+Minus, Ctrl+0, Ctrl+1, Ctrl+2, Ctrl+3, Ctrl+M |
| View | Ctrl+H, Ctrl+L, Ctrl+Shift+Plus/Minus, F4, Shift+F4, F8, F9 |
| Window | Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+F6, Ctrl+Shift+J cascade, Ctrl+Shift+K tile horizontally, Ctrl+Shift+L tile vertically |
| Help | F1 |
| Single key* | H hand, V select, Z marquee zoom, Shift+Z cycle zoom tools |

## 10. Context menus

| ID | Feature | Behaviour | Shortcut | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|---|
| UI-160 | On selected text | Copy, copy with formatting, highlight, underline, strike out, add bookmark, look up/search. | Shift+F10 | P0 | Right-click on a selection keeps it; Copy equals Ctrl+C. | known |
| UI-161 | On empty page area | Select/Hand, previous view, rotate, print, find, properties. | Shift+F10 | P1 | Each item equals its menu command. | known |
| UI-162 | On image | Copy image, save image as. | – | P2 | Saved image matches in pixels. | known |
| UI-163 | On link | Open, copy link address. | – | P1 | Copied text is the exact URL. | known |
| UI-164 | On tab | Close, close others, open folder, copy path. (Parity not confirmed; useful anyway.) | – | P2 | Close others prompts for each modified file. | known |
| UI-165 | On thumbnail / bookmark / attachment | Pane-specific commands (UI-43, UI-45, UI-47). | Shift+F10 | P1 | Right-click selects the item under the cursor first. | known |
| UI-166 | On toolbar | Show/hide buttons, customise, reset. | – | P2 | Toggle hides the button at once. | known |

## 11. General requirements

| ID | Feature | Behaviour | Priority | Testable acceptance criterion | Source |
|---|---|---|---|---|---|
| UI-170 | Keyboard and screen reader | Every control reachable by keyboard and named for UI Automation. | P1 | UI Automation tree has no unnamed interactive control. | known |
| UI-171 | High DPI | Per-monitor scaling. | P0 | Moving between 100 % and 150 % monitors: no blur or clipping. | known |
| UI-172 | Responsiveness | Rendering happens off the UI thread; low-resolution placeholder first. | P0 | UI thread never blocked >100 ms while scrolling a scanned file. | design goal, not from Acrobat |
