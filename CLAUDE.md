# Leafline PDF
Lightweight PDF reader/editor. C# WinForms on .NET Framework 4.8 (preinstalled on Windows 10/11), PDFium for rendering; our own COS layer (`Core/Cos`) for all writing.
- Build: `dotnet build -c Release`. Test: `dotnet test -c Release`.
- `src/Leafline.Core`: engine, no UI. `src/Leafline.App`: UI. The contracts are `Contracts.cs` and `UiContracts.cs`.
- PDFium is not thread safe: every native call goes through the one engine lock.
- PDFium is the only runtime dependency. New dependencies must be MIT/BSD/Apache and small.
- No image assets: icons are drawn in code. Nothing copied from Adobe.
- Never commit real user documents, names or user-profile paths; the corpus is synthetic (`tests/corpus/make_corpus.py`).
