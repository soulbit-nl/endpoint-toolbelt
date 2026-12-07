<#
.SYNOPSIS
    Checks the format of the unreleased changes in CHANGELOG.md.

.DESCRIPTION
    Every change is one line, under at most four headings in this order:
    ### Security, ### New, ### Improved, ### Fixed. The check reads the section
    ## [Unreleased] and every version section without a date (## [1.2.0] rather than
    ## [1.2.0] - 2026-12-05). A section with a date is released and stays as it was
    published, so it is not checked, unless -Section names it.

    It fails on:
      - a heading that is not one of the four, one that comes twice or out of order,
        or one without changes;
      - a change before the first heading;
      - a change that does not start with "- " (a dash and a space), an empty change, a
        change longer than -MaxLength characters, or one whose text does not start with a
        capital letter or a digit;
      - any other line: an indented line, a sub-bullet, a paragraph or a continuation.
    A version heading that is not ## [Unreleased] or ## [x.y.z] (with or without
    " - yyyy-mm-dd") fails as well.

    Runs in Windows PowerShell 5.1 and PowerShell 7. It ends with an error that names
    every problem by file and line.

.PARAMETER Path
    The changelog. Default: CHANGELOG.md in the repository root.

.PARAMETER Section
    Check this section only, dated or not: Unreleased or a version (x.y.z). Fails when
    the changelog has no such section.

.PARAMETER MaxLength
    The longest change, in characters, without the leading "- ". Default 140.
#>
[CmdletBinding()]
param(
    [string]$Path,
    [string]$Section,
    [ValidateRange(40, 400)]
    [int]$MaxLength = 140
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if (-not $Path) {
    $Path = Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'CHANGELOG.md'
}
if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "No changelog at $Path." }
if ($Section -and $Section -ne 'Unreleased' -and $Section -notmatch '^\d+\.\d+\.\d+$') {
    throw "Section '$Section' is neither Unreleased nor a three-part version."
}

$headings = @('Security', 'New', 'Improved', 'Fixed')
$lines = [System.IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Path).ProviderPath, [System.Text.Encoding]::UTF8)
$name = Split-Path -Leaf $Path
$problems = New-Object System.Collections.Generic.List[string]
$checked = 0
$found = $false

$inSection = $false
$sectionName = $null
$current = $null        # the ### heading the next change belongs to
$lastIndex = -1         # its place in $headings
$changes = 0            # changes under $current
$currentLine = 0

function Add-Problem([int]$LineNumber, [string]$Text) { $problems.Add(('{0}:{1}: {2}' -f $name, $LineNumber, $Text)) }

function Close-Heading {
    if ($script:current -and $script:changes -eq 0) {
        Add-Problem $script:currentLine "heading '### $($script:current)' has no changes; leave it out."
    }
    $script:current = $null
    $script:changes = 0
}

for ($i = 0; $i -lt $lines.Length; $i++) {
    $line = $lines[$i]
    $number = $i + 1

    if ($line -match '^## ') {
        if ($inSection) { Close-Heading }
        $inSection = $false
        if ($line -match '^## \[Unreleased\]\s*$') {
            $sectionName = 'Unreleased'; $dated = $false
        } elseif ($line -match '^## \[(\d+\.\d+\.\d+)\](\s+-\s+\d{4}-\d{2}-\d{2})?\s*$') {
            $sectionName = $Matches[1]; $dated = [bool]$Matches[2]
        } else {
            Add-Problem $number "a version heading is '## [Unreleased]' or '## [x.y.z] - yyyy-mm-dd'."
            continue
        }
        if ($Section) { $inSection = ($sectionName -eq $Section) } else { $inSection = -not $dated }
        if ($inSection) { $found = $true; $checked++ }
        $lastIndex = -1
        continue
    }
    if (-not $inSection) { continue }

    if ($line.Trim().Length -eq 0) { continue }

    if ($line -match '^### (.*)$') {
        Close-Heading
        $heading = $Matches[1].Trim()
        $index = [Array]::IndexOf($headings, $heading)
        if ($index -lt 0) {
            Add-Problem $number "heading '### $heading' is not one of: $($headings -join ', ')."
        } elseif ($index -le $lastIndex) {
            Add-Problem $number "heading '### $heading' comes twice or out of order (order: $($headings -join ', '))."
        } else {
            $lastIndex = $index
        }
        $current = $heading
        $currentLine = $number
        continue
    }

    if ($line -match '^-') {
        # A change is "- " followed by its text; "-text" is refused, so the notes never drop a line.
        $text = ''
        if ($line -match '^- (.*)$') { $text = $Matches[1].TrimEnd() }
        elseif ($line.TrimEnd() -ne '-') { Add-Problem $number 'a change starts with "- " (a dash and a space).' }
        if (-not $current) { Add-Problem $number 'a change comes before the first heading.' }
        else { $changes++ }
        if ($text.Length -eq 0) {
            Add-Problem $number 'the change is empty.'
        } else {
            if ($text.Length -gt $MaxLength) { Add-Problem $number "the change has $($text.Length) characters; at most $MaxLength." }
            if ($text -cnotmatch '^[A-Z0-9]') { Add-Problem $number 'a change starts with a capital letter or a digit.' }
        }
        continue
    }

    Add-Problem $number 'only headings and one-line changes ("- ...") belong here: no indented line, sub-bullet or paragraph.'
}
if ($inSection) { Close-Heading }

if ($Section -and -not $found) { throw "$name has no section [$Section]." }
if ($problems.Count -gt 0) {
    foreach ($p in $problems) { Write-Host "    $p" -ForegroundColor Red }
    throw "$name has $($problems.Count) format problem(s); see above."
}
Write-Host "    $name`: $checked section(s) checked, format OK"
