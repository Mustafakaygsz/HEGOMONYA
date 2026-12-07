param(
  [string]$CountriesPath = "Assets/Resources/Data/countries.json",
  [string]$ProvincesPath = "Assets/Resources/Data/provinces.json"
)

$ErrorActionPreference = "Stop"

function Normalize-Tag([string]$tag) {
  if ([string]::IsNullOrWhiteSpace($tag)) { return "" }
  return $tag.Trim().ToUpperInvariant()
}

if (Test-Path $CountriesPath) {
  $countries = Get-Content -Raw $CountriesPath | ConvertFrom-Json
  foreach ($prop in $countries.PSObject.Properties) {
    $c = $prop.Value
    $c.tag = Normalize-Tag $c.tag
    if ([string]::IsNullOrWhiteSpace($c.name)) { $c.name = $c.tag }
  }
  ($countries | ConvertTo-Json -Depth 16) | Set-Content -Encoding UTF8 $CountriesPath
}

if (Test-Path $ProvincesPath) {
  $provinces = Get-Content -Raw $ProvincesPath | ConvertFrom-Json
  foreach ($p in $provinces) {
    $p.owner_tag = Normalize-Tag $p.owner_tag
    if ([string]::IsNullOrWhiteSpace($p.name)) { $p.name = $p.id }
    if ($null -eq $p.ekonomi) { $p.ekonomi = 0 }
    if ($null -eq $p.nufus) { $p.nufus = 0 }
    if ($null -eq $p.sadakat) { $p.sadakat = 100 }
  }
  ($provinces | ConvertTo-Json -Depth 24) | Set-Content -Encoding UTF8 $ProvincesPath
}

Write-Output "Data normalization completed."
