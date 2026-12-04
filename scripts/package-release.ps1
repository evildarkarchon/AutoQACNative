<#
.SYNOPSIS
    Publishes, validates, and packages AutoQACNative as a canonical win-x64 self-contained multi-file release zip.

.DESCRIPTION
    Implements the Issue #15 / Issue #38 release packaging pipeline:
      - Publishes src/AutoQACNative.App/AutoQACNative.App.csproj as win-x64 self-contained multi-file ReadyToRun
        (SelfContained=true, PublishSingleFile=false, PublishAot=false, PublishTrimmed=false,
         PublishReadyToRun=true, SatelliteResourceLanguages=en).
      - Renames the Windows apphost executable from AutoQACNative.App.exe to AutoQACNative.exe while keeping
        AutoQACNative.App.dll (preserving Avalonia avares://AutoQACNative.App/* resource resolution).
      - Strips all non-AutoQACNative .pdb files so only AutoQACNative's 4 portable PDBs remain.
      - Bundles LICENSE, README.md, deterministically generated THIRD-PARTY-NOTICES.txt, and
        assets\loot\v0.29\{skyrimse,fallout4}\masterlist.yaml + snapshots.json.
      - Enforces strict pre-zip and post-zip hygiene invariants before writing
        AutoQACNative-v<SemVer>-win-x64.zip and SHA256SUMS.txt.

.PARAMETER Version
    Semantic Version string (e.g. 1.0.0 or 1.0.0-rc.1). A leading 'v' is stripped automatically.

.PARAMETER OutputDir
    Directory where AutoQACNative-v<SemVer>-win-x64.zip and SHA256SUMS.txt are written.
    Defaults to 'artifacts/release'.

.PARAMETER CommitSha
    Optional git commit SHA embedded into AssemblyInformationalVersion (<SemVer>+<shortSha>).
    Defaults to 'git rev-parse HEAD'.

.PARAMETER SkipLicenseAudit
    Skips running scripts/audit-licenses.ps1. Requires -ThirdPartyNoticesPath or an existing
    THIRD-PARTY-NOTICES.txt inside -PublishDir.

.PARAMETER ThirdPartyNoticesPath
    Optional path to an already-generated THIRD-PARTY-NOTICES.txt file.

.PARAMETER SkipPublish
    Skips 'dotnet publish' and packages already-built (or externally signed) binaries from -PublishDir.

.PARAMETER PublishDir
    Directory containing pre-published binaries (required when -SkipPublish is set).

.PARAMETER StagingDir
    Optional directory to hold the staged 'AutoQACNative' folder. When omitted, a temporary folder
    is created and deleted automatically unless -KeepStaging is specified.

.PARAMETER KeepStaging
    Preserves the staging directory after packaging (useful for external code-signing workflows).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Version,

    [string] $OutputDir = 'artifacts/release',

    [string] $CommitSha = '',

    [switch] $SkipLicenseAudit,

    [string] $ThirdPartyNoticesPath = '',

    [switch] $SkipPublish,

    [string] $PublishDir = '',

    [string] $StagingDir = '',

    [switch] $KeepStaging
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (Get-Variable -Name PSNativeCommandUseErrorActionPreference -ErrorAction SilentlyContinue) {
    $PSNativeCommandUseErrorActionPreference = $true
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Reflection.Metadata

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

function Resolve-RepoPath {
    param([string] $PathValue)
    if ([System.IO.Path]::IsPathRooted($PathValue)) {
        return [System.IO.Path]::GetFullPath($PathValue)
    }
    return [System.IO.Path]::GetFullPath((Join-Path $repoRoot $PathValue))
}

function Normalize-SemVer {
    param([string] $RawVersion)
    $trimmed = $RawVersion.Trim()
    if ($trimmed.StartsWith('v', [System.StringComparison]::OrdinalIgnoreCase)) {
        $trimmed = $trimmed.Substring(1)
    }

    if ($trimmed -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*)(?:\.(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*))*)?$') {
        throw "Invalid SemVer version '$RawVersion'. Expected format like '1.0.0' or '1.0.0-rc.1'."
    }

    return $trimmed
}

function Assert-AppHostExecutable {
    param([string] $ExePath)

    if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
        throw "Hygiene check failed: missing executable '$ExePath'."
    }

    $stream = [System.IO.File]::OpenRead($ExePath)
    try {
        $peReader = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $peHeader = $peReader.PEHeaders.PEHeader
            if ($null -eq $peHeader) {
                throw "Hygiene check failed: '$ExePath' does not have a valid PE header."
            }

            # Subsystem 2 == WindowsGui (WinExe)
            if ([int]$peHeader.Subsystem -ne 2) {
                throw "Hygiene check failed: '$ExePath' subsystem is '$($peHeader.Subsystem)' (expected WindowsGui / WinExe)."
            }

            # Verify IMAGE_DLLCHARACTERISTICS_EX_CET_COMPAT (0x1) is cleared for MO2 USVFS compatibility
            $imageDebugTypeExDllCharacteristics = 20
            $cetCompatMask = [uint32]1
            foreach ($entry in $peReader.ReadDebugDirectory()) {
                if ([int]$entry.Type -eq $imageDebugTypeExDllCharacteristics) {
                    $buf = New-Object byte[] 4
                    $stream.Position = $entry.DataPointer
                    $read = $stream.Read($buf, 0, 4)
                    if ($read -lt 4) {
                        throw "Hygiene check failed: truncated Extended DLL Characteristics entry in '$ExePath'."
                    }
                    $characteristics = [System.BitConverter]::ToUInt32($buf, 0)
                    if (($characteristics -band $cetCompatMask) -ne 0) {
                        throw ("Hygiene check failed: '{0}' has IMAGE_DLLCHARACTERISTICS_EX_CET_COMPAT set (0x{1:X8}); expected CetCompat=false for MO2 USVFS compatibility." -f $ExePath, $characteristics)
                    }
                }
            }
        }
        finally {
            $peReader.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Assert-StagingHygiene {
    param(
        [string] $PayloadRoot,
        [string[]] $ExpectedPdbs
    )

    $exePath = Join-Path $PayloadRoot 'AutoQACNative.exe'
    Assert-AppHostExecutable -ExePath $exePath

    $legacyAppExePath = Join-Path $PayloadRoot 'AutoQACNative.App.exe'
    if (Test-Path -LiteralPath $legacyAppExePath) {
        throw "Hygiene check failed: stray 'AutoQACNative.App.exe' must not remain alongside 'AutoQACNative.exe'."
    }

    # Verify exact 4 AutoQACNative portable PDBs and zero others
    $actualPdbs = @(
        Get-ChildItem -LiteralPath $PayloadRoot -Recurse -File -Filter '*.pdb' |
            ForEach-Object { $_.FullName.Substring($PayloadRoot.Length + 1).Replace('\', '/') } |
            Sort-Object
    )
    $expectedSorted = @($ExpectedPdbs | Sort-Object)

    $missingPdbs = @($expectedSorted | Where-Object { $_ -notin $actualPdbs })
    $extraPdbs = @($actualPdbs | Where-Object { $_ -notin $expectedSorted })
    if ($missingPdbs.Count -gt 0 -or $extraPdbs.Count -gt 0) {
        throw ("Hygiene check failed: PDB mismatch. Missing=[{0}], Unexpected=[{1}], Actual=[{2}]." -f ($missingPdbs -join ', '), ($extraPdbs -join ', '), ($actualPdbs -join ', '))
    }

    # Verify NO portable or portable.txt marker anywhere in payload
    $portableMarkers = @(
        Get-ChildItem -LiteralPath $PayloadRoot -Recurse -File |
            Where-Object { $_.Name -ieq 'portable' -or $_.Name -ieq 'portable.txt' }
    )
    if ($portableMarkers.Count -gt 0) {
        $markerList = ($portableMarkers | ForEach-Object { $_.FullName.Substring($PayloadRoot.Length + 1) }) -join ', '
        throw "Hygiene check failed: shipped release archive must omit portable markers, found: $markerList"
    }

    # Verify NO non-'en' satellite locale folders exist
    $topSubdirs = @(Get-ChildItem -LiteralPath $PayloadRoot -Directory)
    foreach ($dir in $topSubdirs) {
        $name = $dir.Name
        if ($name -ieq 'assets' -or $name -ieq 'en') {
            continue
        }

        $hasResourcesDll = @(Get-ChildItem -LiteralPath $dir.FullName -Recurse -File -Filter '*.resources.dll').Count -gt 0
        $looksLikeLocale = $name -match '^[a-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$'
        if ($hasResourcesDll -or $looksLikeLocale) {
            throw "Hygiene check failed: unexpected non-English satellite locale directory '$name' found in publish output (expected SatelliteResourceLanguages=en)."
        }
    }

    # Verify required documentation, legal, and bundled LOOT files exist and are non-empty
    $requiredRelativeFiles = @(
        'LICENSE',
        'THIRD-PARTY-NOTICES.txt',
        'README.md',
        'assets/loot/v0.29/skyrimse/masterlist.yaml',
        'assets/loot/v0.29/fallout4/masterlist.yaml',
        'assets/loot/v0.29/snapshots.json'
    )

    foreach ($rel in $requiredRelativeFiles) {
        $fullPath = Join-Path $PayloadRoot ($rel.Replace('/', [System.IO.Path]::DirectorySeparatorChar))
        if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
            throw "Hygiene check failed: required file missing: '$rel'."
        }
        $item = Get-Item -LiteralPath $fullPath
        if ($item.Length -le 0) {
            throw "Hygiene check failed: required file is empty: '$rel'."
        }
    }
}

$semVer = Normalize-SemVer -RawVersion $Version
if ([string]::IsNullOrWhiteSpace($CommitSha)) {
    $CommitSha = (& git -C $repoRoot rev-parse HEAD).Trim()
}
$CommitSha = $CommitSha.Trim()
if ([string]::IsNullOrWhiteSpace($CommitSha)) {
    throw 'Could not determine git commit SHA. Pass -CommitSha explicitly.'
}
$shortSha = if ($CommitSha.Length -gt 7) { $CommitSha.Substring(0, 7) } else { $CommitSha }
$informationalVersion = "$semVer+$shortSha"

$resolvedOutputDir = Resolve-RepoPath $OutputDir
New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null

$createdTempStaging = $false
if ([string]::IsNullOrWhiteSpace($StagingDir)) {
    $stagingRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("autoqac-stage-" + [System.Guid]::NewGuid().ToString('N'))
    $createdTempStaging = $true
}
else {
    $stagingRoot = Resolve-RepoPath $StagingDir
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}

$payloadDir = Join-Path $stagingRoot 'AutoQACNative'
$expectedPdbs = @(
    'AutoQACNative.App.pdb',
    'AutoQACNative.Core.pdb',
    'AutoQACNative.Games.Skyrim.pdb',
    'AutoQACNative.Games.Fallout4.pdb'
)

$zipFileName = "AutoQACNative-v$semVer-win-x64.zip"
$zipPath = Join-Path $resolvedOutputDir $zipFileName
$checksumsPath = Join-Path $resolvedOutputDir 'SHA256SUMS.txt'

try {
    New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null

    if ($SkipPublish) {
        if ([string]::IsNullOrWhiteSpace($PublishDir)) {
            throw '-PublishDir is required when -SkipPublish is specified.'
        }

        $resolvedPublishDir = Resolve-RepoPath $PublishDir
        if (-not (Test-Path -LiteralPath $resolvedPublishDir -PathType Container)) {
            throw "Publish directory not found: '$resolvedPublishDir'."
        }

        Write-Host "Staging pre-published binaries from '$resolvedPublishDir'..."
        $sourceChildren = Get-ChildItem -LiteralPath $resolvedPublishDir -Force
        foreach ($child in $sourceChildren) {
            Copy-Item -LiteralPath $child.FullName -Destination $payloadDir -Recurse -Force
        }
    }
    else {
        $appProjectPath = Join-Path $repoRoot 'src/AutoQACNative.App/AutoQACNative.App.csproj'
        Write-Host "Publishing AutoQACNative v$semVer ($informationalVersion) for win-x64..."
        & dotnet publish $appProjectPath `
            -c Release `
            -r win-x64 `
            -p:SelfContained=true `
            -p:PublishSingleFile=false `
            -p:PublishAot=false `
            -p:PublishTrimmed=false `
            -p:PublishReadyToRun=true `
            -p:SatelliteResourceLanguages=en `
            -p:Version=$semVer `
            -p:InformationalVersion=$informationalVersion `
            -p:IncludeSourceRevisionInInformationalVersion=false `
            -p:Product=AutoQACNative `
            -o $payloadDir
    }

    # Rename native apphost AutoQACNative.App.exe -> AutoQACNative.exe (preserving AutoQACNative.App.dll)
    $builtAppExe = Join-Path $payloadDir 'AutoQACNative.App.exe'
    $canonicalExe = Join-Path $payloadDir 'AutoQACNative.exe'
    if (Test-Path -LiteralPath $builtAppExe -PathType Leaf) {
        if (Test-Path -LiteralPath $canonicalExe -PathType Leaf) {
            Remove-Item -LiteralPath $builtAppExe -Force
        }
        else {
            Move-Item -LiteralPath $builtAppExe -Destination $canonicalExe -Force
        }
    }

    # Strip all non-AutoQACNative PDB files
    $allPdbs = @(Get-ChildItem -LiteralPath $payloadDir -Recurse -File -Filter '*.pdb')
    $strippedPdbs = @()
    foreach ($pdb in $allPdbs) {
        $relPdb = $pdb.FullName.Substring($payloadDir.Length + 1).Replace('\', '/')
        if ($relPdb -notin $expectedPdbs) {
            Remove-Item -LiteralPath $pdb.FullName -Force
            $strippedPdbs += $relPdb
        }
    }
    if ($strippedPdbs.Count -gt 0) {
        Write-Host ("Stripped {0} non-AutoQACNative PDB(s): {1}" -f $strippedPdbs.Count, ($strippedPdbs -join ', '))
    }

    # Copy LICENSE and README.md from repository root
    foreach ($rootDoc in @('LICENSE', 'README.md')) {
        $srcDoc = Join-Path $repoRoot $rootDoc
        $dstDoc = Join-Path $payloadDir $rootDoc
        if (Test-Path -LiteralPath $srcDoc -PathType Leaf) {
            Copy-Item -LiteralPath $srcDoc -Destination $dstDoc -Force
        }
        elseif (-not (Test-Path -LiteralPath $dstDoc -PathType Leaf)) {
            throw "Required root file '$rootDoc' not found at '$srcDoc'."
        }
    }

    # Populate THIRD-PARTY-NOTICES.txt
    $dstNotices = Join-Path $payloadDir 'THIRD-PARTY-NOTICES.txt'
    if (-not [string]::IsNullOrWhiteSpace($ThirdPartyNoticesPath)) {
        $resolvedNotices = Resolve-RepoPath $ThirdPartyNoticesPath
        if (-not (Test-Path -LiteralPath $resolvedNotices -PathType Leaf)) {
            throw "Specified -ThirdPartyNoticesPath not found: '$resolvedNotices'."
        }
        if (-not [string]::Equals($resolvedNotices, $dstNotices, [System.StringComparison]::OrdinalIgnoreCase)) {
            Copy-Item -LiteralPath $resolvedNotices -Destination $dstNotices -Force
        }
    }
    elseif ($SkipLicenseAudit) {
        if (-not (Test-Path -LiteralPath $dstNotices -PathType Leaf)) {
            throw "-SkipLicenseAudit was specified, but no THIRD-PARTY-NOTICES.txt was found at '$dstNotices'. Provide -ThirdPartyNoticesPath."
        }
    }
    else {
        $auditScript = Join-Path $repoRoot 'scripts/audit-licenses.ps1'
        if (-not (Test-Path -LiteralPath $auditScript -PathType Leaf)) {
            throw "License audit script not found at '$auditScript'."
        }

        Write-Host 'Running GPL-3.0-only license audit & generating THIRD-PARTY-NOTICES.txt...'
        & pwsh -NoProfile -File $auditScript -OutputPath $dstNotices
    }

    # Enforce all pre-zip hygiene checks
    Write-Host 'Verifying release payload hygiene...'
    Assert-StagingHygiene -PayloadRoot $payloadDir -ExpectedPdbs $expectedPdbs

    # Create deterministic single-root AutoQACNative/ zip archive
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    Write-Host "Creating release archive '$zipPath'..."
    $filesToPack = @(
        Get-ChildItem -LiteralPath $payloadDir -Recurse -File |
            Sort-Object { $_.FullName.Substring($payloadDir.Length + 1).Replace('\', '/') }
    )

    $zipStream = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::ReadWrite)
    try {
        $archive = [System.IO.Compression.ZipArchive]::new($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            foreach ($file in $filesToPack) {
                $relPath = $file.FullName.Substring($payloadDir.Length + 1).Replace('\', '/')
                $entryName = "AutoQACNative/$relPath"
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive,
                    $file.FullName,
                    $entryName,
                    [System.IO.Compression.CompressionLevel]::Optimal
                )
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $zipStream.Dispose()
    }

    # Post-zip structural verification
    $readArchive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $entryNames = @($readArchive.Entries | ForEach-Object { $_.FullName })
        if ($entryNames.Count -eq 0) {
            throw 'Post-zip check failed: archive is empty.'
        }

        $outsideRoot = @($entryNames | Where-Object { -not $_.StartsWith('AutoQACNative/', [System.StringComparison]::Ordinal) })
        if ($outsideRoot.Count -gt 0) {
            throw ("Post-zip check failed: found entries outside single root 'AutoQACNative/': {0}" -f ($outsideRoot -join ', '))
        }

        $zipPdbs = @($entryNames | Where-Object { $_.EndsWith('.pdb', [System.StringComparison]::OrdinalIgnoreCase) } | Sort-Object)
        $expectedZipPdbs = @($expectedPdbs | ForEach-Object { "AutoQACNative/$_" } | Sort-Object)
        if (($zipPdbs -join '|') -ne ($expectedZipPdbs -join '|')) {
            throw ("Post-zip check failed: unexpected PDB entries in zip. Actual=[{0}], Expected=[{1}]." -f ($zipPdbs -join ', '), ($expectedZipPdbs -join ', '))
        }
    }
    finally {
        $readArchive.Dispose()
    }

    # Generate SHA256SUMS.txt in standard sha256sum format (UTF-8 no-BOM, LF)
    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumLine = "$hash  $zipFileName`n"
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($checksumsPath, $checksumLine, $utf8NoBom)

    Write-Host "Packaged: $zipPath ($($filesToPack.Count) files)"
    Write-Host "SHA256:   $hash  $zipFileName"
    Write-Host "Checksums written to: $checksumsPath"
}
finally {
    if ($createdTempStaging -and -not $KeepStaging -and (Test-Path -LiteralPath $stagingRoot)) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}
