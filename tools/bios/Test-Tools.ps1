<# Self-test with a made-up export: a good profile passes and every kind of tampering fails. #>
$ErrorActionPreference = 'Stop'
$dir = Join-Path ([IO.Path]::GetTempPath()) "amethyst-bios-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $dir | Out-Null
$enc = [Text.Encoding]::GetEncoding(28591)
$n = 0
function New-Block($name, $help, $options) {
    $script:n++
    $head = "Setup Question`t= $name", "Help String`t= $help", ("Token`t={0:X2}`t// Do NOT change this line" -f $script:n), "Offset`t=$script:n", "Width`t=01"
    (@($head) + $options + '') -join "`r`n"
}
$auto = "Options`t=[00]Disabled`t// Move `"*`" to the desired Option", '         [01]Enabled', '         *[0F]Auto'
$text = @("// AMISCE Utility. Ver 5.05`r`nHIICrc32= 1234`r`n",
    (New-Block '{a3# PM L1 SS' "Link power $([char]0xB5)s" $auto), (New-Block 'PM L1 SS' 'Second copy' $auto), (New-Block 'PSPP Policy' 'x' $auto), (New-Block 'L1 Stride Prefetcher' 'x' $auto),
    (New-Block 'Global C-state Control' 'x' $auto), (New-Block 'Memory Context Restore' 'x' $auto), (New-Block 'Odd Thing' 'Raises the voltage' $auto),
    (New-Block 'Mystery' 'x' $auto), (New-Block 'FCH Spread Spectrum' 'x' $auto), (New-Block 'CPU Spread Spectrum Clocking' 'x' $auto), (New-Block 'VDDG CCD Voltage' 'mV' "Value`t=<900>"), (New-Block 'Tcl' 'x' "Value`t=<30>")) -join "`r`n"
$export = "$dir\in.txt"
[IO.File]::WriteAllText($export, $text, $enc)
$bad = 0
function Assert($name, $ok) { if ($ok) { "ok    $name" } else { "FAIL  $name"; $script:bad++ } }
try {
    & "$PSScriptRoot\New-BiosProfiles.ps1" -Export $export -OutDir "$dir\out" 6>$null
    Assert 'profiles build and pass' ($LASTEXITCODE -eq 0)
    $good = [IO.File]::ReadAllText("$dir\out\EXTREME_PERFORMANCE.txt", $enc)
    Assert 'original is byte-identical' ((Get-FileHash $export).Hash -eq (Get-FileHash "$dir\out\ORIGINAL_UNMODIFIED.txt").Hash)
    Assert 'both PM L1 SS copies, PSPP, FCH spread spectrum and a prefetcher changed' (([regex]::Matches($good, '\*\[00\]').Count -eq 4) -and ([regex]::Matches($good, '\*\[01\]').Count -eq 1))
    Assert 'opt-in settings are left out by default' ((Get-Content "$dir\out\EXTREME_PERFORMANCE.report.md" -Raw) -match 'Global C-state Control: not set')
    function Move-Star($t, $name) { [regex]::Replace($t, "(?s)(= $([regex]::Escape($name))\r\n.*?)=\[00\](.*?)\*\[0F\]", '$1=*[00]$2[0F]', 'None') }
    $cases = [ordered]@{
        'memory setting'      = Move-Star $good 'Memory Context Restore'
        'voltage in help'     = Move-Star $good 'Odd Thing'
        'CPU spread spectrum' = Move-Star $good 'CPU Spread Spectrum Clocking'
        'unknown setting'     = Move-Star $good 'Mystery'
        'voltage number'      = $good.Replace('<900>', '<950>')
        'memory timing'       = $good.Replace('<30>', '<28>')
        'BIOS checksum'       = $good.Replace('HIICrc32= 1234', 'HIICrc32= 9999')
        'token edited'        = $good.Replace("Token`t=01", "Token`t=77")
        'line removed'        = $good.Replace("Help String`t= Second copy`r`n", '')
        'two options chosen'  = $good.Replace("*[00]Disabled", "*[00]Disabled").Replace("         [0F]Auto", "         *[0F]Auto")
        'option renamed'      = $good.Replace('[01]Enabled', '[01]Enabledx')
    }
    foreach ($c in $cases.Keys) {
        [IO.File]::WriteAllText("$dir\t.txt", $cases[$c], $enc)
        & "$PSScriptRoot\Test-BiosProfile.ps1" -Original $export -Profile "$dir\t.txt" 6>$null
        Assert "rejects: $c" (($cases[$c] -cne $good) -and $LASTEXITCODE -eq 1)
    }
}
finally { Remove-Item -LiteralPath $dir -Recurse -Force }
if ($bad) { exit 1 }
exit 0
