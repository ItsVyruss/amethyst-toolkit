<# Builds ORIGINAL_UNMODIFIED, DAILY_PERFORMANCE and EXTREME_PERFORMANCE as SCEWIN scripts (.txt)
   from one export, using the presets in profiles\bios, then validates them. Nothing is written to the BIOS.
   Default export: the last settings the toolkit read. The scripts can be imported on the BIOS page as backups. #>
param([string]$Export = "$env:LOCALAPPDATA\AmethystToolkit\bios\current.txt", [Parameter(Mandatory)][string]$OutDir, [switch]$IncludeOptIn)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\BiosExport.ps1"
$policy = Get-Content "$PSScriptRoot\am5-policy.json" -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).ProviderPath
$original = Join-Path $OutDir 'ORIGINAL_UNMODIFIED.txt'
$source = (Resolve-Path -LiteralPath $Export).ProviderPath
if ((Test-Path -LiteralPath $original) -and (Get-FileHash $original).Hash -ne (Get-FileHash $source).Hash) { throw "$original is from a different export. Choose another folder." }
if ($source -ne $original) { Copy-Item -LiteralPath $source $original -Force }

$failed = $false
foreach ($kind in 'daily', 'extreme') {
    $preset = Read-Preset $kind
    $lines = Read-ExportLines $original
    $settings = Get-Settings $lines
    $skipped = foreach ($want in $preset.settings) {
        if ($want.optIn -and -not $IncludeOptIn) { "$($want.name): not set, opt-in (use -IncludeOptIn)"; continue }
        $hits = @($settings | Where-Object { $_.Name -eq $want.name })
        if (-not $hits) { "$($want.name): not in this export"; continue }
        foreach ($s in $hits) {
            $why = Get-ProtectedReason $s $policy
            if ($why) { "$($s.Name) [$($s.Token)/$($s.Offset)]: protected ($why)"; continue }
            $target = @($s.Options | Where-Object { (Get-LooseText $_.Label) -eq (Get-LooseText $want.value) })
            if ($target.Count -ne 1) { "$($s.Name) [$($s.Token)/$($s.Offset)]: '$($want.value)' is not offered"; continue }
            if ($target[0].Selected) { "$($s.Name) [$($s.Token)/$($s.Offset)]: already $($want.value)"; continue }
            foreach ($o in $s.Options) {
                $lines[$o.Line] = $lines[$o.Line] -replace '^(Options\s*=|\s+)\*?\[', ('$1' + $(if ($o.Line -eq $target[0].Line) { '*' }) + '[')
            }
        }
    }
    $file = Join-Path $OutDir "$($kind.ToUpper())_PERFORMANCE.txt"
    [IO.File]::WriteAllText($file, ($lines -join "`n"), $Latin1)
    $report = Join-Path $OutDir "$($kind.ToUpper())_PERFORMANCE.report.md"
    & "$PSScriptRoot\Test-BiosProfile.ps1" -Original $original -Profile $file -Kind $kind -Report $report
    if ($LASTEXITCODE -ne 0) { $failed = $true; Remove-Item -LiteralPath $file }
    Add-Content -LiteralPath $report -Encoding UTF8 -Value (@('', '## Considered but not changed', '') + @($skipped | ForEach-Object { "- $_" }))
}
if ($failed) { exit 1 }
exit 0
