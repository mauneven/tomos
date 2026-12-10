param(
    [Parameter(Mandatory = $true)]
    [string]$InputCsv,

    [Parameter(Mandatory = $true)]
    [string]$OutputCsv,

    [string]$ReferenceCsv = "app\Assets\Screenshots\listingData-Tomos.csv"
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path $InputCsv)) { throw "InputCsv not found: $InputCsv" }
if (-not (Test-Path $ReferenceCsv)) { throw "ReferenceCsv not found: $ReferenceCsv" }

$rows = Import-Csv $InputCsv
$refRows = Import-Csv $ReferenceCsv

$byField = @{}
foreach ($r in $rows) { $byField[$r.Field] = $r }
$refByField = @{}
foreach ($r in $refRows) { $refByField[$r.Field] = $r }

$langs = ($rows[0].PSObject.Properties |
    Where-Object { $_.Name -notin @("Field", "ID", "Type (Type)", "default") } |
    ForEach-Object { $_.Name })

Write-Host "Found $($langs.Count) language columns for Tomos: $($langs -join ', ')"

# 1. Propagate uploaded en-us CDN URLs for logos & text-free hero across all languages
$sharedFields = @("StoreLogo1080x1080", "StoreLogo720x1080", "StoreLogo300x300", "PromoImage1920x1080")
foreach ($f in $sharedFields) {
    if (-not $byField.ContainsKey($f)) { continue }
    $enVal = $byField[$f]."en-us"
    if ([string]::IsNullOrWhiteSpace($enVal)) {
        Write-Warning "Field '$f' is empty in en-us — skipping propagation."
        continue
    }
    foreach ($l in $langs) {
        if ($l -eq "en-us") { continue }
        $byField[$f].$l = $enVal
    }
    Write-Host "Propagated $f -> all $($langs.Count) languages"
}

# 2. Fill all localized text fields from ReferenceCsv (Descriptions, ShortDescriptions, ReleaseNotes, Captions, Features, SearchTerms)
$textFields = @(
    "Title", "Description", "ShortDescription", "ReleaseNotes", "DevStudio",
    "CopyrightTrademarkInformation", "AdditionalLicenseTerms", "OverrideLogosForWin10",
    "DesktopScreenshotCaption1", "DesktopScreenshotCaption2", "DesktopScreenshotCaption3", "DesktopScreenshotCaption4", "DesktopScreenshotCaption5",
    "Feature1", "Feature2", "Feature3", "Feature4", "Feature5", "Feature6", "Feature7",
    "SearchTerm1", "SearchTerm2", "SearchTerm3", "SearchTerm4", "SearchTerm5", "SearchTerm6", "SearchTerm7"
)
foreach ($f in $textFields) {
    if (-not ($byField.ContainsKey($f) -and $refByField.ContainsKey($f))) { continue }
    foreach ($l in $langs) {
        if ($refByField[$f].PSObject.Properties.Name -contains $l) {
            $v = $refByField[$f].$l
            if (-not [string]::IsNullOrWhiteSpace($v)) { $byField[$f].$l = $v }
        }
    }
}

$rows | Export-Csv -Path $OutputCsv -NoTypeInformation -Encoding UTF8
Write-Host "PATCHED_TOMOS_CSV_OK -> $OutputCsv"
