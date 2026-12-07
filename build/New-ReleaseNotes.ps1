<#
.SYNOPSIS
    Writes the release notes of a version from its section in CHANGELOG.md.

.DESCRIPTION
    The notes are short: one sentence that counts the changes, the changes themselves under
    Security, New, Improved and Fixed (one line each, as in the changelog), how to download
    and verify the MSI with the SHA-256 file attached to the release, how to install or
    upgrade, and links to the full changelog, SECURITY.md and the product page. The release workflow
    publishes the file as the release's text and adds the MSI's product code below it.

    The section is checked first with Test-Changelog.ps1, so it has the changelog's format.
    The links and the publisher come from the product's own constants (ProductInfo.cs): the
    source repository at the version's tag, and the product page. Nothing is read from the network.

    Runs in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER Version
    The version, x.y.z. Its changelog section is "## [x.y.z]" (with or without a date).

.PARAMETER Unreleased
    Read the section "## [Unreleased]" instead, for a preview before the version's heading
    is written. The notes still name -Version.

.PARAMETER Path
    The changelog. Default: CHANGELOG.md in the repository root.

.PARAMETER OutFile
    Where to write the notes. Default: docs\releases\<Version>.md in the repository.

.PARAMETER Unsigned
    Say that the MSI is not signed, and leave out the signature check.

.PARAMETER Force
    Overwrite an existing file.

.EXAMPLE
    .\build\New-ReleaseNotes.ps1 -Version 1.2.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [switch]$Unreleased,
    [string]$Path,
    [string]$OutFile,
    [switch]$Unsigned,
    [switch]$Force
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$changelog = $Path
if (-not $changelog) { $changelog = Join-Path $root 'CHANGELOG.md' }
$changelog = (Resolve-Path -LiteralPath $changelog).ProviderPath
$productInfo = Join-Path $root 'src\EndpointToolbelt.Contracts\ProductInfo.cs'
if (-not $OutFile) { $OutFile = Join-Path $root "docs\releases\$Version.md" }
# A relative path is taken from the current PowerShell location, not the process's folder.
$OutFile = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($OutFile)
if ((Test-Path -LiteralPath $OutFile) -and -not $Force) { throw "$OutFile exists; use -Force to replace it." }

$section = $Version
if ($Unreleased) { $section = 'Unreleased' }

# The section must have the changelog's format; this throws with every problem named.
& (Join-Path $PSScriptRoot 'Test-Changelog.ps1') -Path $changelog -Section $section | Out-Null

# The product's own addresses.
$source = [System.IO.File]::ReadAllText($productInfo)
function Get-Constant([string]$Name, [string]$Pattern) {
    $m = [regex]::Match($source, 'const string ' + $Name + ' = "(' + $Pattern + ')"', 'None', [TimeSpan]::FromSeconds(2))
    if (-not $m.Success) { throw "ProductInfo.cs has no constant $Name of the form $Pattern." }
    $m.Groups[1].Value
}
$sourceUrl = (Get-Constant 'SourceUrl' 'https://[^"]+').TrimEnd('/')
$productUrl = Get-Constant 'ProductsUrl' 'https://[^"]+'
$publisher = Get-Constant 'Publisher' '[A-Za-z][A-Za-z0-9 ]*'
$tagUrl = "$sourceUrl/blob/v$Version"

# The changes, by heading, in the changelog's order.
$order = @('Security', 'New', 'Improved', 'Fixed')
$groups = @{}
foreach ($h in $order) { $groups[$h] = New-Object System.Collections.Generic.List[string] }
$lines = [System.IO.File]::ReadAllLines($changelog, [System.Text.Encoding]::UTF8)
$inSection = $false
$current = $null
foreach ($line in $lines) {
    if ($line -match '^## \[([^\]]+)\]') { $inSection = ($Matches[1] -eq $section); $current = $null; continue }
    if (-not $inSection) { continue }
    if ($line -match '^### (.+)$') { $current = $Matches[1].Trim(); continue }
    if ($line -match '^- (.+)$' -and $current) { $groups[$current].Add($Matches[1].TrimEnd()) }
}
$total = 0
foreach ($h in $order) { $total += $groups[$h].Count }
if ($total -eq 0) { throw "The changelog section [$section] has no changes." }

function Format-Count([int]$Count, [string]$One, [string]$Many) {
    if ($Count -eq 1) { "1 $One" } else { "$Count $Many" }
}
$parts = @()
if ($groups['Security'].Count) { $parts += Format-Count $groups['Security'].Count 'security fix' 'security fixes' }
if ($groups['New'].Count) { $parts += Format-Count $groups['New'].Count 'new feature' 'new features' }
if ($groups['Improved'].Count) { $parts += Format-Count $groups['Improved'].Count 'improvement' 'improvements' }
if ($groups['Fixed'].Count) { $parts += Format-Count $groups['Fixed'].Count 'fix' 'fixes' }
$summary = if ($parts.Count -eq 1) { $parts[0] } else { ($parts[0..($parts.Count - 2)] -join ', ') + ' and ' + $parts[-1] }

$msi = "EndpointToolbelt-$Version-x64.msi"
$out = New-Object System.Collections.Generic.List[string]
$out.Add("Endpoint Toolbelt $Version brings $summary.")
foreach ($h in $order) {
    if ($groups[$h].Count -eq 0) { continue }
    $out.Add('')
    $out.Add("## $h")
    foreach ($c in $groups[$h]) { $out.Add("- $c") }
}
$out.Add('')
$out.Add('## Download and verify')
$out.Add('')
if ($Unsigned) {
    $out.Add("``$msi`` and its ``.sha256`` are attached below. The MSI is not signed.")
    $out.Add('')
    $out.Add('```powershell')
    $out.Add("(Get-FileHash .\$msi -Algorithm SHA256).Hash   # compare with the .sha256")
    $out.Add('```')
} else {
    $out.Add("``$msi`` and its ``.sha256`` are attached below. The MSI and the programs in it are signed by $publisher")
    $out.Add("(compare the subject ``O=$publisher``, not the thumbprint: the certificate is renewed daily).")
    $out.Add('')
    $out.Add('```powershell')
    $out.Add("(Get-FileHash .\$msi -Algorithm SHA256).Hash   # compare with the .sha256")
    $out.Add("Get-AuthenticodeSignature .\$msi | Format-List Status, SignerCertificate")
    $out.Add('```')
}
$out.Add('')
$out.Add('## Install or upgrade')
$out.Add('')
$out.Add("``msiexec /i $msi /qn`` installs it or upgrades an earlier version in place; settings, results and history stay.")
$out.Add("Intune and the settings: [deployment guide]($tagUrl/docs/deployment.md). All changes: [changelog]($tagUrl/CHANGELOG.md). To report a vulnerability: [SECURITY.md]($tagUrl/SECURITY.md). More: [product page]($productUrl).")

$folder = Split-Path -Parent $OutFile
if ($folder -and -not (Test-Path -LiteralPath $folder)) { $null = New-Item -ItemType Directory -Path $folder }
[System.IO.File]::WriteAllText($OutFile, (($out -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host "    $OutFile ($($out.Count) lines)"
