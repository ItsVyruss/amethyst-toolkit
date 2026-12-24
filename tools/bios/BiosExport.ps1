# Shared SCEWIN export reader. Files are handled as Latin-1 so every byte survives a round trip.
$Latin1 = [Text.Encoding]::GetEncoding(28591)
$OptionRx = '^(Options\s*=|\s+)(\*?)\[([0-9A-Fa-f]+)\](.*?)(\t//.*)?\r?$'

function Read-ExportLines([string]$Path) {
    , ([IO.File]::ReadAllText((Resolve-Path -LiteralPath $Path).ProviderPath, $Latin1) -split "`n")
}
function Get-LooseText([string]$Text) {
    $t = ($Text -replace '\s', '').ToLowerInvariant()
    if ($t -eq 'enabled') { 'enable' } elseif ($t -eq 'disabled') { 'disable' } else { $t }
}
# Every active "Setup Question" block, with the line numbers that hold its value.
function Get-Settings([string[]]$Lines) {
    $all = New-Object Collections.Generic.List[object]
    $s = $null
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        $line = $Lines[$i].TrimEnd("`r")
        if ($line -match '^Setup Question\s*=(.*)$') {
            $name = ((($Matches[1] -split "`t//")[0] -replace '\{\w+#\s*', '') -replace '\s+', ' ').Trim()
            $s = [pscustomobject]@{ Name = $name; Help = ''; Token = ''; Offset = ''; Options = (New-Object Collections.Generic.List[object]); ValueLine = -1; Value = ''; Line = $i }
            $all.Add($s)
        }
        elseif (-not $line.Trim()) { $s = $null }
        elseif ($s) {
            if ($line -match $OptionRx -and ($s.Options.Count -or $line.StartsWith('Options'))) {
                $s.Options.Add([pscustomobject]@{ Line = $i; Selected = ($Matches[2] -eq '*'); Code = $Matches[3]; Label = $Matches[4].Trim() })
            }
            elseif ($line -match '^Value\s*=(.*)$') { $s.ValueLine = $i; $s.Value = ($Matches[1] -split "`t//")[0].Trim() }
            elseif ($line -match '^(Help String|Token|Offset)\s*=(.*)$') {
                $v = ($Matches[2] -split "`t//")[0].Trim()
                switch ($Matches[1]) { 'Help String' { $s.Help = $v } 'Token' { $s.Token = $v } 'Offset' { $s.Offset = $v } }
            }
        }
    }
    , $all
}
function Get-Current($Setting) {
    if ($Setting.Options.Count) { (@($Setting.Options | Where-Object Selected) | ForEach-Object { $_.Label }) -join ' + ' } else { $Setting.Value }
}
function Get-ProtectedReason($Setting, $Policy) {
    if ($Setting.Name -match $Policy.protectedName) { "name matches '$($Matches[0])'" }
    elseif ($Setting.Help -match $Policy.protectedHelp) { "help text mentions '$($Matches[0])'" }
}
function Read-Preset([string]$Kind) {
    Get-Content (Join-Path $PSScriptRoot "..\..\profiles\bios\am5-$Kind.json") -Raw | ConvertFrom-Json
}
