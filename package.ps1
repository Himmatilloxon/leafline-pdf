# Builds the portable release archive in dist\. One package serves 64-bit and 32-bit Windows.
param([string]$Version = "1.1.1")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
dotnet build src/Leafline.App -c Release "-p:Version=$Version" -v q --nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$out = "src/Leafline.App/bin/Release/net48"; $name = "LeaflinePDF-$Version"; $dir = "dist/$name"
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
New-Item -ItemType Directory -Force "$dir/x64", "$dir/x86" | Out-Null
Copy-Item "$out/LeaflinePDF.exe", "$out/LeaflinePDF.exe.config", "$out/Leafline.Core.dll", "LICENSE", "THIRD-PARTY-NOTICES.txt" $dir
# The program is AnyCPU: it runs as 64-bit where it can and picks the matching library, so both must be present.
foreach ($arch in "x64", "x86") { Copy-Item "$out/$arch/pdfium.dll" "$dir/$arch" }
Compress-Archive $dir "dist/$name.zip" -CompressionLevel Optimal
Get-ChildItem dist/*.zip | ForEach-Object { "{0}  {1:N1} MB  {2}" -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_ -Algorithm SHA256).Hash }
