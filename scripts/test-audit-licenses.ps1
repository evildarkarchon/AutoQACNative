#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Self-contained automated test suite for scripts/audit-licenses.ps1.

.DESCRIPTION
    Exercises:
      1. Deterministic THIRD-PARTY-NOTICES.txt generation against the real AutoQACNative.App graph
         (byte-identical SHA-256 across runs, UTF-8 no-BOM, LF line endings, ISO-8601 LOOT snapshot
         timestamps/SHAs, .NET 10 runtime notice, and resolved NuGet packages).
      2. -CheckPath verification (passes on match, fails on mismatch or missing file).
      3. Compound SPDX 2.x expressions (OR, AND, parentheses, WITH exceptions, canonical URLs).
      4. Non-zero exit and clear diagnostics on GPL-3.0-only-incompatible licenses
         (GPL-2.0-only, LGPL-2.1-only, Apache-1.0, CC-BY-NC-4.0, SSPL-1.0, BSL-1.1, JSON, MS-PL,
         incompatible AND/OR/WITH combinations).
      5. Non-zero exit on missing, unrecognized, un-audited file licenses, audited-override
         version drift, license-file tamper detection, and incompatible LOOT snapshot licenses.
#>

[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$script:AuditScript = Join-Path $PSScriptRoot 'audit-licenses.ps1'
$script:RealSnapshots = Join-Path $script:RepoRoot 'assets/loot/v0.29/snapshots.json'

$script:Passed = 0
$script:Failed = 0
$script:TempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("autoqac-license-tests-" + [System.Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $script:TempRoot -Force)

function Invoke-Audit {
    param([string[]]$Arguments)
    $pwshExe = (Get-Process -Id $PID).Path
    $psi = [System.Diagnostics.ProcessStartInfo]::new($pwshExe)
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.WorkingDirectory = $script:RepoRoot
    [void]$psi.ArgumentList.Add('-NoProfile')
    [void]$psi.ArgumentList.Add('-File')
    [void]$psi.ArgumentList.Add($script:AuditScript)
    foreach ($arg in $Arguments) {
        [void]$psi.ArgumentList.Add($arg)
    }

    $proc = [System.Diagnostics.Process]::Start($psi)
    $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
    $stderrTask = $proc.StandardError.ReadToEndAsync()
    $proc.WaitForExit()

    return [pscustomobject]@{
        ExitCode = $proc.ExitCode
        StdOut   = $stdoutTask.GetAwaiter().GetResult()
        StdErr   = $stderrTask.GetAwaiter().GetResult()
    }
}

function Invoke-TestCase {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Body
    )
    try {
        & $Body
        $script:Passed++
        Write-Host "[PASS] $Name"
    }
    catch {
        $script:Failed++
        [Console]::Error.WriteLine("[FAIL] $Name : $($_.Exception.Message)")
    }
}

function Assert-True {
    param(
        [bool]$Condition,
        [string]$Message
    )
    if (-not $Condition) {
        throw $Message
    }
}

function New-SyntheticFixture {
    param(
        [Parameter(Mandatory)][string]$FixtureName,
        [Parameter(Mandatory)][hashtable[]]$Packages,
        [string]$SnapshotLicense = 'CC0-1.0'
    )

    $fixtureDir = Join-Path $script:TempRoot $FixtureName
    $nugetDir = Join-Path $fixtureDir 'nuget'
    [void](New-Item -ItemType Directory -Path $nugetDir -Force)

    $targetLibraries = [ordered]@{}
    $libraries = [ordered]@{}

    foreach ($pkg in $Packages) {
        $id = $pkg.Id
        $ver = $pkg.Version
        $key = "$id/$ver"
        $relPath = "$($id.ToLowerInvariant())/$ver"
        $pkgDir = Join-Path $nugetDir $relPath
        [void](New-Item -ItemType Directory -Path $pkgDir -Force)

        $isPlaceholderOnly = $pkg.ContainsKey('PlaceholderOnly') -and $pkg.PlaceholderOnly
        if ($isPlaceholderOnly) {
            $targetLibraries[$key] = @{
                type    = 'package'
                runtime = @{ 'lib/net10.0/_._' = @{} }
            }
        }
        else {
            $targetLibraries[$key] = @{
                type    = 'package'
                runtime = @{ "lib/net10.0/$id.dll" = @{} }
            }
        }

        $libraries[$key] = @{
            type = 'package'
            path = $relPath
        }

        $licenseXml = ''
        if ($pkg.ContainsKey('LicenseExpression') -and -not [string]::IsNullOrWhiteSpace($pkg.LicenseExpression)) {
            $licenseXml += "    <license type=`"expression`">$($pkg.LicenseExpression)</license>`n"
        }
        elseif ($pkg.ContainsKey('LicenseFile') -and -not [string]::IsNullOrWhiteSpace($pkg.LicenseFile)) {
            $licenseXml += "    <license type=`"file`">$($pkg.LicenseFile)</license>`n"
            $lfContent = if ($pkg.ContainsKey('LicenseFileContent')) { $pkg.LicenseFileContent } else { "Custom license text" }
            $lfPath = Join-Path $pkgDir $pkg.LicenseFile
            [System.IO.File]::WriteAllText($lfPath, $lfContent, [System.Text.UTF8Encoding]::new($false))
        }

        if ($pkg.ContainsKey('LicenseUrl') -and -not [string]::IsNullOrWhiteSpace($pkg.LicenseUrl)) {
            $licenseXml += "    <licenseUrl>$($pkg.LicenseUrl)</licenseUrl>`n"
        }

        $repoXml = ''
        if ($pkg.ContainsKey('RepositoryCommit') -and -not [string]::IsNullOrWhiteSpace($pkg.RepositoryCommit)) {
            $repoXml = "    <repository type=`"git`" url=`"https://example.org/$id`" commit=`"$($pkg.RepositoryCommit)`" />`n"
        }

        $nuspecContent = @"
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>$id</id>
    <version>$ver</version>
    <authors>Test Author</authors>
    <copyright>Copyright (c) Test Author</copyright>
    <projectUrl>https://example.org/$id</projectUrl>
$licenseXml$repoXml    <description>Synthetic test package</description>
  </metadata>
</package>
"@
        $nuspecPath = Join-Path $pkgDir "$($id.ToLowerInvariant()).nuspec"
        [System.IO.File]::WriteAllText($nuspecPath, $nuspecContent, [System.Text.UTF8Encoding]::new($false))
    }

    $assetsObj = [ordered]@{
        version        = 3
        targets        = @{
            'net10.0/win-x64' = $targetLibraries
        }
        libraries      = $libraries
        packageFolders = @{
            $nugetDir = @{}
        }
        project        = @{
            frameworks = @{
                'net10.0' = @{
                    downloadDependencies = @(
                        @{
                            name    = 'Microsoft.NETCore.App.Runtime.win-x64'
                            version = '[10.0.15, 10.0.15]'
                        }
                    )
                }
            }
        }
    }

    $assetsPath = Join-Path $fixtureDir 'project.assets.json'
    [System.IO.File]::WriteAllText($assetsPath, ($assetsObj | ConvertTo-Json -Depth 10), [System.Text.UTF8Encoding]::new($false))

    $snapshotsObj = [ordered]@{
        schemaVersion    = 1
        masterlistBranch = 'v0.29'
        license          = $SnapshotLicense
        snapshots        = @(
            [ordered]@{
                repository     = 'loot/skyrimse'
                repositoryName = 'skyrimse'
                branch         = 'v0.29'
                commitSha      = '1111111111111111111111111111111111111111'
                commitDateUtc  = '2026-11-13T01:56:58Z'
                fetchedAtUtc   = '2026-12-02T19:55:30Z'
                relativePath   = 'assets/loot/v0.29/skyrimse/masterlist.yaml'
                sha256         = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
                license        = $SnapshotLicense
            }
        )
    }
    $snapshotsPath = Join-Path $fixtureDir 'snapshots.json'
    [System.IO.File]::WriteAllText($snapshotsPath, ($snapshotsObj | ConvertTo-Json -Depth 6), [System.Text.UTF8Encoding]::new($false))

    return [pscustomobject]@{
        AssetsPath    = $assetsPath
        NuGetDir      = $nugetDir
        SnapshotsPath = $snapshotsPath
        OutputPath    = (Join-Path $fixtureDir 'THIRD-PARTY-NOTICES.txt')
    }
}

try {
    # -------------------------------------------------------------------------
    # 1. Real AutoQACNative.App determinism, encoding, and content checks
    # -------------------------------------------------------------------------
    $realOut1 = Join-Path $script:TempRoot 'real-notices-1.txt'
    $realOut2 = Join-Path $script:TempRoot 'real-notices-2.txt'

    Invoke-TestCase -Name 'Real AutoQACNative.App audit produces byte-identical deterministic THIRD-PARTY-NOTICES.txt' -Body {
        $r1 = Invoke-Audit -Arguments @('-OutputPath', $realOut1)
        Assert-True ($r1.ExitCode -eq 0) "Run 1 failed (exit $($r1.ExitCode)): $($r1.StdErr)`n$($r1.StdOut)"

        $r2 = Invoke-Audit -Arguments @('-OutputPath', $realOut2, '-CheckPath', $realOut1, '-SkipRestore')
        Assert-True ($r2.ExitCode -eq 0) "Run 2 / CheckPath failed (exit $($r2.ExitCode)): $($r2.StdErr)`n$($r2.StdOut)"

        $bytes1 = [System.IO.File]::ReadAllBytes($realOut1)
        $bytes2 = [System.IO.File]::ReadAllBytes($realOut2)
        Assert-True ($bytes1.Length -eq $bytes2.Length) "Generated files differ in length ($($bytes1.Length) vs $($bytes2.Length))."
        $h1 = ([System.BitConverter]::ToString([System.Security.Cryptography.SHA256]::HashData($bytes1)) -replace '-', '').ToLowerInvariant()
        $h2 = ([System.BitConverter]::ToString([System.Security.Cryptography.SHA256]::HashData($bytes2)) -replace '-', '').ToLowerInvariant()
        Assert-True ($h1 -ceq $h2) "SHA-256 mismatch across runs: $h1 vs $h2"

        # Verify UTF-8 without BOM
        Assert-True (-not ($bytes1.Length -ge 3 -and $bytes1[0] -eq 0xEF -and $bytes1[1] -eq 0xBB -and $bytes1[2] -eq 0xBF)) 'Output must be UTF-8 without BOM.'

        $text = [System.Text.UTF8Encoding]::new($false).GetString($bytes1)
        Assert-True (-not $text.Contains("`r")) 'Output must use LF line endings (no CR bytes).'

        # Required sections & exact content checks
        foreach ($expected in @(
            'GPL-3.0-only',
            'https://github.com/evildarkarchon/AutoQACNative',
            '.NET 10 Runtime',
            'Microsoft.NETCore.App.Runtime.win-x64',
            'loot/skyrimse',
            '8374f45853188f9fcb2e45c5059ac93386ec5466',
            '2026-11-13T01:56:58Z',
            'loot/fallout4',
            '4c7858a84bc65b34904b53c5e6252d3f6f9b1247',
            '2026-11-01T11:31:15Z',
            '2026-12-02T19:55:30Z',
            'CC0-1.0',
            'Package:        Avalonia ',
            'Package:        Avalonia.Angle.Windows.Natives 2.1.27548.20260419',
            'The ANGLE Project Authors',
            'Package:        Mutagen.Bethesda.Core 0.54.4',
            'Package:        Mutagen.Bethesda.Skyrim 0.54.4',
            'Package:        Mutagen.Bethesda.Fallout4 0.54.4',
            'Package:        Serilog 4.4.1',
            'Package:        YamlDotNet 18.1.0',
            'Package:        Reloaded.Memory 9.4.2',
            'Package:        Loqui 3.7.0',
            'Package:        Noggog.CSharpExt 4.3.0',
            'Package:        OneOf 3.0.271',
            'Package:        K4os.Compression.LZ4 1.3.8',
            'Package:        TransparentValueObjects.Abstractions 1.1.0'
        )) {
            Assert-True ($text.Contains($expected)) "Generated THIRD-PARTY-NOTICES.txt missing expected substring: '$expected'"
        }

        # Non-Windows placeholder native packages must NOT appear in win-x64 runtime notices
        Assert-True (-not $text.Contains('SkiaSharp.NativeAssets.Linux')) 'Linux placeholder package should not appear in win-x64 runtime notices.'
        Assert-True (-not $text.Contains('Avalonia.BuildServices')) 'Build-only MSBuild package should not appear in runtime notices.'
    }

    Invoke-TestCase -Name '-CheckPath fails with non-zero exit when file differs by 1 byte' -Body {
        $mutated = Join-Path $script:TempRoot 'mutated-notices.txt'
        Copy-Item -LiteralPath $realOut1 -Destination $mutated -Force
        Add-Content -LiteralPath $mutated -Value ' ' -NoNewline

        $res = Invoke-Audit -Arguments @('-SkipRestore', '-CheckPath', $mutated)
        Assert-True ($res.ExitCode -ne 0) "Expected non-zero exit for mismatched -CheckPath, got $($res.ExitCode)."
        Assert-True ($res.StdErr -match 'does not match') "Expected mismatch diagnostic, got: $($res.StdErr)"
    }

    # -------------------------------------------------------------------------
    # 2. Compatible compound SPDX expressions & canonical licenseUrl
    # -------------------------------------------------------------------------
    Invoke-TestCase -Name 'Accepts compatible simple/compound SPDX expressions, WITH exceptions, canonical URLs, and skips placeholders' -Body {
        $fx = New-SyntheticFixture -FixtureName 'compatible-compound' -Packages @(
            @{ Id = 'Pkg.OrCompat'; Version = '1.0.0'; LicenseExpression = 'MIT OR Apache-2.0' }
            @{ Id = 'Pkg.OrOneCompat'; Version = '1.0.0'; LicenseExpression = '(GPL-2.0-only OR MIT) AND BSD-3-Clause' }
            @{ Id = 'Pkg.WithLlvm'; Version = '1.0.0'; LicenseExpression = 'Apache-2.0 WITH LLVM-exception' }
            @{ Id = 'Pkg.Lgpl3'; Version = '1.0.0'; LicenseExpression = 'LGPL-3.0-only' }
            @{ Id = 'Pkg.Lgpl21Plus'; Version = '1.0.0'; LicenseExpression = 'LGPL-2.1-or-later' }
            @{ Id = 'Pkg.Mpl2'; Version = '1.0.0'; LicenseExpression = 'MPL-2.0' }
            @{ Id = 'Pkg.Gpl3Later'; Version = '1.0.0'; LicenseExpression = 'GPL-3.0-or-later' }
            @{ Id = 'Pkg.Permissive'; Version = '1.0.0'; LicenseExpression = 'ISC AND Zlib AND 0BSD AND Unlicense AND BSD-2-Clause AND CC0-1.0' }
            @{ Id = 'Pkg.CanonicalUrl'; Version = '1.0.0'; LicenseUrl = 'https://opensource.org/licenses/MIT' }
            @{ Id = 'Pkg.PlaceholderOnly'; Version = '1.0.0'; PlaceholderOnly = $true }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath, '-OutputPath', $fx.OutputPath)
        Assert-True ($res.ExitCode -eq 0) "Expected exit 0 for compatible expressions, got $($res.ExitCode): $($res.StdErr)`n$($res.StdOut)"
        Assert-True (Test-Path -LiteralPath $fx.OutputPath) 'Expected OutputPath to be created.'
    }

    # -------------------------------------------------------------------------
    # 3. Injected incompatible licenses MUST fail with clear diagnostics
    # -------------------------------------------------------------------------
    $incompatibleCases = @(
        @{ Name = 'GPL-2.0-only'; Id = 'Bad.Gpl2Only'; Expr = 'GPL-2.0-only' }
        @{ Name = 'LGPL-2.1-only'; Id = 'Bad.Lgpl21Only'; Expr = 'LGPL-2.1-only' }
        @{ Name = 'Apache-1.0'; Id = 'Bad.Apache10'; Expr = 'Apache-1.0' }
        @{ Name = 'CC-BY-NC-4.0'; Id = 'Bad.CcByNc'; Expr = 'CC-BY-NC-4.0' }
        @{ Name = 'SSPL-1.0'; Id = 'Bad.Sspl'; Expr = 'SSPL-1.0' }
        @{ Name = 'BSL-1.1'; Id = 'Bad.Bsl11'; Expr = 'BSL-1.1' }
        @{ Name = 'JSON'; Id = 'Bad.Json'; Expr = 'JSON' }
        @{ Name = 'MS-PL'; Id = 'Bad.MsPl'; Expr = 'MS-PL' }
        @{ Name = 'MIT AND GPL-2.0-only'; Id = 'Bad.AndIncompat'; Expr = 'MIT AND GPL-2.0-only' }
        @{ Name = 'GPL-2.0-only OR Apache-1.0'; Id = 'Bad.OrBothIncompat'; Expr = 'GPL-2.0-only OR Apache-1.0' }
        @{ Name = 'Apache-2.0 WITH Unknown-Exception-1.0'; Id = 'Bad.UnknownException'; Expr = 'Apache-2.0 WITH Unknown-Exception-1.0' }
    )

    foreach ($case in $incompatibleCases) {
        Invoke-TestCase -Name "Rejects incompatible license: $($case.Name)" -Body {
            $fx = New-SyntheticFixture -FixtureName ("incompat-" + $case.Id) -Packages @(
                @{ Id = 'Good.Mit'; Version = '1.0.0'; LicenseExpression = 'MIT' }
                @{ Id = $case.Id; Version = '2.3.4'; LicenseExpression = $case.Expr }
            )
            $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath, '-OutputPath', $fx.OutputPath)
            Assert-True ($res.ExitCode -ne 0) "Expected non-zero exit for $($case.Name), got 0."
            Assert-True ($res.StdErr.Contains($case.Id)) "Diagnostic should name package '$($case.Id)'. StdErr: $($res.StdErr)"
            Assert-True ($res.StdErr.Contains('2.3.4')) "Diagnostic should name version '2.3.4'. StdErr: $($res.StdErr)"
            Assert-True (-not (Test-Path -LiteralPath $fx.OutputPath)) 'OutputPath must NOT be written when audit fails.'
        }
    }

    # -------------------------------------------------------------------------
    # 4. Unrecognized, missing, drifted, and tampered license cases MUST fail
    # -------------------------------------------------------------------------
    Invoke-TestCase -Name 'Rejects package with missing license metadata' -Body {
        $fx = New-SyntheticFixture -FixtureName 'missing-license' -Packages @(
            @{ Id = 'Unknown.NoLicense'; Version = '1.2.3' }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath)
        Assert-True ($res.ExitCode -ne 0) 'Expected non-zero exit for missing license.'
        Assert-True ($res.StdErr.Contains('Unknown.NoLicense 1.2.3')) "Diagnostic missing package id/version: $($res.StdErr)"
    }

    Invoke-TestCase -Name 'Rejects unrecognized SPDX identifier' -Body {
        $fx = New-SyntheticFixture -FixtureName 'unknown-spdx' -Packages @(
            @{ Id = 'Vendor.Proprietary'; Version = '4.0.0'; LicenseExpression = 'Proprietary-Commercial-1.0' }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath)
        Assert-True ($res.ExitCode -ne 0) 'Expected non-zero exit for unrecognized SPDX ID.'
        Assert-True ($res.StdErr.Contains('Vendor.Proprietary 4.0.0')) "Diagnostic missing package id/version: $($res.StdErr)"
        Assert-True ($res.StdErr.Contains('Proprietary-Commercial-1.0')) "Diagnostic missing license name: $($res.StdErr)"
    }

    Invoke-TestCase -Name 'Rejects unrecognized legacy <licenseUrl>' -Body {
        $fx = New-SyntheticFixture -FixtureName 'unknown-url' -Packages @(
            @{ Id = 'Legacy.CustomUrl'; Version = '0.9.0'; LicenseUrl = 'https://example.com/custom-eula.txt' }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath)
        Assert-True ($res.ExitCode -ne 0) 'Expected non-zero exit for unrecognized licenseUrl.'
        Assert-True ($res.StdErr.Contains('Legacy.CustomUrl 0.9.0')) "Diagnostic missing package id/version: $($res.StdErr)"
    }

    Invoke-TestCase -Name 'Rejects un-audited <license type="file">' -Body {
        $fx = New-SyntheticFixture -FixtureName 'unaudited-file' -Packages @(
            @{ Id = 'Unaudited.FileLicense'; Version = '1.0.0'; LicenseFile = 'LICENSE.txt'; LicenseFileContent = 'All rights reserved.' }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath)
        Assert-True ($res.ExitCode -ne 0) 'Expected non-zero exit for un-audited license file.'
        Assert-True ($res.StdErr.Contains('Unaudited.FileLicense 1.0.0')) "Diagnostic missing package id/version: $($res.StdErr)"
    }

    Invoke-TestCase -Name 'Rejects version drift on audited override package without SPDX metadata' -Body {
        $fx = New-SyntheticFixture -FixtureName 'override-drift' -Packages @(
            @{ Id = 'Loqui'; Version = '9.9.9'; RepositoryCommit = '0000000000000000000000000000000000000000' }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath)
        Assert-True ($res.ExitCode -ne 0) 'Expected non-zero exit when audited package version drifts without SPDX expression.'
        Assert-True ($res.StdErr.Contains('Loqui 9.9.9')) "Diagnostic missing drifted package id/version: $($res.StdErr)"
    }

    Invoke-TestCase -Name 'Rejects tampered license file on audited <license type="file"> package' -Body {
        $fx = New-SyntheticFixture -FixtureName 'tampered-file' -Packages @(
            @{
                Id                 = 'Avalonia.Angle.Windows.Natives'
                Version            = '2.1.27548.20260419'
                LicenseFile        = 'LICENSE'
                LicenseFileContent = 'TAMPERED PROPRIETARY LICENSE'
                LicenseUrl         = 'https://aka.ms/deprecateLicenseUrl'
            }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath)
        Assert-True ($res.ExitCode -ne 0) 'Expected non-zero exit when bundled license file hash mismatches.'
        Assert-True ($res.StdErr -match 'SHA-256 mismatch') "Expected SHA-256 mismatch diagnostic: $($res.StdErr)"
    }

    Invoke-TestCase -Name 'Rejects incompatible license in snapshots.json' -Body {
        $fx = New-SyntheticFixture -FixtureName 'bad-snapshot' -SnapshotLicense 'CC-BY-NC-4.0' -Packages @(
            @{ Id = 'Good.Mit'; Version = '1.0.0'; LicenseExpression = 'MIT' }
        )
        $res = Invoke-Audit -Arguments @('-AssetsJsonPath', $fx.AssetsPath, '-NuGetPackagesPath', $fx.NuGetDir, '-SnapshotsPath', $fx.SnapshotsPath)
        Assert-True ($res.ExitCode -ne 0) 'Expected non-zero exit for incompatible LOOT snapshot license.'
        Assert-True ($res.StdErr.Contains('CC-BY-NC-4.0')) "Expected snapshot license diagnostic: $($res.StdErr)"
    }
}
finally {
    if (Test-Path -LiteralPath $script:TempRoot) {
        Remove-Item -LiteralPath $script:TempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ""
Write-Host "License audit test summary: $($script:Passed) passed, $($script:Failed) failed."
if ($script:Failed -gt 0) {
    exit 1
}
exit 0
