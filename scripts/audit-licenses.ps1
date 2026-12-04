#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Audits AutoQACNative runtime dependencies for GPL-3.0-only license compatibility
    and deterministically generates THIRD-PARTY-NOTICES.txt.

.DESCRIPTION
    Inspects the resolved NuGet runtime dependency graph (project.assets.json) for
    AutoQACNative.App and the bundled LOOT masterlist snapshot metadata (snapshots.json).
    Enforces a strict GPL-3.0-only compatibility allowlist across all direct and transitive
    runtime packages, parses SPDX license expressions (including compound AND/OR/WITH
    expressions), verifies version-pinned audited overrides (including SHA-256 checks for
    bundled license files), and fails with exit code 1 if any dependency carries an
    incompatible, unrecognized, or missing license.

.PARAMETER ProjectPath
    Path to the .csproj to restore and audit. Defaults to src/AutoQACNative.App/AutoQACNative.App.csproj.

.PARAMETER RuntimeIdentifier
    Target runtime identifier to restore and inspect. Defaults to win-x64.

.PARAMETER TargetFramework
    Target framework moniker to inspect in project.assets.json. Defaults to net10.0.

.PARAMETER SnapshotsPath
    Path to bundled LOOT masterlist snapshots metadata JSON. Defaults to assets/loot/v0.29/snapshots.json.

.PARAMETER OutputPath
    Optional file path where the deterministic THIRD-PARTY-NOTICES.txt will be written
    (UTF-8 without BOM, LF line endings, zero wall-clock timestamps).

.PARAMETER CheckPath
    Optional path to an existing THIRD-PARTY-NOTICES.txt. Fails with exit code 1 if the file
    does not exist or does not match the generated notices byte-for-byte.

.PARAMETER SkipRestore
    Skips running 'dotnet restore' before reading project.assets.json.

.PARAMETER AssetsJsonPath
    Optional explicit path to a project.assets.json file (bypasses dotnet restore;
    intended for isolated test fixtures).

.PARAMETER NuGetPackagesPath
    Optional override list of NuGet global package cache directories to inspect for .nuspec
    and license files.

.PARAMETER Quiet
    Suppresses informational progress output (errors and violations are still emitted).

.EXAMPLE
    pwsh -NoProfile -File scripts/audit-licenses.ps1 -OutputPath artifacts/THIRD-PARTY-NOTICES.txt
#>

[CmdletBinding()]
param(
    [string]$ProjectPath = 'src/AutoQACNative.App/AutoQACNative.App.csproj',
    [string]$RuntimeIdentifier = 'win-x64',
    [string]$TargetFramework = 'net10.0',
    [string]$SnapshotsPath = 'assets/loot/v0.29/snapshots.json',
    [string]$OutputPath = '',
    [string]$CheckPath = '',
    [switch]$SkipRestore,
    [string]$AssetsJsonPath = '',
    [string[]]$NuGetPackagesPath = @(),
    [switch]$Quiet
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$script:RepoUrl = 'https://github.com/evildarkarchon/AutoQACNative'

# -----------------------------------------------------------------------------
# GPL-3.0-only compatibility policy (FSF-verified allowlist)
# -----------------------------------------------------------------------------
# Explicitly excludes GPL-3.0-only-incompatible licenses such as:
#   GPL-2.0-only, LGPL-2.1-only, Apache-1.0, Apache-1.1, BSD-4-Clause, MS-PL,
#   CDDL-1.0, EPL-1.0, EPL-2.0, AGPL-3.0-only, CC-BY-NC-*, JSON, SSPL-*, BSL-1.1, BUSL-1.1.
$script:CompatibleSpdxLicenses = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@(
        'MIT',
        'MIT-0',
        'BSD-2-Clause',
        'BSD-3-Clause',
        'BSD-3-Clause-Clear',
        'ISC',
        'CC0-1.0',
        'Unlicense',
        '0BSD',
        'Zlib',
        'WTFPL',
        'Apache-2.0',
        'MPL-2.0',
        'LGPL-2.1-or-later',
        'LGPL-3.0-only',
        'LGPL-3.0-or-later',
        'GPL-2.0-or-later',
        'GPL-3.0-only',
        'GPL-3.0-or-later'
    ),
    [System.StringComparer]::Ordinal
)

# Deprecated SPDX '+' suffix aliases mapped to their canonical SPDX 2.x IDs.
$script:DeprecatedSpdxAliases = @{
    'GPL-2.0+'  = 'GPL-2.0-or-later'
    'GPL-3.0+'  = 'GPL-3.0-or-later'
    'LGPL-2.1+' = 'LGPL-2.1-or-later'
    'LGPL-3.0+' = 'LGPL-3.0-or-later'
}

# Audited SPDX exceptions that relax (never tighten) an allowlisted base license
# while preserving GPL-3.0-only compatibility.
$script:CompatibleSpdxExceptions = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@(
        'LLVM-exception',
        'Classpath-exception-2.0',
        'GCC-exception-3.1',
        'Font-exception-2.0',
        'Bison-exception-2.2',
        'Autoconf-exception-3.0',
        'Universal-FOSS-exception-1.0'
    ),
    [System.StringComparer]::Ordinal
)

# Well-known canonical license URLs (never arbitrary project URLs).
$script:CanonicalLicenseUrlMap = @{
    'https://licenses.nuget.org/MIT'                                   = 'MIT'
    'https://licenses.nuget.org/Apache-2.0'                            = 'Apache-2.0'
    'https://licenses.nuget.org/BSD-2-Clause'                          = 'BSD-2-Clause'
    'https://licenses.nuget.org/BSD-3-Clause'                          = 'BSD-3-Clause'
    'https://licenses.nuget.org/ISC'                                   = 'ISC'
    'https://licenses.nuget.org/CC0-1.0'                               = 'CC0-1.0'
    'https://licenses.nuget.org/Unlicense'                             = 'Unlicense'
    'https://licenses.nuget.org/0BSD'                                  = '0BSD'
    'https://licenses.nuget.org/Zlib'                                  = 'Zlib'
    'https://licenses.nuget.org/MPL-2.0'                               = 'MPL-2.0'
    'https://licenses.nuget.org/LGPL-2.1-or-later'                     = 'LGPL-2.1-or-later'
    'https://licenses.nuget.org/LGPL-3.0-only'                         = 'LGPL-3.0-only'
    'https://licenses.nuget.org/LGPL-3.0-or-later'                     = 'LGPL-3.0-or-later'
    'https://licenses.nuget.org/GPL-2.0-or-later'                      = 'GPL-2.0-or-later'
    'https://licenses.nuget.org/GPL-3.0-only'                          = 'GPL-3.0-only'
    'https://licenses.nuget.org/GPL-3.0-or-later'                      = 'GPL-3.0-or-later'
    'https://opensource.org/licenses/MIT'                              = 'MIT'
    'http://opensource.org/licenses/MIT'                               = 'MIT'
    'https://opensource.org/licenses/Apache-2.0'                       = 'Apache-2.0'
    'https://www.apache.org/licenses/LICENSE-2.0'                      = 'Apache-2.0'
    'http://www.apache.org/licenses/LICENSE-2.0'                       = 'Apache-2.0'
    'https://www.apache.org/licenses/LICENSE-2.0.txt'                  = 'Apache-2.0'
    'https://opensource.org/licenses/BSD-2-Clause'                     = 'BSD-2-Clause'
    'https://opensource.org/licenses/BSD-3-Clause'                     = 'BSD-3-Clause'
    'https://opensource.org/licenses/ISC'                              = 'ISC'
    'https://www.gnu.org/licenses/gpl-3.0.txt'                         = 'GPL-3.0-only'
    'https://www.gnu.org/licenses/gpl-3.0.en.html'                     = 'GPL-3.0-only'
    'https://www.gnu.org/licenses/lgpl-3.0.txt'                        = 'LGPL-3.0-only'
    'https://creativecommons.org/publicdomain/zero/1.0/'               = 'CC0-1.0'
    'https://raw.githubusercontent.com/dotnet/runtime/main/LICENSE.TXT' = 'MIT'
}

# Tightly scoped, version-pinned overrides ONLY for packages in the resolved
# AutoQACNative.App runtime dependency graph whose .nuspec genuinely lacks a
# standard SPDX <license type="expression">.
# Bumping any package version requires either upstream SPDX metadata or an
# explicit re-audit of the new version.
$script:AuditedPackageOverrides = @{
    'Avalonia.Angle.Windows.Natives/2.1.27548.20260419' = @{
        LicenseExpression       = 'BSD-3-Clause'
        ExpectedLicenseFile     = 'LICENSE'
        ExpectedLicenseFileHash = 'bf4da21bd20bcfb5b60b7ecc67fa864a79be049e21d6178076887f178dd6c71a'
        VerificationSource      = 'Bundled LICENSE file (The ANGLE Project Authors, BSD-3-Clause)'
        ProjectUrlFallback      = 'https://github.com/AvaloniaUI/angle'
        EmbedLicenseFileNotice  = $true
    }
    'Reloaded.Memory/9.4.2' = @{
        LicenseExpression       = 'GPL-3.0-only AND MIT'
        ExpectedLicenseFile     = 'LICENSE.md'
        ExpectedLicenseFileHash = 'de1400e9163505bffb3cdaee1fe8a9a66fc3991eba9e5a2ab7f179eb7428dd52'
        VerificationSource      = 'Bundled LICENSE.md file (GPL-3.0-only; Microsoft Community Toolkit portions under MIT)'
        ProjectUrlFallback      = 'https://github.com/Reloaded-Project/Reloaded.Memory'
        EmbedLicenseFileNotice  = $false
    }
    'K4os.Compression.LZ4/1.3.8' = @{
        LicenseExpression  = 'MIT'
        ExpectedLicenseUrl = 'https://github.com/MiloszKrajewski/K4os.Compression.LZ4/blob/master/LICENSE?raw=true'
        VerificationSource = 'https://github.com/MiloszKrajewski/K4os.Compression.LZ4/blob/master/LICENSE (MIT License, Copyright (c) 2017 Milosz Krajewski)'
        ProjectUrlFallback = 'https://github.com/MiloszKrajewski/K4os.Compression.LZ4'
    }
    'K4os.Compression.LZ4.Streams/1.3.8' = @{
        LicenseExpression  = 'MIT'
        ExpectedLicenseUrl = 'https://github.com/MiloszKrajewski/K4os.Compression.LZ4/blob/master/LICENSE?raw=true'
        VerificationSource = 'https://github.com/MiloszKrajewski/K4os.Compression.LZ4/blob/master/LICENSE (MIT License, Copyright (c) 2017 Milosz Krajewski)'
        ProjectUrlFallback = 'https://github.com/MiloszKrajewski/K4os.Compression.LZ4'
    }
    'K4os.Hash.xxHash/1.0.8' = @{
        LicenseExpression  = 'MIT'
        ExpectedLicenseUrl = 'https://raw.githubusercontent.com/MiloszKrajewski/K4os.Hash.xxHash/master/LICENSE'
        VerificationSource = 'https://github.com/MiloszKrajewski/K4os.Hash.xxHash/blob/master/LICENSE (MIT License, Copyright (c) 2017 Milosz Krajewski)'
        ProjectUrlFallback = 'https://github.com/MiloszKrajewski/K4os.Hash.xxHash'
    }
    'OneOf/3.0.271' = @{
        LicenseExpression  = 'MIT'
        ExpectedLicenseUrl = 'https://github.com/mcintyre321/OneOf/blob/master/licence.md'
        VerificationSource = 'https://github.com/mcintyre321/OneOf/blob/master/licence.md (MIT License, Copyright (c) 2016 Harry McIntyre)'
        ProjectUrlFallback = 'https://github.com/mcintyre321/OneOf/'
    }
    'Loqui/3.7.0' = @{
        LicenseExpression        = 'GPL-3.0-only'
        ExpectedRepositoryCommit = 'da23e9867105c91e855edf791a35386ef038f063'
        VerificationSource       = 'https://github.com/Noggog/Loqui/blob/da23e9867105c91e855edf791a35386ef038f063/LICENSE.txt (GNU General Public License v3.0)'
        ProjectUrlFallback       = 'https://github.com/Noggog/Loqui'
    }
    'Noggog.CSharpExt/4.3.0' = @{
        LicenseExpression        = 'GPL-3.0-only'
        ExpectedRepositoryCommit = 'dc1558f85e7595bdbae20a18a57905c3a07add9d'
        VerificationSource       = 'https://github.com/Noggog/CSharpExt/blob/dc1558f85e7595bdbae20a18a57905c3a07add9d/LICENSE.txt (GNU General Public License v3.0)'
        ProjectUrlFallback       = 'https://github.com/Noggog/CSharpExt'
    }
    'TransparentValueObjects.Abstractions/1.1.0' = @{
        LicenseExpression        = 'MIT'
        ExpectedRepositoryCommit = 'ff32127019b0f53480f5e9c1867924b14138999c'
        VerificationSource       = 'https://github.com/erri120/TransparentValueObjects/blob/ff32127019b0f53480f5e9c1867924b14138999c/LICENSE (MIT License, Copyright (c) 2023 erri120)'
        ProjectUrlFallback       = 'https://github.com/erri120/TransparentValueObjects'
    }
}

# -----------------------------------------------------------------------------
# Helper functions
# -----------------------------------------------------------------------------

function Write-Info {
    param([string]$Message)
    if (-not $Quiet) {
        Write-Host $Message
    }
}

function Resolve-InputPath {
    param(
        [Parameter(Mandatory)][string]$InputPath,
        [switch]$AllowMissing
    )
    if ([System.IO.Path]::IsPathRooted($InputPath)) {
        $full = [System.IO.Path]::GetFullPath($InputPath)
    }
    else {
        $cwdCandidate = [System.IO.Path]::GetFullPath((Join-Path (Get-Location).Path $InputPath))
        $repoCandidate = [System.IO.Path]::GetFullPath((Join-Path $script:RepoRoot $InputPath))
        if (Test-Path -LiteralPath $cwdCandidate) {
            $full = $cwdCandidate
        }
        elseif (Test-Path -LiteralPath $repoCandidate) {
            $full = $repoCandidate
        }
        else {
            $full = $repoCandidate
        }
    }

    if (-not $AllowMissing -and -not (Test-Path -LiteralPath $full)) {
        throw "Required path not found: $InputPath (resolved: $full)"
    }
    return $full
}

function Get-NormalizedTextSha256 {
    param([Parameter(Mandatory)][string]$FilePath)
    $raw = [System.IO.File]::ReadAllText($FilePath, [System.Text.Encoding]::UTF8)
    $normalized = $raw.Replace("`r`n", "`n").Replace("`r", "`n")
    $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($normalized)
    $hash = [System.Security.Cryptography.SHA256]::HashData($bytes)
    return ([System.BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant()
}

function Get-BytesSha256 {
    param([Parameter(Mandatory)][byte[]]$Bytes)
    $hash = [System.Security.Cryptography.SHA256]::HashData($Bytes)
    return ([System.BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant()
}

function Get-XmlChildElement {
    param(
        [Parameter(Mandatory)][System.Xml.XmlNode]$Parent,
        [Parameter(Mandatory)][string]$LocalName
    )
    foreach ($child in $Parent.ChildNodes) {
        if ($child.NodeType -eq [System.Xml.XmlNodeType]::Element -and $child.LocalName -ceq $LocalName) {
            return [System.Xml.XmlElement]$child
        }
    }
    return $null
}

function Get-XmlChildText {
    param(
        [Parameter(Mandatory)][System.Xml.XmlNode]$Parent,
        [Parameter(Mandatory)][string]$LocalName
    )
    $el = Get-XmlChildElement -Parent $Parent -LocalName $LocalName
    if ($null -eq $el) {
        return ''
    }
    return $el.InnerText.Trim()
}

# -----------------------------------------------------------------------------
# Recursive-descent SPDX 2.x expression parser & GPL-3.0-only evaluator
# -----------------------------------------------------------------------------

function ConvertTo-SpdxTokens {
    param([Parameter(Mandatory)][string]$Expression)

    $tokens = [System.Collections.Generic.List[pscustomobject]]::new()
    $i = 0
    $len = $Expression.Length

    while ($i -lt $len) {
        $ch = $Expression[$i]
        if ([char]::IsWhiteSpace($ch)) {
            $i++
            continue
        }
        if ($ch -eq '(') {
            $tokens.Add([pscustomobject]@{ Kind = 'LPAREN'; Value = '(' })
            $i++
            continue
        }
        if ($ch -eq ')') {
            $tokens.Add([pscustomobject]@{ Kind = 'RPAREN'; Value = ')' })
            $i++
            continue
        }

        $start = $i
        while ($i -lt $len -and -not [char]::IsWhiteSpace($Expression[$i]) -and $Expression[$i] -ne '(' -and $Expression[$i] -ne ')') {
            $i++
        }
        $word = $Expression.Substring($start, $i - $start)
        if ($word -ceq 'AND' -or $word -ceq 'OR' -or $word -ceq 'WITH') {
            $tokens.Add([pscustomobject]@{ Kind = $word; Value = $word })
        }
        elseif ($word -cmatch '^[A-Za-z0-9.\-+]+$') {
            $tokens.Add([pscustomobject]@{ Kind = 'ID'; Value = $word })
        }
        else {
            throw "Invalid token '$word' in SPDX expression '$Expression'."
        }
    }

    return ,$tokens.ToArray()
}

function Test-SpdxPrimary {
    param(
        [Parameter(Mandatory)][object[]]$Tokens,
        [Parameter(Mandatory)][hashtable]$State,
        [Parameter(Mandatory)][string]$RawExpression
    )

    if ($State.Pos -ge $Tokens.Length) {
        throw "Unexpected end of SPDX expression '$RawExpression'."
    }

    $tok = $Tokens[$State.Pos]
    if ($tok.Kind -eq 'LPAREN') {
        $State.Pos++
        $inner = Test-SpdxOr -Tokens $Tokens -State $State -RawExpression $RawExpression
        if ($State.Pos -ge $Tokens.Length -or $Tokens[$State.Pos].Kind -ne 'RPAREN') {
            throw "Unclosed '(' in SPDX expression '$RawExpression'."
        }
        $State.Pos++
        return $inner
    }

    if ($tok.Kind -ne 'ID') {
        throw "Expected SPDX license identifier but found '$($tok.Value)' in '$RawExpression'."
    }

    $licenseId = $tok.Value
    $State.Pos++

    $canonicalId = if ($script:DeprecatedSpdxAliases.ContainsKey($licenseId)) {
        $script:DeprecatedSpdxAliases[$licenseId]
    }
    else {
        $licenseId
    }

    $exceptionId = $null
    if ($State.Pos -lt $Tokens.Length -and $Tokens[$State.Pos].Kind -eq 'WITH') {
        $State.Pos++
        if ($State.Pos -ge $Tokens.Length -or $Tokens[$State.Pos].Kind -ne 'ID') {
            throw "Expected SPDX exception identifier after 'WITH' in '$RawExpression'."
        }
        $exceptionId = $Tokens[$State.Pos].Value
        $State.Pos++
    }

    $baseAllowed = $script:CompatibleSpdxLicenses.Contains($canonicalId)
    if ($null -ne $exceptionId) {
        $exceptionAllowed = $script:CompatibleSpdxExceptions.Contains($exceptionId)
        $isCompat = $baseAllowed -and $exceptionAllowed
        $displayTerm = "$canonicalId WITH $exceptionId"
        if ($isCompat) {
            [void]$State.MatchedLicenses.Add($canonicalId)
        }
        else {
            [void]$State.RejectedTerms.Add($displayTerm)
        }
        return [pscustomobject]@{
            Compatible = $isCompat
            Display    = $displayTerm
        }
    }

    if ($baseAllowed) {
        [void]$State.MatchedLicenses.Add($canonicalId)
    }
    else {
        [void]$State.RejectedTerms.Add($canonicalId)
    }
    return [pscustomobject]@{
        Compatible = $baseAllowed
        Display    = $canonicalId
    }
}

function Test-SpdxAnd {
    param(
        [Parameter(Mandatory)][object[]]$Tokens,
        [Parameter(Mandatory)][hashtable]$State,
        [Parameter(Mandatory)][string]$RawExpression
    )

    $left = Test-SpdxPrimary -Tokens $Tokens -State $State -RawExpression $RawExpression
    $compat = $left.Compatible
    $parts = [System.Collections.Generic.List[string]]::new()
    $parts.Add($left.Display)

    while ($State.Pos -lt $Tokens.Length -and $Tokens[$State.Pos].Kind -eq 'AND') {
        $State.Pos++
        $right = Test-SpdxPrimary -Tokens $Tokens -State $State -RawExpression $RawExpression
        $compat = $compat -and $right.Compatible
        $parts.Add($right.Display)
    }

    return [pscustomobject]@{
        Compatible = $compat
        Display    = ($parts -join ' AND ')
    }
}

function Test-SpdxOr {
    param(
        [Parameter(Mandatory)][object[]]$Tokens,
        [Parameter(Mandatory)][hashtable]$State,
        [Parameter(Mandatory)][string]$RawExpression
    )

    $left = Test-SpdxAnd -Tokens $Tokens -State $State -RawExpression $RawExpression
    $compat = $left.Compatible
    $parts = [System.Collections.Generic.List[string]]::new()
    $parts.Add($left.Display)

    while ($State.Pos -lt $Tokens.Length -and $Tokens[$State.Pos].Kind -eq 'OR') {
        $State.Pos++
        $right = Test-SpdxAnd -Tokens $Tokens -State $State -RawExpression $RawExpression
        $compat = $compat -or $right.Compatible
        $parts.Add($right.Display)
    }

    return [pscustomobject]@{
        Compatible = $compat
        Display    = ($parts -join ' OR ')
    }
}

function Test-SpdxCompatibility {
    param([Parameter(Mandatory)][string]$Expression)

    $trimmed = $Expression.Trim()
    if ([string]::IsNullOrWhiteSpace($trimmed)) {
        return [pscustomobject]@{
            IsValid         = $false
            IsCompatible    = $false
            Error           = 'Empty SPDX license expression.'
            MatchedLicenses = @()
            RejectedTerms   = @()
        }
    }

    try {
        $tokens = ConvertTo-SpdxTokens -Expression $trimmed
        if ($tokens.Length -eq 0) {
            throw "Empty SPDX license expression."
        }
        $state = @{
            Pos             = 0
            MatchedLicenses = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
            RejectedTerms   = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
        }
        $result = Test-SpdxOr -Tokens $tokens -State $state -RawExpression $trimmed
        if ($state.Pos -ne $tokens.Length) {
            throw "Unexpected trailing token '$($tokens[$state.Pos].Value)' in SPDX expression '$trimmed'."
        }

        $sortedMatched = [System.Collections.Generic.List[string]]::new($state.MatchedLicenses)
        $sortedMatched.Sort([System.StringComparer]::Ordinal)
        $sortedRejected = [System.Collections.Generic.List[string]]::new($state.RejectedTerms)
        $sortedRejected.Sort([System.StringComparer]::Ordinal)

        return [pscustomobject]@{
            IsValid         = $true
            IsCompatible    = [bool]$result.Compatible
            Error           = if ($result.Compatible) { '' } else { "SPDX expression '$trimmed' is not compatible with GPL-3.0-only (rejected: $($sortedRejected -join ', '))." }
            MatchedLicenses = $sortedMatched.ToArray()
            RejectedTerms   = $sortedRejected.ToArray()
        }
    }
    catch {
        return [pscustomobject]@{
            IsValid         = $false
            IsCompatible    = $false
            Error           = $_.Exception.Message
            MatchedLicenses = @()
            RejectedTerms   = @()
        }
    }
}

# -----------------------------------------------------------------------------
# NuGet package resolution & auditing
# -----------------------------------------------------------------------------

function Test-HasRealRuntimeAssets {
    param([Parameter(Mandatory)][pscustomobject]$TargetLibrary)

    $assetSections = @('runtime', 'native', 'runtimeTargets', 'resource', 'contentFiles')
    foreach ($section in $assetSections) {
        $prop = $TargetLibrary.PSObject.Properties[$section]
        if ($null -eq $prop -or $null -eq $prop.Value) {
            continue
        }
        foreach ($assetProp in $prop.Value.PSObject.Properties) {
            $assetPath = $assetProp.Name
            # NuGet uses '_._' placeholder files when a package has no actual assets for a TFM/RID.
            if ($assetPath -notmatch '(^|/|\\)_\._$') {
                return $true
            }
        }
    }
    return $false
}

function Find-PackageDirectory {
    param(
        [Parameter(Mandatory)][string[]]$PackageFolders,
        [Parameter(Mandatory)][string]$RelativePackagePath
    )
    $normalizedRel = $RelativePackagePath.Replace('/', [System.IO.Path]::DirectorySeparatorChar)
    foreach ($folder in $PackageFolders) {
        if ([string]::IsNullOrWhiteSpace($folder)) { continue }
        $candidate = Join-Path $folder $normalizedRel
        if (Test-Path -LiteralPath $candidate -PathType Container) {
            return $candidate
        }
    }
    return $null
}

function Resolve-PackageLicense {
    param(
        [Parameter(Mandatory)][string]$PackageId,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$PackageDirectory,
        [Parameter(Mandatory)][System.Xml.XmlElement]$Metadata
    )

    $packageKey = "$PackageId/$Version"
    $licenseElement = Get-XmlChildElement -Parent $Metadata -LocalName 'license'
    $licenseType = if ($null -ne $licenseElement) { $licenseElement.GetAttribute('type').Trim() } else { '' }
    $licenseValue = if ($null -ne $licenseElement) { $licenseElement.InnerText.Trim() } else { '' }
    $licenseUrl = Get-XmlChildText -Parent $Metadata -LocalName 'licenseUrl'
    $repoElement = Get-XmlChildElement -Parent $Metadata -LocalName 'repository'
    $repoUrl = if ($null -ne $repoElement) { $repoElement.GetAttribute('url').Trim() } else { '' }
    $repoCommit = if ($null -ne $repoElement) { $repoElement.GetAttribute('commit').Trim() } else { '' }
    $projectUrl = Get-XmlChildText -Parent $Metadata -LocalName 'projectUrl'
    $authors = Get-XmlChildText -Parent $Metadata -LocalName 'authors'
    $copyright = Get-XmlChildText -Parent $Metadata -LocalName 'copyright'

    $resolvedExpression = ''
    $resolutionKind = ''
    $licenseSource = ''
    $embeddedNoticeText = ''

    # Tier 1: Standard SPDX <license type="expression">
    if ($licenseType -ceq 'expression' -and -not [string]::IsNullOrWhiteSpace($licenseValue)) {
        $resolvedExpression = $licenseValue
        $resolutionKind = 'nuspec-spdx'
        $licenseSource = if (-not [string]::IsNullOrWhiteSpace($licenseUrl)) { $licenseUrl } else { "nuspec SPDX expression ($licenseValue)" }
    }
    # Tier 2: Tightly scoped, version-pinned audited override map
    elseif ($script:AuditedPackageOverrides.ContainsKey($packageKey)) {
        $override = $script:AuditedPackageOverrides[$packageKey]

        if ($override.ContainsKey('ExpectedLicenseFile')) {
            if ($licenseType -cne 'file' -or $licenseValue -cne $override.ExpectedLicenseFile) {
                return [pscustomobject]@{
                    Id         = $PackageId
                    Version    = $Version
                    IsCompliant = $false
                    Reason     = "Audited override expected <license type=`"file`">$($override.ExpectedLicenseFile)</license> but found type='$licenseType' value='$licenseValue'."
                }
            }
            $licenseFilePath = Join-Path $PackageDirectory ($override.ExpectedLicenseFile.Replace('/', [System.IO.Path]::DirectorySeparatorChar))
            if (-not (Test-Path -LiteralPath $licenseFilePath -PathType Leaf)) {
                return [pscustomobject]@{
                    Id         = $PackageId
                    Version    = $Version
                    IsCompliant = $false
                    Reason     = "Declared license file '$($override.ExpectedLicenseFile)' not found in package directory."
                }
            }
            $actualHash = Get-NormalizedTextSha256 -FilePath $licenseFilePath
            if ($actualHash -cne $override.ExpectedLicenseFileHash) {
                return [pscustomobject]@{
                    Id         = $PackageId
                    Version    = $Version
                    IsCompliant = $false
                    Reason     = "License file '$($override.ExpectedLicenseFile)' SHA-256 mismatch (expected $($override.ExpectedLicenseFileHash), actual $actualHash). Re-audit required."
                }
            }
            if ($override.ContainsKey('EmbedLicenseFileNotice') -and $override.EmbedLicenseFileNotice) {
                $rawText = [System.IO.File]::ReadAllText($licenseFilePath, [System.Text.Encoding]::UTF8)
                $embeddedNoticeText = $rawText.Replace("`r`n", "`n").Replace("`r", "`n").Trim()
            }
        }

        if ($override.ContainsKey('ExpectedLicenseUrl')) {
            if ($licenseUrl -cne $override.ExpectedLicenseUrl) {
                return [pscustomobject]@{
                    Id         = $PackageId
                    Version    = $Version
                    IsCompliant = $false
                    Reason     = "Audited override expected <licenseUrl> '$($override.ExpectedLicenseUrl)' but found '$licenseUrl'."
                }
            }
        }

        if ($override.ContainsKey('ExpectedRepositoryCommit')) {
            if ($repoCommit -cne $override.ExpectedRepositoryCommit) {
                return [pscustomobject]@{
                    Id         = $PackageId
                    Version    = $Version
                    IsCompliant = $false
                    Reason     = "Audited override expected repository commit '$($override.ExpectedRepositoryCommit)' but found '$repoCommit'."
                }
            }
        }

        $resolvedExpression = $override.LicenseExpression
        $resolutionKind = 'audited-override'
        $licenseSource = $override.VerificationSource
        if ([string]::IsNullOrWhiteSpace($projectUrl) -and $override.ContainsKey('ProjectUrlFallback')) {
            $projectUrl = $override.ProjectUrlFallback
        }
    }
    # Tier 3: Well-known canonical license URLs (ignoring NuGet's deprecation placeholder)
    elseif (-not [string]::IsNullOrWhiteSpace($licenseUrl) -and $licenseUrl -cne 'https://aka.ms/deprecateLicenseUrl' -and $script:CanonicalLicenseUrlMap.ContainsKey($licenseUrl)) {
        $resolvedExpression = $script:CanonicalLicenseUrlMap[$licenseUrl]
        $resolutionKind = 'canonical-license-url'
        $licenseSource = $licenseUrl
    }
    # Tier 4: Unrecognized / missing license -> FAIL
    else {
        $detail = if ($licenseType -ceq 'file') {
            "Un-audited <license type=`"file`">$licenseValue</license> (no SPDX expression and no version-pinned audit entry)."
        }
        elseif (-not [string]::IsNullOrWhiteSpace($licenseUrl)) {
            "Unrecognized legacy <licenseUrl> '$licenseUrl' (no SPDX expression and not a canonical license URL)."
        }
        else {
            'Missing <license> and <licenseUrl> metadata in .nuspec.'
        }

        return [pscustomobject]@{
            Id         = $PackageId
            Version    = $Version
            IsCompliant = $false
            Reason     = $detail
        }
    }

    $spdxResult = Test-SpdxCompatibility -Expression $resolvedExpression
    if (-not $spdxResult.IsValid -or -not $spdxResult.IsCompatible) {
        return [pscustomobject]@{
            Id                = $PackageId
            Version           = $Version
            LicenseExpression = $resolvedExpression
            IsCompliant       = $false
            Reason            = $spdxResult.Error
        }
    }

    $effectiveUrl = if (-not [string]::IsNullOrWhiteSpace($projectUrl)) {
        $projectUrl
    }
    elseif (-not [string]::IsNullOrWhiteSpace($repoUrl)) {
        $repoUrl
    }
    else {
        ''
    }

    return [pscustomobject]@{
        Id                 = $PackageId
        Version            = $Version
        LicenseExpression  = $resolvedExpression
        ResolutionKind     = $resolutionKind
        MatchedLicenses    = $spdxResult.MatchedLicenses
        Authors            = $authors
        Copyright          = $copyright
        ProjectUrl         = $effectiveUrl
        LicenseSource      = $licenseSource
        EmbeddedNoticeText = $embeddedNoticeText
        IsCompliant        = $true
        Reason             = ''
    }
}

function Get-JsonStringProperty {
    param(
        [Parameter(Mandatory)][System.Text.Json.JsonElement]$Element,
        [Parameter(Mandatory)][string]$PropertyName
    )
    $prop = [System.Text.Json.JsonElement]::new()
    if ($Element.TryGetProperty($PropertyName, [ref]$prop) -and $prop.ValueKind -eq [System.Text.Json.JsonValueKind]::String) {
        return $prop.GetString()
    }
    return ''
}

function Read-AndAuditLootSnapshots {
    param([Parameter(Mandatory)][string]$ResolvedSnapshotsPath)

    $rawJson = [System.IO.File]::ReadAllText($ResolvedSnapshotsPath, [System.Text.Encoding]::UTF8)
    $doc = [System.Text.Json.JsonDocument]::Parse($rawJson)
    try {
        $root = $doc.RootElement
        $violations = [System.Collections.Generic.List[string]]::new()

        $snapshotsProp = [System.Text.Json.JsonElement]::new()
        if ($root.ValueKind -ne [System.Text.Json.JsonValueKind]::Object -or
            -not $root.TryGetProperty('snapshots', [ref]$snapshotsProp) -or
            $snapshotsProp.ValueKind -ne [System.Text.Json.JsonValueKind]::Array) {
            throw "Snapshots metadata file '$ResolvedSnapshotsPath' does not contain a 'snapshots' array."
        }

        $topLicense = Get-JsonStringProperty -Element $root -PropertyName 'license'
        if (-not [string]::IsNullOrWhiteSpace($topLicense)) {
            $topCheck = Test-SpdxCompatibility -Expression $topLicense
            if (-not $topCheck.IsValid -or -not $topCheck.IsCompatible) {
                $violations.Add("LOOT snapshots top-level license '$topLicense' is incompatible with GPL-3.0-only: $($topCheck.Error)")
            }
        }

        $entries = [System.Collections.Generic.List[pscustomobject]]::new()
        foreach ($snap in $snapshotsProp.EnumerateArray()) {
            $repo = Get-JsonStringProperty -Element $snap -PropertyName 'repository'
            $branch = Get-JsonStringProperty -Element $snap -PropertyName 'branch'
            $commitSha = Get-JsonStringProperty -Element $snap -PropertyName 'commitSha'
            $commitDateUtc = Get-JsonStringProperty -Element $snap -PropertyName 'commitDateUtc'
            $fetchedAtUtc = Get-JsonStringProperty -Element $snap -PropertyName 'fetchedAtUtc'
            $relativePath = Get-JsonStringProperty -Element $snap -PropertyName 'relativePath'
            $sha256 = Get-JsonStringProperty -Element $snap -PropertyName 'sha256'
            $snapLicense = Get-JsonStringProperty -Element $snap -PropertyName 'license'
            $license = if (-not [string]::IsNullOrWhiteSpace($snapLicense)) { $snapLicense } else { $topLicense }

            if ([string]::IsNullOrWhiteSpace($repo) -or [string]::IsNullOrWhiteSpace($commitSha) -or [string]::IsNullOrWhiteSpace($fetchedAtUtc)) {
                $violations.Add("LOOT snapshot entry is missing required repository/commitSha/fetchedAtUtc metadata.")
                continue
            }

            $check = Test-SpdxCompatibility -Expression $license
            if (-not $check.IsValid -or -not $check.IsCompatible) {
                $violations.Add("LOOT snapshot '$repo' ($commitSha) has incompatible/unrecognized license '$license': $($check.Error)")
                continue
            }

            $entries.Add([pscustomobject]@{
                Repository    = $repo
                Branch        = $branch
                CommitSha     = $commitSha
                CommitDateUtc = $commitDateUtc
                FetchedAtUtc  = $fetchedAtUtc
                RelativePath  = $relativePath
                Sha256        = $sha256
                License       = $license
            })
        }

        if ($entries.Count -eq 0 -and $violations.Count -eq 0) {
            $violations.Add("No LOOT masterlist snapshots found in '$ResolvedSnapshotsPath'.")
        }

        $entries.Sort([System.Comparison[pscustomobject]]{
            param($a, $b)
            $cmp = [System.StringComparer]::OrdinalIgnoreCase.Compare($a.Repository, $b.Repository)
            if ($cmp -ne 0) { return $cmp }
            return [System.StringComparer]::Ordinal.Compare($a.Repository, $b.Repository)
        })

        return [pscustomobject]@{
            MasterlistBranch = (Get-JsonStringProperty -Element $root -PropertyName 'masterlistBranch')
            Snapshots        = $entries.ToArray()
            Violations       = $violations.ToArray()
        }
    }
    finally {
        $doc.Dispose()
    }
}

function Get-DotNetRuntimePackVersion {
    param(
        [Parameter(Mandatory)][pscustomobject]$Assets,
        [Parameter(Mandatory)][string]$TargetFramework,
        [Parameter(Mandatory)][string]$RuntimeIdentifier
    )
    $expectedPack = "Microsoft.NETCore.App.Runtime.$RuntimeIdentifier"
    $projectProp = $Assets.PSObject.Properties['project']
    if ($null -eq $projectProp -or $null -eq $projectProp.Value) { return '' }
    $fwProp = $projectProp.Value.PSObject.Properties['frameworks']
    if ($null -eq $fwProp -or $null -eq $fwProp.Value) { return '' }
    $tfmProp = $fwProp.Value.PSObject.Properties[$TargetFramework]
    if ($null -eq $tfmProp -or $null -eq $tfmProp.Value) { return '' }
    $dlProp = $tfmProp.Value.PSObject.Properties['downloadDependencies']
    if ($null -eq $dlProp -or $null -eq $dlProp.Value) { return '' }

    foreach ($dep in @($dlProp.Value)) {
        if ($dep.name -ceq $expectedPack -and -not [string]::IsNullOrWhiteSpace([string]$dep.version)) {
            # NuGet exact range syntax '[10.0.15, 10.0.15]' -> '10.0.15'
            if ([string]$dep.version -match '^\[\s*([^,\]]+)\s*,') {
                return $Matches[1].Trim()
            }
            return ([string]$dep.version).Trim()
        }
    }
    return ''
}

function Build-ThirdPartyNoticesText {
    param(
        [Parameter(Mandatory)][string]$TargetKey,
        [Parameter(Mandatory)][string]$RuntimeIdentifier,
        [string]$DotNetRuntimeVersion,
        [Parameter(Mandatory)][object[]]$LootSnapshots,
        [Parameter(Mandatory)][object[]]$Packages
    )

    $sb = [System.Text.StringBuilder]::new(32768)
    $nl = "`n"

    [void]$sb.Append("AutoQACNative - Third-Party Software Notices and Licenses$nl")
    [void]$sb.Append("========================================================================$nl$nl")
    [void]$sb.Append("AutoQACNative is licensed under the GNU General Public License v3.0 only$nl")
    [void]$sb.Append("(SPDX: GPL-3.0-only). See the accompanying LICENSE file for the full text$nl")
    [void]$sb.Append("of the GNU General Public License version 3.$nl$nl")
    [void]$sb.Append("Corresponding Source (GPLv3 Section 6(d)):$nl")
    [void]$sb.Append("  Repository: $script:RepoUrl$nl")
    [void]$sb.Append("  Releases:   $script:RepoUrl/releases$nl$nl")
    [void]$sb.Append("This file is deterministically generated from the resolved AutoQACNative.App$nl")
    [void]$sb.Append("runtime dependency graph ($TargetKey) and bundled LOOT masterlist snapshot$nl")
    [void]$sb.Append("metadata. All listed components have been verified for GPL-3.0-only$nl")
    [void]$sb.Append("compatibility.$nl$nl")

    # -------------------------------------------------------------------------
    # Section 1: .NET 10 Runtime
    # -------------------------------------------------------------------------
    [void]$sb.Append("========================================================================$nl")
    [void]$sb.Append("1. .NET 10 Runtime$nl")
    [void]$sb.Append("========================================================================$nl$nl")
    $runtimeLabel = if (-not [string]::IsNullOrWhiteSpace($DotNetRuntimeVersion)) {
        ".NET 10 Runtime (Microsoft.NETCore.App.Runtime.$RuntimeIdentifier $DotNetRuntimeVersion)"
    }
    else {
        ".NET 10 Runtime (Microsoft.NETCore.App.Runtime.$RuntimeIdentifier)"
    }
    [void]$sb.Append("Component:   $runtimeLabel$nl")
    [void]$sb.Append("License:     MIT$nl")
    [void]$sb.Append("Copyright:   Copyright (c) .NET Foundation and Contributors; Copyright (c) Microsoft Corporation$nl")
    [void]$sb.Append("Project URL: https://github.com/dotnet/runtime$nl")
    [void]$sb.Append("License URL: https://github.com/dotnet/runtime/blob/main/LICENSE.TXT$nl$nl")
    [void]$sb.Append("AutoQACNative ships as a self-contained .NET 10 application bundling the$nl")
    [void]$sb.Append(".NET 10 runtime and base class libraries under the MIT License (full text$nl")
    [void]$sb.Append("in Section 4 below).$nl$nl")

    # -------------------------------------------------------------------------
    # Section 2: Bundled LOOT Masterlist Snapshots
    # -------------------------------------------------------------------------
    [void]$sb.Append("========================================================================$nl")
    [void]$sb.Append("2. Bundled LOOT Masterlist Snapshots (CC0-1.0)$nl")
    [void]$sb.Append("========================================================================$nl$nl")
    [void]$sb.Append("AutoQACNative bundles official LOOT masterlist snapshots dedicated to the$nl")
    [void]$sb.Append("public domain under CC0 1.0 Universal (CC0-1.0).$nl$nl")

    foreach ($snap in $LootSnapshots) {
        [void]$sb.Append("------------------------------------------------------------------------$nl")
        [void]$sb.Append("Repository:   $($snap.Repository) (https://github.com/$($snap.Repository))$nl")
        [void]$sb.Append("Branch:       $($snap.Branch)$nl")
        [void]$sb.Append("Commit SHA:   $($snap.CommitSha)$nl")
        if (-not [string]::IsNullOrWhiteSpace($snap.CommitDateUtc)) {
            [void]$sb.Append("Commit Date:  $($snap.CommitDateUtc)$nl")
        }
        [void]$sb.Append("Fetched At:   $($snap.FetchedAtUtc)$nl")
        if (-not [string]::IsNullOrWhiteSpace($snap.RelativePath)) {
            [void]$sb.Append("Bundled File: $($snap.RelativePath)$nl")
        }
        if (-not [string]::IsNullOrWhiteSpace($snap.Sha256)) {
            [void]$sb.Append("SHA-256:      $($snap.Sha256)$nl")
        }
        [void]$sb.Append("License:      $($snap.License) (https://creativecommons.org/publicdomain/zero/1.0/)$nl$nl")
    }

    # -------------------------------------------------------------------------
    # Section 3: Direct and Transitive Runtime NuGet Packages
    # -------------------------------------------------------------------------
    [void]$sb.Append("========================================================================$nl")
    [void]$sb.Append("3. Runtime NuGet Packages ($($Packages.Length) packages)$nl")
    [void]$sb.Append("========================================================================$nl$nl")

    $usedLicenseIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    [void]$usedLicenseIds.Add('MIT')
    [void]$usedLicenseIds.Add('CC0-1.0')
    [void]$usedLicenseIds.Add('GPL-3.0-only')

    foreach ($pkg in $Packages) {
        foreach ($licId in @($pkg.MatchedLicenses)) {
            [void]$usedLicenseIds.Add($licId)
        }
        [void]$sb.Append("------------------------------------------------------------------------$nl")
        [void]$sb.Append("Package:        $($pkg.Id) $($pkg.Version)$nl")
        [void]$sb.Append("License:        $($pkg.LicenseExpression)$nl")
        if (-not [string]::IsNullOrWhiteSpace($pkg.Authors)) {
            [void]$sb.Append("Authors:        $($pkg.Authors)$nl")
        }
        if (-not [string]::IsNullOrWhiteSpace($pkg.Copyright)) {
            [void]$sb.Append("Copyright:      $($pkg.Copyright)$nl")
        }
        if (-not [string]::IsNullOrWhiteSpace($pkg.ProjectUrl)) {
            [void]$sb.Append("Project URL:    $($pkg.ProjectUrl)$nl")
        }
        if (-not [string]::IsNullOrWhiteSpace($pkg.LicenseSource)) {
            [void]$sb.Append("License Source: $($pkg.LicenseSource)$nl")
        }
        if (-not [string]::IsNullOrWhiteSpace($pkg.EmbeddedNoticeText)) {
            [void]$sb.Append("Bundled License Notice:$nl")
            foreach ($line in ($pkg.EmbeddedNoticeText -split "`n")) {
                [void]$sb.Append("  $line$nl")
            }
        }
        [void]$sb.Append($nl)
    }

    # -------------------------------------------------------------------------
    # Section 4: License Texts and Summaries
    # -------------------------------------------------------------------------
    [void]$sb.Append("========================================================================$nl")
    [void]$sb.Append("4. Referenced License Notices$nl")
    [void]$sb.Append("========================================================================$nl$nl")

    if ($usedLicenseIds.Contains('MIT')) {
        [void]$sb.Append("--- MIT License (SPDX: MIT) ---$nl$nl")
        [void]$sb.Append("Permission is hereby granted, free of charge, to any person obtaining a copy$nl")
        [void]$sb.Append("of this software and associated documentation files (the `"Software`"), to deal$nl")
        [void]$sb.Append("in the Software without restriction, including without limitation the rights$nl")
        [void]$sb.Append("to use, copy, modify, merge, publish, distribute, sublicense, and/or sell$nl")
        [void]$sb.Append("copies of the Software, and to permit persons to whom the Software is$nl")
        [void]$sb.Append("furnished to do so, subject to the following conditions:$nl$nl")
        [void]$sb.Append("The above copyright notice and this permission notice shall be included in all$nl")
        [void]$sb.Append("copies or substantial portions of the Software.$nl$nl")
        [void]$sb.Append("THE SOFTWARE IS PROVIDED `"AS IS`", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR$nl")
        [void]$sb.Append("IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,$nl")
        [void]$sb.Append("FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE$nl")
        [void]$sb.Append("AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER$nl")
        [void]$sb.Append("LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,$nl")
        [void]$sb.Append("OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE$nl")
        [void]$sb.Append("SOFTWARE.$nl$nl")
    }

    if ($usedLicenseIds.Contains('Apache-2.0')) {
        [void]$sb.Append("--- Apache License 2.0 (SPDX: Apache-2.0) ---$nl$nl")
        [void]$sb.Append("Licensed under the Apache License, Version 2.0 (the `"License`");$nl")
        [void]$sb.Append("you may not use these components except in compliance with the License.$nl")
        [void]$sb.Append("You may obtain a copy of the License at:$nl$nl")
        [void]$sb.Append("    https://www.apache.org/licenses/LICENSE-2.0$nl$nl")
        [void]$sb.Append("Unless required by applicable law or agreed to in writing, software$nl")
        [void]$sb.Append("distributed under the License is distributed on an `"AS IS`" BASIS,$nl")
        [void]$sb.Append("WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.$nl")
        [void]$sb.Append("See the License for the specific language governing permissions and$nl")
        [void]$sb.Append("limitations under the License.$nl$nl")
    }

    if ($usedLicenseIds.Contains('BSD-3-Clause')) {
        [void]$sb.Append("--- BSD 3-Clause License (SPDX: BSD-3-Clause) ---$nl$nl")
        [void]$sb.Append("Redistribution and use in source and binary forms, with or without$nl")
        [void]$sb.Append("modification, are permitted provided that the following conditions are met:$nl$nl")
        [void]$sb.Append("1. Redistributions of source code must retain the above copyright notice,$nl")
        [void]$sb.Append("   this list of conditions and the following disclaimer.$nl")
        [void]$sb.Append("2. Redistributions in binary form must reproduce the above copyright notice,$nl")
        [void]$sb.Append("   this list of conditions and the following disclaimer in the documentation$nl")
        [void]$sb.Append("   and/or other materials provided with the distribution.$nl")
        [void]$sb.Append("3. Neither the name of the copyright holder nor the names of its$nl")
        [void]$sb.Append("   contributors may be used to endorse or promote products derived from$nl")
        [void]$sb.Append("   this software without specific prior written permission.$nl$nl")
        [void]$sb.Append("THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS `"AS IS`"$nl")
        [void]$sb.Append("AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE$nl")
        [void]$sb.Append("IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE$nl")
        [void]$sb.Append("DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE$nl")
        [void]$sb.Append("FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL$nl")
        [void]$sb.Append("DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR$nl")
        [void]$sb.Append("SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER$nl")
        [void]$sb.Append("CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,$nl")
        [void]$sb.Append("OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE$nl")
        [void]$sb.Append("OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.$nl$nl")
    }

    if ($usedLicenseIds.Contains('CC0-1.0')) {
        [void]$sb.Append("--- Creative Commons Zero v1.0 Universal (SPDX: CC0-1.0) ---$nl$nl")
        [void]$sb.Append("To the extent possible under law, the authors of the bundled LOOT masterlists$nl")
        [void]$sb.Append("have waived all copyright and related or neighboring rights to those works$nl")
        [void]$sb.Append("under CC0 1.0 Universal (Public Domain Dedication).$nl")
        [void]$sb.Append("Full legal code: https://creativecommons.org/publicdomain/zero/1.0/legalcode$nl$nl")
    }

    if ($usedLicenseIds.Contains('GPL-3.0-only') -or $usedLicenseIds.Contains('GPL-3.0-or-later')) {
        [void]$sb.Append("--- GNU General Public License v3.0 (SPDX: GPL-3.0-only) ---$nl$nl")
        [void]$sb.Append("Components licensed under the GNU General Public License v3.0 are distributed$nl")
        [void]$sb.Append("under the terms of the GNU General Public License version 3. See the$nl")
        [void]$sb.Append("accompanying LICENSE file for the complete license text.$nl")
        [void]$sb.Append("Full text: https://www.gnu.org/licenses/gpl-3.0.txt$nl")
    }

    return $sb.ToString()
}

# -----------------------------------------------------------------------------
# Main execution
# -----------------------------------------------------------------------------
try {
    $resolvedSnapshotsPath = Resolve-InputPath -InputPath $SnapshotsPath

    if (-not [string]::IsNullOrWhiteSpace($AssetsJsonPath)) {
        $resolvedAssetsPath = Resolve-InputPath -InputPath $AssetsJsonPath
    }
    else {
        $resolvedProjectPath = Resolve-InputPath -InputPath $ProjectPath
        if (-not $SkipRestore) {
            Write-Info "Restoring $resolvedProjectPath for runtime '$RuntimeIdentifier'..."
            & dotnet restore $resolvedProjectPath -r $RuntimeIdentifier --nologo | ForEach-Object {
                if (-not $Quiet) { Write-Host $_ }
            }
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet restore failed with exit code $LASTEXITCODE."
            }
        }
        $projectDir = Split-Path -Path $resolvedProjectPath -Parent
        $resolvedAssetsPath = Join-Path $projectDir 'obj/project.assets.json'
        if (-not (Test-Path -LiteralPath $resolvedAssetsPath -PathType Leaf)) {
            throw "Could not find project.assets.json at '$resolvedAssetsPath'. Run without -SkipRestore or pass -AssetsJsonPath."
        }
    }

    $assets = Get-Content -LiteralPath $resolvedAssetsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $assets -or $null -eq $assets.targets) {
        throw "Invalid project.assets.json at '$resolvedAssetsPath': missing 'targets' object."
    }

    $targetKey = if ([string]::IsNullOrWhiteSpace($RuntimeIdentifier)) {
        $TargetFramework
    }
    else {
        "$TargetFramework/$RuntimeIdentifier"
    }

    $targetProp = $assets.targets.PSObject.Properties[$targetKey]
    if ($null -eq $targetProp -or $null -eq $targetProp.Value) {
        $availableTargets = @($assets.targets.PSObject.Properties.Name) -join ', '
        throw "Target '$targetKey' not found in '$resolvedAssetsPath'. Available targets: $availableTargets"
    }
    $targetGraph = $targetProp.Value

    $packageFolders = [System.Collections.Generic.List[string]]::new()
    if ($NuGetPackagesPath.Count -gt 0) {
        foreach ($pf in $NuGetPackagesPath) {
            if (-not [string]::IsNullOrWhiteSpace($pf)) {
                $packageFolders.Add((Resolve-InputPath -InputPath $pf))
            }
        }
    }
    else {
        $pfProp = $assets.PSObject.Properties['packageFolders']
        if ($null -ne $pfProp -and $null -ne $pfProp.Value) {
            foreach ($pfName in $pfProp.Value.PSObject.Properties.Name) {
                if (-not [string]::IsNullOrWhiteSpace($pfName)) {
                    $packageFolders.Add($pfName)
                }
            }
        }
        if ($packageFolders.Count -eq 0) {
            if (-not [string]::IsNullOrWhiteSpace($env:NUGET_PACKAGES)) {
                $packageFolders.Add($env:NUGET_PACKAGES)
            }
            else {
                $packageFolders.Add((Join-Path $HOME '.nuget/packages'))
            }
        }
    }

    $violations = [System.Collections.Generic.List[string]]::new()
    $auditedPackages = [System.Collections.Generic.List[pscustomobject]]::new()
    $skippedNonRuntimeCount = 0

    foreach ($entryProp in $targetGraph.PSObject.Properties) {
        $entryName = $entryProp.Name
        $entryVal = $entryProp.Value
        if ($null -eq $entryVal -or $entryVal.type -cne 'package') {
            continue
        }

        if (-not (Test-HasRealRuntimeAssets -TargetLibrary $entryVal)) {
            $skippedNonRuntimeCount++
            continue
        }

        $slashIndex = $entryName.IndexOf('/')
        if ($slashIndex -le 0 -or $slashIndex -ge ($entryName.Length - 1)) {
            $violations.Add("Malformed package key '$entryName' in target '$targetKey'.")
            continue
        }

        $pkgId = $entryName.Substring(0, $slashIndex)
        $pkgVersion = $entryName.Substring($slashIndex + 1)

        $libEntry = $assets.libraries.PSObject.Properties[$entryName]
        if ($null -eq $libEntry -or $null -eq $libEntry.Value -or [string]::IsNullOrWhiteSpace([string]$libEntry.Value.path)) {
            $violations.Add("${pkgId} ${pkgVersion}: Missing library path entry in project.assets.json.")
            continue
        }

        $relPkgPath = [string]$libEntry.Value.path
        $pkgDir = Find-PackageDirectory -PackageFolders $packageFolders.ToArray() -RelativePackagePath $relPkgPath
        if ($null -eq $pkgDir) {
            $violations.Add("${pkgId} ${pkgVersion}: Package directory '$relPkgPath' not found in NuGet package folders ($($packageFolders -join '; ')).")
            continue
        }

        $nuspecPath = Join-Path $pkgDir "$($pkgId.ToLowerInvariant()).nuspec"
        if (-not (Test-Path -LiteralPath $nuspecPath -PathType Leaf)) {
            $fallbackNuspec = Get-ChildItem -LiteralPath $pkgDir -Filter '*.nuspec' -File | Select-Object -First 1
            if ($null -ne $fallbackNuspec) {
                $nuspecPath = $fallbackNuspec.FullName
            }
            else {
                $violations.Add("${pkgId} ${pkgVersion}: .nuspec file not found in '$pkgDir'.")
                continue
            }
        }

        [xml]$nuspecXml = [System.IO.File]::ReadAllText($nuspecPath, [System.Text.Encoding]::UTF8)
        $packageEl = $nuspecXml.DocumentElement
        $metadataEl = if ($null -ne $packageEl) { Get-XmlChildElement -Parent $packageEl -LocalName 'metadata' } else { $null }
        if ($null -eq $metadataEl) {
            $violations.Add("${pkgId} ${pkgVersion}: Invalid .nuspec (missing <metadata> element).")
            continue
        }

        $auditResult = Resolve-PackageLicense -PackageId $pkgId -Version $pkgVersion -PackageDirectory $pkgDir -Metadata $metadataEl
        if (-not $auditResult.IsCompliant) {
            $licSummary = if ($auditResult.PSObject.Properties['LicenseExpression'] -and -not [string]::IsNullOrWhiteSpace($auditResult.LicenseExpression)) {
                " [license: $($auditResult.LicenseExpression)]"
            }
            else {
                ''
            }
            $violations.Add("${pkgId} ${pkgVersion}${licSummary}: $($auditResult.Reason)")
            continue
        }

        $auditedPackages.Add($auditResult)
    }

    # Audit bundled LOOT masterlist snapshots
    $lootAudit = Read-AndAuditLootSnapshots -ResolvedSnapshotsPath $resolvedSnapshotsPath
    foreach ($v in $lootAudit.Violations) {
        $violations.Add($v)
    }

    if ($violations.Count -gt 0) {
        $violations.Sort([System.StringComparer]::Ordinal)
        [Console]::Error.WriteLine("GPL-3.0-only license audit FAILED with $($violations.Count) violation(s):")
        foreach ($v in $violations) {
            [Console]::Error.WriteLine("  - $v")
        }
        exit 1
    }

    # Sort deterministically using culture-invariant ordinal comparisons.
    $auditedPackages.Sort([System.Comparison[pscustomobject]]{
        param($a, $b)
        $cmp = [System.StringComparer]::OrdinalIgnoreCase.Compare($a.Id, $b.Id)
        if ($cmp -ne 0) { return $cmp }
        $cmp = [System.StringComparer]::Ordinal.Compare($a.Id, $b.Id)
        if ($cmp -ne 0) { return $cmp }
        return [System.StringComparer]::Ordinal.Compare($a.Version, $b.Version)
    })
    $sortedPackages = $auditedPackages.ToArray()

    $dotNetRuntimeVersion = Get-DotNetRuntimePackVersion -Assets $assets -TargetFramework $TargetFramework -RuntimeIdentifier $RuntimeIdentifier
    $noticesText = Build-ThirdPartyNoticesText `
        -TargetKey $targetKey `
        -RuntimeIdentifier $RuntimeIdentifier `
        -DotNetRuntimeVersion $dotNetRuntimeVersion `
        -LootSnapshots $lootAudit.Snapshots `
        -Packages $sortedPackages

    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    $noticesBytes = $utf8NoBom.GetBytes($noticesText)
    $noticesSha256 = Get-BytesSha256 -Bytes $noticesBytes

    if (-not [string]::IsNullOrWhiteSpace($OutputPath)) {
        $resolvedOutputPath = Resolve-InputPath -InputPath $OutputPath -AllowMissing
        $outDir = Split-Path -Path $resolvedOutputPath -Parent
        if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path -LiteralPath $outDir -PathType Container)) {
            [void](New-Item -ItemType Directory -Path $outDir -Force)
        }
        [System.IO.File]::WriteAllBytes($resolvedOutputPath, $noticesBytes)
        Write-Info "Wrote deterministic THIRD-PARTY-NOTICES.txt to $resolvedOutputPath (SHA-256: $noticesSha256)."
    }

    if (-not [string]::IsNullOrWhiteSpace($CheckPath)) {
        $resolvedCheckPath = Resolve-InputPath -InputPath $CheckPath -AllowMissing
        if (-not (Test-Path -LiteralPath $resolvedCheckPath -PathType Leaf)) {
            [Console]::Error.WriteLine("Check failed: '$resolvedCheckPath' does not exist.")
            exit 1
        }
        $existingBytes = [System.IO.File]::ReadAllBytes($resolvedCheckPath)
        $existingSha256 = Get-BytesSha256 -Bytes $existingBytes
        if ($existingSha256 -cne $noticesSha256) {
            [Console]::Error.WriteLine("Check failed: '$resolvedCheckPath' does not match generated THIRD-PARTY-NOTICES.txt.")
            [Console]::Error.WriteLine("  Expected SHA-256: $noticesSha256")
            [Console]::Error.WriteLine("  Actual SHA-256:   $existingSha256")
            exit 1
        }
        Write-Info "Verified '$resolvedCheckPath' matches generated output byte-for-byte (SHA-256: $noticesSha256)."
    }

    Write-Info "License audit PASSED: $($sortedPackages.Length) runtime NuGet packages ($skippedNonRuntimeCount non-runtime/placeholder skipped) and $($lootAudit.Snapshots.Length) LOOT snapshots verified GPL-3.0-only compatible."
    exit 0
}
catch {
    [Console]::Error.WriteLine("License audit ERROR: $($_.Exception.Message)")
    exit 1
}
