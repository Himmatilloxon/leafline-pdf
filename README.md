# Leafline PDF

A small, fast PDF reader and editor for Windows 10 and 11. It covers the everyday jobs people use Acrobat for, in an 8 MB download with nothing to install.

![Leafline PDF with a commented document](docs/images/light.png)

## Download

Get the zip from [Releases](../../releases/latest), extract it anywhere and run `LeaflinePDF.exe`. The same package works on 64-bit and 32-bit Windows. Windows on ARM is untested.

It uses .NET Framework 4.8, which is already part of Windows 10 (1903 and later) and Windows 11. The program is not code-signed, so Windows SmartScreen may show a warning the first time.

## What it does

- **Read**: tabs, thumbnails, bookmarks, layers, attachments, two-page view, search, night and sepia page colours, full screen, read aloud, printing with n-up and booklet
- **Comment**: highlight, underline, notes, text boxes, callouts, drawing, shapes, stamps, file attachments, replies and review status
- **Fill & sign**: fill in form fields, import and export form data, add typed, drawn or picture signatures
- **Edit**: add text and images, change or remove existing text runs and images, headers, footers, Bates numbers, watermarks, backgrounds, crop
- **Organise pages**: reorder, rotate, delete, insert, extract, replace, split, page labels, combine PDFs and pictures
- **Protect**: passwords and permissions (AES-256), redaction that removes the content, removal of hidden information
- **Convert**: create from pictures or text, export to pictures, text or Word, reduce file size, compare two documents, make scans searchable (OCR built into Windows)

Everything runs on your PC. The program makes no network connections of its own.

## Lightweight

@@PERF@@

## Limits worth knowing

- Fill & Sign places a picture of your signature. It does not create certificate-based digital signatures, but it does show and check existing ones.
- Existing text is edited one run at a time; paragraphs do not reflow.
- Word export keeps paragraphs and pictures, not tables or columns.
- XFA forms and form scripts (JavaScript) do not run.
- Added text in right-to-left and complex scripts is not shaped properly.
- After redacting, look through the saved file before you share it. Search-and-redact shows its marks first so you can check them.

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
