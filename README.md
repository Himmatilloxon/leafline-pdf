# Leafline PDF

A small, fast PDF reader and editor for Windows 10 and 11. It covers the everyday jobs people use Acrobat for, in an 8 MB download with nothing to install.

![Leafline PDF with a commented document](docs/images/light.png)

## Download

Get the zip from [Releases](../../releases/latest), extract it anywhere and run `LeaflinePDF.exe`. The package holds the parts for 64-bit and 32-bit Windows; only 64-bit has been tested as a whole. Windows on ARM is untested.

It uses .NET Framework 4.8, which is already part of Windows 10 (1903 and later) and Windows 11. The program is not code-signed, so Windows SmartScreen may show a warning the first time.

## What it does

- **Read**: tabs, thumbnails, bookmarks, layers, attachments, two-page view, search, night and sepia page colours, full screen, read aloud, printing with n-up and booklet
- **Comment**: highlight, underline, notes, text boxes, callouts, drawing, shapes, stamps, file attachments, replies and review status
- **Fill & sign**: fill in form fields, import and export form data, add typed, drawn or picture signatures
- **Edit**: add text and images, change or remove existing text runs and images, headers, footers, Bates numbers, watermarks, backgrounds, crop
- **Organise pages**: reorder, rotate, delete, insert, extract, replace, split, page labels, combine PDFs and pictures
- **Protect**: passwords and permissions (AES-256), redaction that removes the content, removal of hidden information
- **Convert**: create from pictures or text, export to pictures, text or Word, reduce file size, compare two documents, make scans searchable (OCR built into Windows)
- **Edit scans**: choose Edit Text and Objects, click a line in a scanned page or picture and type. The old words are taken out of the picture and yours are written in a matching font, size and colour. *Recognise Text* can turn whole pages into editable text

Everything runs on your PC. The program makes no network connections of its own.

## Lightweight

Measured on the same laptop (Core i5-8365U, 16 GB, Windows 11):

| | Leafline PDF 1.0 | Acrobat DC 21.007 |
|---|---|---|
| Memory, 5-page file | 50 MB | 150 MB |
| Memory, 1000-page file | 53 MB | 229 MB |
| Processes | 1 | 6 |
| Processor use when idle | about 0 % | 6-7 % of one core |
| Size on disk | 16 MB | 1.4 GB |

Leafline shows the first page about 0.3 seconds after it starts, for the 1000-page file too. Startup times are not in the table because the two were not measured the same way. The memory figures are taken right after opening; paging through all 1000 pages brings Leafline to about 125 MB.

A real low-end laptop has not been tested. In a simulation, with the program limited to half of one processor core and 256 MB, the first page took about 1 second and paging could pause for about 0.3 seconds.

## Limits worth knowing

- Editing scans needs a text recognition language installed in Windows. It works line by line on printed text; handwriting, very faint print and decorative fonts are not reliable. The font is the closest common one, so check names and numbers (1 and I, 0 and O) against the original. Every installed language is used unless you pick one; Uzbek in Cyrillic letters is read as Russian, so its own letters are lost. When a whole page is converted, lines with numbers that two readings disagree on stay a picture. Lines whose letters touch table lines may stay a picture when a whole page is converted.
- Fill & Sign places a picture of your signature. It does not create certificate-based digital signatures, but it does show and check existing ones.
- Existing text is edited one run at a time; paragraphs do not reflow.
- Word export keeps paragraphs and pictures, not tables or columns.
- XFA forms and form scripts (JavaScript) do not run. There are no form buttons or calculated fields.
- In a signed file, deleted content stays in the earlier signed version inside the file.
- Added text in right-to-left and complex scripts is not shaped properly.
- After redacting, look through the saved file before you share it. Search-and-redact shows its marks first so you can check them, and looks for leftovers afterwards, but no check can read words inside pictures or text drawn as shapes.

## Build

Needs the .NET SDK 8 or later on Windows. The tests also need Python 3 with `pymupdf`, `pillow` and `python-docx`.

```
dotnet build -c Release
dotnet test -c Release
powershell -File package.ps1
```

`src/Leafline.Core` is the engine, `src/Leafline.App` the window. `docs/analysis` holds the feature and performance notes the program was built from.

## Licence

MIT, see [LICENSE](LICENSE). Pages are rendered by [PDFium](https://pdfium.googlesource.com/pdfium/), see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Leafline PDF is an independent project. It is not affiliated with or endorsed by Adobe. Acrobat is a trademark of Adobe.
