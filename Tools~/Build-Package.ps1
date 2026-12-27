#requires -Version 7.3
param(
    [Parameter(Mandatory)] [ValidatePattern('^[^@\s]+@[^@\s]+\.[^@\s]+$')] [string] $AuthorEmail,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $PreviousListing
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$package = Get-Content -LiteralPath "$root/package.json" -Raw | ConvertFrom-Json -AsHashtable
$id = $package.name
$version = $package.version
if ($id -cne 'org.solris.nenkorori' -or $version -notmatch '^\d+\.\d+\.\d+$' -or !$package.author.name) {
    throw 'Check the package ID, stable version and author name in package.json.'
}
$base = 'https://github.com/Aklva/Nenkorori/releases'
$filename = "$id-$version.zip"
$package.author.email = $AuthorEmail
$package.url = "$base/download/v$version/$filename"

$listing = [ordered]@{
    name = $package.displayName
    id = "$id.vpm"
    url = "$base/latest/download/index.json"
    author = $AuthorEmail
    packages = @{ $id = @{ versions = [ordered]@{} } }
}
if ($PreviousListing) {
    $previous = Get-Content -LiteralPath $PreviousListing -Raw | ConvertFrom-Json -AsHashtable
    $versions = $previous.packages[$id].versions
    if ($previous.id -cne $listing.id -or !$versions.Count) { throw 'Unexpected previous listing.' }
    foreach ($key in $versions.Keys) {
        if ($versions[$key].name -cne $id -or $versions[$key].version -cne $key -or
            [version]$key -ge [version]$version) {
            throw "Invalid release history or version already published: $key"
        }
    }
    $listing.packages[$id].versions = $versions
}

# Include only tracked package files. Fail on new asset types instead of shipping
# downloaded poses, models, development tools or a local Unity project.
$files = git -C $root -c core.quotepath=false ls-files -- Editor Runtime Tests Editor.meta Runtime.meta Tests.meta README.md README.md.meta LICENSE.md LICENSE.md.meta package.json.meta
if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed.' }
foreach ($path in $files) {
    if ($path -notmatch '\.(cs|asmdef|meta|md)$' -and $path -cne 'Runtime/ねんころり.prefab') {
        throw "Unexpected package asset: $path"
    }
    if ($path -notmatch '\.meta$' -and "$path.meta" -cnotin $files) { throw "Missing .meta for $path" }
}
foreach ($path in 'Runtime/ねんころり.prefab','Editor/NenkororiPlugin.cs','LICENSE.md','README.md','package.json.meta') {
    if ($path -cnotin $files) { throw "Missing package file: $path" }
}

$directory = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
$zipPath = Join-Path $directory.FullName $filename
$indexPath = Join-Path $directory.FullName 'index.json'
if ((Test-Path -LiteralPath $zipPath) -or (Test-Path -LiteralPath $indexPath)) {
    throw 'Choose a new output directory for each release.'
}
$zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    foreach ($path in @('package.json') + $files) {
        $entry = $zip.CreateEntry($path)
        $entry.LastWriteTime = [DateTimeOffset]'2000-01-01T00:00:00Z'
        $stream = $entry.Open()
        try {
            $bytes = if ($path -eq 'package.json') {
                ,([Text.Encoding]::UTF8.GetBytes(($package | ConvertTo-Json -Depth 20)))
            } else {
                ,([IO.File]::ReadAllBytes("$root/$path"))
            }
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }

$package.zipSHA256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$listing.packages[$id].versions[$version] = $package
$listing | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $indexPath -Encoding utf8NoBOM
Write-Host "Release v$version  $zipPath  $indexPath"
