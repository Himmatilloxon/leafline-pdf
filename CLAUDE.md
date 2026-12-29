# Leafline PDF
Lightweight PDF reader/editor. C# WinForms on .NET Framework 4.8 (preinstalled on Windows 10/11), PDFium + PDFsharp.
- Build: `dotnet build -c Release`. Test: `dotnet test -c Release`.
- `src/Leafline.Core`: engine, no UI. `src/Leafline.App`: UI. The contracts are `Contracts.cs` and `UiContracts.cs`.
- PDFium is not thread safe: every native call goes through the one engine lock.
- PDFsharp stays pinned to 6.2.4 (MIT). 6.5+ is AGPL. New dependencies must be MIT/BSD/Apache and small.
- No image assets: icons are drawn in code. Nothing copied from Adobe.
- Never commit real user documents, names or user-profile paths; the corpus is synthetic (`tests/corpus/make_corpus.py`).
