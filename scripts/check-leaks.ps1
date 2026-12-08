<#
.SYNOPSIS
  Binary-safe packaging leak check for published and Store-staged Automation Portal outputs.
.DESCRIPTION
  Verifies zero leftover .pdb files (unless -AllowPdbs is set for Debug inspection) and scans all
  files as UTF-8 and UTF-16LE bytes for local machine paths, owner profile names, repo paths,
  and hidden worktree/tool directory paths while keeping third-party NuGet SDK and UI strings intact.
#>
param(
    [Parameter(Mandatory)][string]$Path,
    [switch]$AllowPdbs,
    [switch]$Quiet
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
    throw "Leak check target directory does not exist: $Path"
}

$resolvedPath = (Resolve-Path -LiteralPath $Path).Path

if (-not $AllowPdbs) {
    $pdbs = @(Get-ChildItem -LiteralPath $resolvedPath -Filter '*.pdb' -Recurse -File -ErrorAction SilentlyContinue)
    if ($pdbs.Count -gt 0) {
        $names = ($pdbs | ForEach-Object { $_.FullName.Substring($resolvedPath.Length).TrimStart('\', '/') }) -join ', '
        throw "Leak check failed: found $($pdbs.Count) .pdb file(s) in ${resolvedPath}: $names"
    }
}

$repoRoot = Split-Path $PSScriptRoot -Parent
$literals = [System.Collections.Generic.List[hashtable]]::new()

function Add-PathLiteral([string]$name, [string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return }
    $back = $value.Replace('/', '\')
    $fwd = $value.Replace('\', '/')
    $literals.Add(@{ Name = $name; Needle = $back })
    if ($fwd -ne $back) { $literals.Add(@{ Name = $name; Needle = $fwd }) }
}

Add-PathLiteral 'DevRoot' 'C:\Dev\'
Add-PathLiteral 'RepoRoot' $repoRoot
Add-PathLiteral 'UserProfilePath' $env:USERPROFILE
Add-PathLiteral 'LocalAppDataPath' $env:LOCALAPPDATA
Add-PathLiteral 'NuGetPackagesPath' $env:NUGET_PACKAGES

$userNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
if ($env:USERNAME) { [void]$userNames.Add($env:USERNAME) }
if ($env:USERPROFILE) {
    $leaf = Split-Path $env:USERPROFILE -Leaf
    if ($leaf) { [void]$userNames.Add($leaf) }
}
foreach ($u in $userNames) {
    if ([string]::IsNullOrWhiteSpace($u)) { continue }
    Add-PathLiteral 'UserSegment' "\Users\$u\"
    if ($u.Length -ge 6) {
        $literals.Add(@{ Name = 'UserToken'; Needle = $u; WholeWord = $true })
    }
}

# Catches hidden worktree/tool paths (e.g. \.worktrees\, \.vs\, \.nuget\, C:\Users\<user>\.<tool>\)
# without false-positives on registry keys (\.NETFramework\) or font search paths (/.fonts/).
$hiddenToolRegex = [regex]::new(
    '(?i)(?:[\\/]\.[a-z0-9_-]+[\\/]worktrees[\\/]|[\\/]\.worktrees[\\/]|C:[\\/]Users[\\/][^\\/]+[\\/]\.[a-z0-9_-]+[\\/])',
    [System.Text.RegularExpressions.RegexOptions]::Compiled)

$files = @(Get-ChildItem -LiteralPath $resolvedPath -Recurse -File)
$leaks = [System.Collections.Generic.List[string]]::new()

function Test-WordBoundary([string]$text, [int]$index, [int]$length) {
    if ($index -gt 0 -and ($text[$index - 1] -match '[A-Za-z0-9_]')) { return $false }
    $after = $index + $length
    if ($after -lt $text.Length -and ($text[$after] -match '[A-Za-z0-9_]')) { return $false }
    return $true
}

foreach ($file in $files) {
    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    $utf8 = [System.Text.Encoding]::UTF8.GetString($bytes)
    $utf16 = [System.Text.Encoding]::Unicode.GetString($bytes)
    $rel = $file.FullName.Substring($resolvedPath.Length).TrimStart('\', '/')

    foreach ($pair in @(@('UTF-8', $utf8), @('UTF-16LE', $utf16))) {
        $enc = $pair[0]
        $text = $pair[1]

        foreach ($lit in $literals) {
            $idx = $text.IndexOf($lit.Needle, [System.StringComparison]::OrdinalIgnoreCase)
            while ($idx -ge 0) {
                if (-not $lit.WholeWord -or (Test-WordBoundary $text $idx $lit.Needle.Length)) {
                    $start = [Math]::Max(0, $idx - 20)
                    $len = [Math]::Min(80, $text.Length - $start)
                    $snippet = ($text.Substring($start, $len)) -replace '[\x00-\x1f\x7f-\uffff]', '.'
                    $leaks.Add("[$($lit.Name)] $rel ($enc): $snippet")
                    break
                }
                $idx = $text.IndexOf($lit.Needle, $idx + 1, [System.StringComparison]::OrdinalIgnoreCase)
            }
        }

        if ($text.IndexOf('\.', [System.StringComparison]::Ordinal) -ge 0 -or
            $text.IndexOf('/.', [System.StringComparison]::Ordinal) -ge 0) {
            $m = $hiddenToolRegex.Match($text)
            if ($m.Success) {
                $start = [Math]::Max(0, $m.Index - 20)
                $len = [Math]::Min(80, $text.Length - $start)
                $snippet = ($text.Substring($start, $len)) -replace '[\x00-\x1f\x7f-\uffff]', '.'
                $leaks.Add("[HiddenWorktreeOrToolPath] $rel ($enc): $snippet")
            }
        }
    }
}

if ($leaks.Count -gt 0) {
    $detail = $leaks -join [Environment]::NewLine
    throw "Leak check failed with $($leaks.Count) hit(s) in ${resolvedPath}:`n$detail"
}

if (-not $Quiet) {
    $pdbNote = if ($AllowPdbs) { 'PDBs inspected' } else { '0 .pdb' }
    Write-Host "Leak check PASSED: $($files.Count) file(s) scanned in $resolvedPath ($pdbNote, 0 path/user/hidden-tool leaks)."
}
