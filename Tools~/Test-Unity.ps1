#requires -Version 7.3
param(
    [Parameter(Mandatory)] [string] $Directory,
    [Parameter(Mandatory)] [string] $Workspace,
    [Parameter(Mandatory)] [string] $Unity,
    [switch] $Offline
)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Test-Package.ps1" -Directory $Directory
$package = Get-Content -LiteralPath "$PSScriptRoot/../package.json" -Raw | ConvertFrom-Json -AsHashtable
$zip = (Resolve-Path -LiteralPath "$Directory/$($package.name)-$($package.version).zip").ProviderPath
$editor = (Resolve-Path -LiteralPath $Unity).ProviderPath
$work = (New-Item -ItemType Directory -Path $Workspace).FullName
$minimum = @{}
$upper = @{}
foreach ($item in $package.vpmDependencies.GetEnumerator()) {
    if ($item.Value -match '^\^([1-9]\d*)\.(\d+)\.(\d+)$') {
        $minimum[$item.Key] = $item.Value.Substring(1)
        $upper[$item.Key] = "$([int]$Matches[1] + 1).0.0"
    } elseif ($item.Value -match '^>=(\d+\.\d+\.\d+) <(\d+\.\d+\.\d+)$') {
        $minimum[$item.Key] = $Matches[1]
        $upper[$item.Key] = $Matches[2]
    } else { throw "Unsupported test range: $($item.Value)" }
}

foreach ($mode in 'Minimum','Resolved') {
    $project = Join-Path $work $mode
    $packages = Join-Path $project 'Packages'
    New-Item -ItemType Directory -Path "$project/Assets","$project/ProjectSettings",$packages | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot/manifest.json" -Destination $packages
    Set-Content -LiteralPath "$project/ProjectSettings/ProjectVersion.txt" -Value 'm_EditorVersion: 2022.3.22f1'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, "$packages/$($package.name)")
    if ($mode -eq 'Minimum') {
        # Lock only this disposable project. The Avatars SDK pins Base to its own version.
        $locked = @{}
        foreach ($id in $minimum.Keys) { $locked[$id] = @{ version = $minimum[$id]; dependencies = @{} } }
        $locked['com.vrchat.base'] = $locked['com.vrchat.avatars']
        @{ dependencies = @{}; locked = $locked } | ConvertTo-Json -Depth 6 |
            Set-Content -LiteralPath "$packages/vpm-manifest.json"
    }
    $options = @('resolve', '--project', $project)
    if ($Offline) { $options += '--offline' }
    $resolution = vrc-get @options 2>&1
    $resolution | Set-Content -LiteralPath "$work/$mode-resolve.log"
    if ($LASTEXITCODE -or $resolution -match 'conflict') { throw "Check $mode-resolve.log for VPM errors." }
    $versions = [ordered]@{}
    foreach ($id in $minimum.Keys) {
        $installed = (Get-Content -LiteralPath "$packages/$id/package.json" -Raw | ConvertFrom-Json).version
        if (($mode -eq 'Minimum' -and $installed -ne $minimum[$id]) -or
            [version]$installed -lt [version]$minimum[$id] -or [version]$installed -ge [version]$upper[$id]) {
            throw "$mode installed unexpected $id $installed"
        }
        $versions[$id] = $installed
    }
    $versions | ConvertTo-Json | Set-Content -LiteralPath "$work/$mode-versions.json"
    $xml = "$work/$mode.xml"
    $arguments = @('-batchmode','-nographics','-projectPath',('"{0}"' -f $project),
        '-runTests','-testPlatform','EditMode','-assemblyNames','Solris.Nenkorori.Tests',
        '-testResults',('"{0}"' -f $xml),'-logFile',('"{0}"' -f "$work/$mode.log"))
    $process = Start-Process -FilePath $editor -ArgumentList $arguments -WorkingDirectory $project -WindowStyle Hidden -PassThru
    $process.WaitForExit()
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $xml)) { throw "Unity failed. See $mode.log and $mode.xml." }
    [xml]$results = Get-Content -LiteralPath $xml -Raw
    $run = $results.'test-run'
    if ($run.result -ne 'Passed' -or [int]$run.passed -eq 0 -or [int]$run.passed -ne [int]$run.total -or
        !$results.SelectSingleNode('//test-suite[@name="AvatarBuildTests"]')) {
        throw "Missing or failed EditMode tests. See $mode.xml."
    }
    Write-Host "$mode passed $($run.passed) EditMode tests."
}
