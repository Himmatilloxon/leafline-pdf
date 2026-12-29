# Builds the portable release archives in dist\ (one per processor type).
param([string]$Version = "1.0.0")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
dotnet build src/Leafline.App -c Release "-p:Version=$Version" -v q --nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$out = "src/Leafline.App/bin/Release/net48"
New-Item -ItemType Directory -Force dist | Out-Null
foreach ($arch in "x64", "x86") {
    $name = "LeaflinePDF-$Version-$arch"; $dir = "dist/$name"
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Force "$dir/$arch" | Out-Null
    Copy-Item "$out/LeaflinePDF.exe", "$out/LeaflinePDF.exe.config", "$out/Leafline.Core.dll", "LICENSE", "THIRD-PARTY-NOTICES.txt" $dir
    Copy-Item "$out/$arch/pdfium.dll" "$dir/$arch"
    if (Test-Path "dist/$name.zip") { Remove-Item "dist/$name.zip" -Force }
    Compress-Archive "$dir/*" "dist/$name.zip" -CompressionLevel Optimal
}
Get-ChildItem dist/*.zip | ForEach-Object { "{0}  {1:N1} MB  {2}" -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_ -Algorithm SHA256).Hash }
