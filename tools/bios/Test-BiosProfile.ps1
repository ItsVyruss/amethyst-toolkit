<# Compares a profile with the original SCEWIN export. Exit code 0 = PASS, 1 = FAIL.
   Only settings listed in the preset profiles\bios\am5-<kind>.json may differ, and only to the listed value.
   Protected memory and voltage settings, and anything unknown, fail even if someone adds them to the list. #>
param([Parameter(Mandatory)][string]$Original, [Parameter(Mandatory)][string]$Profile,
      [Parameter(Mandatory)][ValidateSet('daily', 'extreme')][string]$Kind, [string]$Report)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\BiosExport.ps1"
$policy = Get-Content "$PSScriptRoot\am5-policy.json" -Raw | ConvertFrom-Json
$preset = Read-Preset $Kind
$errors = New-Object Collections.Generic.List[string]
$rows = New-Object Collections.Generic.List[string]
$a = Read-ExportLines $Original
$b = Read-ExportLines $Profile
$sa = Get-Settings $a
$sb = Get-Settings $b
if ($sa.Count -eq 0) { $errors.Add('The original has no settings: not a SCEWIN export.') }

# With selections and values blanked, both files must be identical. So names, options, tokens and the BIOS checksum
# are untouched, and putting the original selections back always recreates the original file.
$blank = { param($l) if ($l -match $OptionRx) { $l -replace '^(Options\s*=|\s+)\*?\[', '$1[' } else { $l -replace '^(Value\s*=)[^\t\r]*', '$1' } }
if ($a.Count -ne $b.Count -or $sa.Count -ne $sb.Count) { $errors.Add('Lines or settings were added or removed.') }
else {
    $known = New-Object Collections.Generic.HashSet[int]
    foreach ($s in $sa) { foreach ($o in $s.Options) { [void]$known.Add($o.Line) }; if ($s.ValueLine -ge 0) { [void]$known.Add($s.ValueLine) } }
    for ($i = 0; $i -lt $a.Count; $i++) {
        if ($a[$i] -ceq $b[$i]) { continue }
        if (-not $known.Contains($i) -or (& $blank $a[$i]) -cne (& $blank $b[$i])) { $errors.Add("Line $($i + 1) changed outside a setting's value.") }
    }
    for ($n = 0; $n -lt $sa.Count; $n++) {
        $x = $sa[$n]; $y = $sb[$n]
        $changed = @($x.Options | ForEach-Object { $_.Line }) + $x.ValueLine | Where-Object { $_ -ge 0 -and $a[$_] -cne $b[$_] }
        if (-not $changed) { continue }
        $id = "$($x.Name) [$($x.Token)/$($x.Offset)]"
        $from = Get-Current $x; $to = Get-Current $y
        $rule = @($preset.settings | Where-Object { $_.name -eq $x.Name })
        $why = Get-ProtectedReason $x $policy
        if ($why) { $errors.Add("PROTECTED setting changed: $id, $from -> $to ($why)."); $verdict = 'PROTECTED' }
        elseif (-not $rule) { $errors.Add("UNKNOWN setting changed: $id, $from -> $to."); $verdict = 'UNKNOWN' }
        elseif (@($y.Options | Where-Object Selected).Count -ne 1 -or (Get-LooseText $to) -ne (Get-LooseText $rule[0].value)) { $errors.Add("Wrong value: $id is '$to', expected '$($rule[0].value)'."); $verdict = 'WRONG VALUE' }
        else { $verdict = 'ok' }
        $rows.Add("| $id | $from | $to | $verdict | $(if ($rule) { $rule[0].section }) | $(if ($rule) { $rule[0].note }) |")
    }
}
$protected = @($sa | Where-Object { Get-ProtectedReason $_ $policy }).Count
$result = if ($errors.Count) { 'FAIL' } else { 'PASS' }
$text = @("# $(Split-Path $Profile -Leaf): $result", '',
    "- Settings compared: $($sa.Count). Changed: $($rows.Count). Protected: $protected.",
    "- Original SHA-256: $((Get-FileHash -LiteralPath $Original).Hash)",
    "- Original recoverable: $(if ($errors | Where-Object { $_ -match '^Line|added or removed|no settings' }) { 'NO' } else { 'yes, only selections differ' })", '')
if ($errors.Count) { $text += '## Errors', ''; $text += $errors | ForEach-Object { "- $_" }; $text += '' }
$text += '## Before and after', '', '| Setting | Before | After | Status | Section | Note |', '|---|---|---|---|---|---|'
$text += $rows
if ($Report) { Set-Content -LiteralPath $Report -Value $text -Encoding UTF8 }
$text | Write-Host
if ($errors.Count) { exit 1 }
exit 0
