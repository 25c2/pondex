
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$ArchivePath,
    [string]$AssetsPath = "$PSScriptRoot/../../src/pondex/obj/project.assets.json",
    [string]$ExpectedRuntime = ([xml](Get-Content -LiteralPath "$PSScriptRoot/../../Directory.Build.props" -Raw)).Project.PropertyGroup.RuntimeFrameworkVersion
)

$ErrorActionPreference = 'Stop'
if ($ExpectedRuntime -notmatch '^\d+\.\d+\.\d+$') { throw 'ExpectedRuntime must specify an exact version.' }

$publish = Get-Item -LiteralPath $PublishDirectory -Force
$archive = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArchivePath)
$pendingArchive = "$archive.pending"
$smokeDirectory = "$archive.smoke"
$checksumPath = "$archive.sha256"
$inventoryPath = "$archive.inventory.tsv"
$publishPrefix = $publish.FullName.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
if (-not $publish.PSIsContainer -or $archive.StartsWith($publishPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The archive must be outside the publish directory.'
}
foreach ($directory in $publish, (Get-Item -LiteralPath (Split-Path -Parent $archive))) {
    for ($parent = $directory; $null -ne $parent; $parent = $parent.Parent) {
        if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Reparse point in package paths: $($parent.FullName)"
        }
    }
}
foreach ($output in $archive, $pendingArchive, $smokeDirectory, $checksumPath, $inventoryPath) {
    if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }
}

$required = @(
    'pondex.exe', 'pondex.dll', 'pondex.deps.json', 'pondex.runtimeconfig.json',
    'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'System.Private.CoreLib.dll', 'System.Windows.Forms.dll',
    'README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'DOTNET_LICENSE.txt', 'DOTNET_THIRD_PARTY_NOTICES.txt',
    'docs/usage.md'
)
$allowedRootFiles = $required + 'createdump.exe'
$sourceFiles = @{}
$directories = [Collections.Generic.Queue[IO.DirectoryInfo]]::new()
$directories.Enqueue($publish)
while ($directories.Count -gt 0) {
    $directory = $directories.Dequeue()
    foreach ($item in Get-ChildItem -LiteralPath $directory.FullName -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Reparse point in package content: $($item.FullName)"
        }
        $relative = $item.FullName.Substring($publishPrefix.Length).Replace('\', '/')
        if ($item.PSIsContainer) {
            if (($relative -cne 'docs' -and $relative -notmatch '^[a-z]{2,3}(?:-[a-z0-9]{2,8})*$') -or
                $relative -in 'bin', 'obj', 'tmp', 'sdk', 'src') {
                throw "Unexpected publish directory: $relative"
            }
            $directories.Enqueue($item)
            continue
        }
        if ($relative -cnotin $allowedRootFiles -and
            $relative -notmatch '^(?:[a-z0-9_.-]+\.dll|[a-z]{2,3}(?:-[a-z0-9]{2,8})*/[a-z0-9_.-]+\.resources\.dll)$') {
            throw "Unexpected publish file: $relative"
        }
        if ($sourceFiles.ContainsKey($relative)) { throw "Duplicate publish file: $relative" }
        $sourceFiles[$relative] = $item.FullName
    }
}
foreach ($name in $required) {
    if (-not $sourceFiles.ContainsKey($name)) { throw "Required publish file missing: $name" }
}


$dependencies = Get-Content -LiteralPath $sourceFiles['pondex.deps.json'] -Raw | ConvertFrom-Json
$targetName = [string]$dependencies.runtimeTarget.name
if ($targetName -cnotmatch '/win-x64$') { throw 'The application dependency manifest is not for win-x64.' }
$target = $dependencies.targets.PSObject.Properties[$targetName].Value
if ($null -eq $target) { throw 'The dependency manifest does not declare the win-x64 target.' }
$expectedAssets = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($library in $target.PSObject.Properties) {
    foreach ($section in 'runtime', 'native', 'resources', 'runtimeTargets') {
        foreach ($asset in $library.Value.$section.PSObject.Properties) {
            $leaf = ($asset.Name -split '/')[-1]
            if ($leaf -eq '_._') { continue }
            if ($section -eq 'runtimeTargets' -and $asset.Value.rid -ne 'win-x64') { continue }
            if ($section -eq 'resources' -or ($section -eq 'runtimeTargets' -and $asset.Value.assetType -eq 'resources')) {
                $culture = $asset.Value.locale
                if (-not $culture) { $culture = ($asset.Name -split '/')[-2] }
                $null = $expectedAssets.Add("$culture/$leaf")
            }
            else { $null = $expectedAssets.Add($leaf) }
        }
    }
}
if ($expectedAssets.Count -eq 0) { throw 'The win-x64 dependency target declares no assets.' }

# WinForms satellites supplied by the SDK are not listed in pondex.deps.json.
# Resolve them from the restored runtime pack and include only those for the assemblies selected above.
$restore = Get-Content -LiteralPath $AssetsPath -Raw | ConvertFrom-Json
$desktopProfiles = @(
    foreach ($framework in $restore.project.frameworks.PSObject.Properties) {
        foreach ($reference in $framework.Value.frameworkReferences.PSObject.Properties) {
            switch ($reference.Name) {
                'Microsoft.WindowsDesktop.App.WindowsForms' { 'WindowsForms' }
                'Microsoft.WindowsDesktop.App.WPF' { 'WPF' }
                'Microsoft.WindowsDesktop.App' { 'WindowsForms'; 'WPF' }
            }
        }
    }
)
if ($desktopProfiles.Count -eq 0) { throw 'The restore manifest does not declare the Windows Desktop profile.' }
$desktopPack = "microsoft.windowsdesktop.app.runtime.win-x64/$ExpectedRuntime/data/RuntimeList.xml"
$runtimeList = $null
foreach ($folder in $restore.packageFolders.PSObject.Properties.Name) {
    $candidate = Join-Path $folder $desktopPack
    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
        $runtimeList = [xml](Get-Content -LiteralPath $candidate -Raw)
        break
    }
}
if ($null -eq $runtimeList) { throw "Restored Windows Desktop runtime pack manifest missing: $desktopPack" }
foreach ($file in $runtimeList.FileList.File) {
    if ($file.Type -ne 'Resources' -or
        ($file.Profile -and -not @($file.Profile -split ';' | Where-Object { $_ -in $desktopProfiles }).Count)) {
        continue
    }
    $leaf = ($file.Path -split '/')[-1]
    if ($expectedAssets.Contains($leaf.Replace('.resources.dll', '.dll'))) {
        $null = $expectedAssets.Add("$($file.Culture)/$leaf")
    }
}
foreach ($asset in $expectedAssets) {
    if (-not $sourceFiles.ContainsKey($asset)) { throw "Missing declared dependency asset: $asset" }
}
foreach ($file in $sourceFiles.Keys) {
    if ($file -cnotin $allowedRootFiles -and -not $expectedAssets.Contains($file)) {
        throw "Unexpected undeclared publish asset: $file"
    }
}

$notice = Get-Content -LiteralPath $sourceFiles['THIRD_PARTY_NOTICES.md'] -Raw -Encoding UTF8
$expectedNotice = '(?m)^\|\s*\.NET Runtime / Windows Desktop Runtime\s*\|\s*' + [regex]::Escape($ExpectedRuntime) + '\s*\|'
if ($notice -cnotmatch $expectedNotice) { throw "Third-party notice does not declare .NET runtime $ExpectedRuntime." }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($publish.FullName, $pendingArchive, [IO.Compression.CompressionLevel]::Optimal, $false)
$entries = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$zip = [IO.Compression.ZipFile]::OpenRead($pendingArchive)
try {
    foreach ($entry in $zip.Entries) {
        $name = $entry.FullName.Replace('\', '/')
        if (-not $sourceFiles.ContainsKey($name) -or -not $entries.Add($name)) {
            throw "Unexpected or duplicate ZIP entry: $name"
        }
    }
    if ($entries.Count -ne $sourceFiles.Count) { throw 'ZIP inventory differs from the publish directory.' }
}
finally { $zip.Dispose() }

$archiveHash = (Get-FileHash -LiteralPath $pendingArchive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.Compression.ZipFile]::ExtractToDirectory($pendingArchive, $smokeDirectory)
$inventory = foreach ($name in $entries | Sort-Object) {
    $sourceHash = (Get-FileHash -LiteralPath $sourceFiles[$name] -Algorithm SHA256).Hash.ToLowerInvariant()
    $extractedHash = (Get-FileHash -LiteralPath (Join-Path $smokeDirectory $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sourceHash -cne $extractedHash) { throw "Extracted file content differs: $name" }
    "$extractedHash" + [char]9 + $name
}

$runtimeConfig = Get-Content -LiteralPath (Join-Path $smokeDirectory 'pondex.runtimeconfig.json') -Raw | ConvertFrom-Json
$dependencies = Get-Content -LiteralPath (Join-Path $smokeDirectory 'pondex.deps.json') -Raw | ConvertFrom-Json
if ([string]$dependencies.runtimeTarget.name -cnotmatch '/win-x64$') {
    throw 'The extracted application dependency manifest is not for win-x64.'
}
foreach ($framework in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
    $included = @($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object { $_.name -ceq $framework })
    if ($included.Count -ne 1 -or $included[0].version -cne $ExpectedRuntime -or
        "runtimepack.$framework.Runtime.win-x64/$ExpectedRuntime" -cnotin $dependencies.libraries.PSObject.Properties.Name) {
        throw "Expected self-contained $framework $ExpectedRuntime in both manifests."
    }
}
$versionPattern = '^' + [regex]::Escape($ExpectedRuntime) + '(?:$|[+ -])'
foreach ($name in 'hostfxr.dll', 'System.Private.CoreLib.dll', 'System.Windows.Forms.dll') {
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $smokeDirectory $name)).ProductVersion
    if ($version -cnotmatch $versionPattern) { throw "Unexpected product version for $name ($version)" }
    Write-Host "$name $version"
}

$core = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $smokeDirectory 'System.Private.CoreLib.dll'))
foreach ($name in 'coreclr.dll', 'hostpolicy.dll', 'hostfxr.dll') {
    $native = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $smokeDirectory $name))
    if ($native.FileMajorPart -ne $core.FileMajorPart -or $native.FileMinorPart -ne $core.FileMinorPart -or
        $native.FileBuildPart -ne $core.FileBuildPart -or $native.FilePrivatePart -ne $core.FilePrivatePart) {
        throw "Runtime binary build does not match System.Private.CoreLib.dll: $name"
    }
}

$executable = Join-Path $smokeDirectory 'pondex.exe'
$process = Start-Process -FilePath $executable -WorkingDirectory $smokeDirectory -ArgumentList '--smoke-test' -WindowStyle Hidden -PassThru
try {
    if (-not $process.WaitForExit(60000)) {
        $process.Kill()
        throw 'Extracted release smoke test timed out after 60 seconds.'
    }
    if ($process.ExitCode -ne 0) { throw "Extracted release smoke test failed ($($process.ExitCode))." }
}
finally { $process.Dispose() }

if ((Get-FileHash -LiteralPath $pendingArchive -Algorithm SHA256).Hash.ToLowerInvariant() -cne $archiveHash) {
    throw 'ZIP checksum changed during smoke testing.'
}
$encoding = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllLines($inventoryPath, [string[]]$inventory, $encoding)
[IO.File]::Move($pendingArchive, $archive)
[IO.File]::WriteAllText($checksumPath, "$archiveHash *$(Split-Path -Leaf $archive)" + [char]10, $encoding)
Write-Host "Validated $($entries.Count) files, win-x64 runtime $ExpectedRuntime, smoke exit 0, SHA-256 $archiveHash."

