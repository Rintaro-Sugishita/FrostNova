<#
.SYNOPSIS
    Raises the package version (<Version> in the .csproj) of FrostNova projects,
    release candidates (X.Y.Z-rc.N) included.

.DESCRIPTION
      bump-version.cmd                          list the projects and their versions
      bump-version.cmd FrostNova.Core           rc (default):
                                                  1.1.5        -> 1.1.6-rc.1
                                                  1.1.6-rc.1   -> 1.1.6-rc.2
      bump-version.cmd Core release             1.1.6-rc.2   -> 1.1.6
      bump-version.cmd Core patch|minor|major   stable bump of the numbers
                                                  1.1.5 -> 1.1.6 / 1.2.0 / 2.0.0
                                                  (on an rc, finish its version first:
                                                   1.3.0-rc.1 -> patch 1.3.0)
      bump-version.cmd Core minor-rc            1.1.5        -> 1.2.0-rc.1  (also patch-rc, major-rc)
      bump-version.cmd Core 1.3.0-rc.1          exactly that (X.Y.Z or X.Y.Z-rc.N)

    A project is named by its .csproj name; the "FrostNova." prefix may be left
    out. Several projects can be named at once; each gets the same kind of bump.
    The new version must be higher than the current one (NuGet never takes a
    version twice); -Force allows otherwise.

    Only <Version> changes; the file keeps its encoding (BOM) and line endings.
    References between FrostNova packages are pinned versions and are left as
    they are. Nothing is built, committed or published.
#>
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$Arguments,
    # Allows a version that is not higher than the current one.
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$modes = @('rc', 'release', 'patch', 'minor', 'major', 'patch-rc', 'minor-rc', 'major-rc')
$versionPattern = '^(\d+)\.(\d+)\.(\d+)(?:-rc\.(\d+))?$'

# ---- Version helpers ----------------------------------------------------------

# Parses X.Y.Z or X.Y.Z-rc.N into an object; $null when it is neither.
function ConvertTo-PkgVersion([string]$text) {
    $m = [regex]::Match($text, $versionPattern)
    if (-not $m.Success) { return $null }
    $rc = $null
    if ($m.Groups[4].Success) { $rc = [int]$m.Groups[4].Value }
    return [pscustomobject]@{
        Base = [version]("{0}.{1}.{2}" -f $m.Groups[1].Value, $m.Groups[2].Value, $m.Groups[3].Value)
        Rc   = $rc
    }
}

function Format-PkgVersion($v) {
    if ($null -eq $v.Rc) { return $v.Base.ToString() }
    return "{0}-rc.{1}" -f $v.Base, $v.Rc
}

# NuGet/SemVer order: numbers first, then a release above any of its rcs.
function Compare-PkgVersion($a, $b) {
    $c = $a.Base.CompareTo($b.Base)
    if ($c -ne 0) { return $c }
    if ($null -eq $a.Rc -and $null -eq $b.Rc) { return 0 }
    if ($null -eq $a.Rc) { return 1 }
    if ($null -eq $b.Rc) { return -1 }
    return $a.Rc.CompareTo($b.Rc)
}

function New-PkgVersion([version]$base, $rc) {
    return [pscustomobject]@{ Base = $base; Rc = $rc }
}

# Works out the next version from the current one and the mode (or an explicit version).
function Get-NextVersion($current, [string]$mode) {
    $b = $current.Base
    $nextPatch = [version]("{0}.{1}.{2}" -f $b.Major, $b.Minor, ($b.Build + 1))
    $nextMinor = [version]("{0}.{1}.0" -f $b.Major, ($b.Minor + 1))
    $nextMajor = [version]("{0}.0.0" -f ($b.Major + 1))
    switch ($mode) {
        'rc' {
            if ($null -ne $current.Rc) { return New-PkgVersion $b ($current.Rc + 1) }
            return New-PkgVersion $nextPatch 1
        }
        'release' {
            if ($null -eq $current.Rc) { throw "既に正式版 ($(Format-PkgVersion $current)) です。rc を外す対象がありません（patch などを指定してください）。" }
            return New-PkgVersion $b $null
        }
        # As SemVer tools do: on an rc these first finish the version the rc is for
        # (1.3.0-rc.1 -> patch/minor 1.3.0; 1.3.1-rc.1 -> minor 1.4.0).
        'patch' {
            if ($null -ne $current.Rc) { return New-PkgVersion $b $null }
            return New-PkgVersion $nextPatch $null
        }
        'minor' {
            if ($null -ne $current.Rc -and $b.Build -eq 0) { return New-PkgVersion $b $null }
            return New-PkgVersion $nextMinor $null
        }
        'major' {
            if ($null -ne $current.Rc -and $b.Minor -eq 0 -and $b.Build -eq 0) { return New-PkgVersion $b $null }
            return New-PkgVersion $nextMajor $null
        }
        'patch-rc' { return New-PkgVersion $nextPatch 1 }
        'minor-rc' { return New-PkgVersion $nextMinor 1 }
        'major-rc' { return New-PkgVersion $nextMajor 1 }
        default { return ConvertTo-PkgVersion $mode }
    }
}

# ---- Projects -----------------------------------------------------------------

# Every packable project: a .csproj with a <Version>, outside build output.
function Get-VersionedProjects {
    Get-ChildItem $root -Recurse -Filter *.csproj |
        Where-Object { $_.FullName -notmatch '[\\/](\.artifacts|bin|obj)[\\/]' } |
        ForEach-Object {
            $text = [System.IO.File]::ReadAllText($_.FullName)
            $m = [regex]::Match($text, '<Version>([^<]+)</Version>')
            if ($m.Success) {
                [pscustomobject]@{ Name = $_.BaseName; Path = $_.FullName; Version = $m.Groups[1].Value }
            }
        } | Sort-Object Name
}

function Find-Project($projects, [string]$name) {
    $hit = $projects | Where-Object { $_.Name -ieq $name -or $_.Name -ieq "FrostNova.$name" }
    if (-not $hit) { throw "プロジェクト '$name' が見つかりません（引数なしで実行すると一覧を表示します）。" }
    return $hit | Select-Object -First 1
}

# ---- Main -----------------------------------------------------------------------

$names = @()
$mode = 'rc'
foreach ($arg in $Arguments) {
    if ($modes -contains $arg.ToLowerInvariant()) { $mode = $arg.ToLowerInvariant() }
    elseif ($arg -match $versionPattern) { $mode = $arg }
    elseif ($arg -match '^\d') { throw "版は X.Y.Z か X.Y.Z-rc.N で指定してください: $arg" }
    else { $names += $arg }
}

$projects = @(Get-VersionedProjects)
if ($names.Count -eq 0) {
    Write-Host "使い方: bump-version.cmd <プロジェクト...> [rc|release|patch|minor|major|patch-rc|minor-rc|major-rc|X.Y.Z[-rc.N]]"
    Write-Host "        既定は rc（正式版なら patch+1 の rc.1、rc なら rc 番号+1）"
    Write-Host ""
    $projects | ForEach-Object { Write-Host ("  {0,-45} {1}" -f $_.Name, $_.Version) }
    exit 0
}

# Work everything out first, so a bad name or version changes no file.
$plan = foreach ($name in $names) {
    $p = Find-Project $projects $name
    $current = ConvertTo-PkgVersion $p.Version
    if (-not $current) { throw "$($p.Name) の <Version>=$($p.Version) は X.Y.Z / X.Y.Z-rc.N ではないため扱えません。" }
    $next = Get-NextVersion $current $mode
    if ((Compare-PkgVersion $next $current) -le 0 -and -not $Force) {
        throw "$($p.Name): 新しい版 $(Format-PkgVersion $next) が現在の版 $($p.Version) 以下です。nuget.org は同じ版を二度受け付けません（承知の上なら -Force）。"
    }
    [pscustomobject]@{ Project = $p; From = $p.Version; To = (Format-PkgVersion $next) }
}

foreach ($item in $plan) {
    $path = $item.Project.Path
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
    $text = [regex]::Replace($text, '<Version>[^<]+</Version>', "<Version>$($item.To)</Version>", 1)
    [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($hasBom)))
    Write-Host ("{0}: {1} -> {2}" -f $item.Project.Name, $item.From, $item.To)
}

Write-Host ""
Write-Host "次: Release ビルド → copy_nuget → delete_old_pkg → upload_nuget_local（CLAUDE.md の手順）"
if ($plan | Where-Object { $_.To -match '-rc\.' }) {
    Write-Host "    rc は nuget.org でプレリリース扱い。参照側の PackageReference を rc の版にして確認する。"
}
