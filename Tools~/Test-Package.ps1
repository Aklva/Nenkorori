#requires -Version 7.3
param([Parameter(Mandatory)] [string] $Directory)

$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath "$PSScriptRoot/../package.json" -Raw | ConvertFrom-Json -AsHashtable
$listing = Get-Content -LiteralPath "$Directory/index.json" -Raw | ConvertFrom-Json -AsHashtable
$id = $source.name
$version = $source.version
$entry = $listing.packages[$id].versions[$version]
$zipPath = (Resolve-Path -LiteralPath "$Directory/$id-$version.zip").ProviderPath
if (!$entry.zipSHA256 -or $entry.zipSHA256 -ne (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash) {
    throw 'Listing checksum does not match the release ZIP.'
}
$archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $files = $archive.Entries.FullName
    foreach ($file in 'package.json','Runtime/ねんころり.prefab','Tests/Editor/AvatarBuildTests.cs','Editor/NenkororiPlugin.cs') {
        if ($file -cnotin $files -or "$file.meta" -cnotin $files) { throw "Missing archive entry: $file" }
    }
    if ($files -match '(^[./]|\\|\.anim$|\.fbx$|^Tools~|/Packages/)') { throw 'Unexpected archive content.' }
    $reader = [IO.StreamReader]::new($archive.GetEntry('package.json').Open())
    try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable }
    finally { $reader.Dispose() }
} finally { $archive.Dispose() }

$entry.Remove('zipSHA256')
$source.author.email = $listing.author
$source.url = "https://github.com/Aklva/Nenkorori/releases/download/v$version/$id-$version.zip"
$expected = $source | ConvertTo-Json -Depth 20 -Compress
if (!$listing.author -or $listing.url -cne 'https://github.com/Aklva/Nenkorori/releases/latest/download/index.json' -or
    ($entry | ConvertTo-Json -Depth 20 -Compress) -cne $expected -or
    ($manifest | ConvertTo-Json -Depth 20 -Compress) -cne $expected) {
    throw 'Source, ZIP and listing manifests disagree.'
}
Write-Host "Verified $id $version ($($files.Count) files)"
