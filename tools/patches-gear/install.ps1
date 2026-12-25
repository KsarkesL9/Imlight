# Puts Patches' gear crafting (Patches.wad: a reagent, recipes and their texts) into the game's Root.wad; -Remove takes
# it out. The server has the same files inside it. Every player of the server needs this, and again after a game update.
# Take it out before playing on the official server.
# -Wad names the Root.wad of a game on a computer without this server.
param([string]$Wad, [switch]$Remove)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..").Path
if (-not $Wad) { $Wad = (Get-Content "$root\imlight-install.json" -Raw | ConvertFrom-Json).RootWad; $backup = "$root\Backup-przed-Patches" }
else { $Wad = (Resolve-Path $Wad).Path; $backup = "$(Split-Path $Wad)\Backup-przed-Patches" }
if (Get-Process Imlight.Director, WizardGraphicalClient -ErrorAction SilentlyContinue) { throw 'Close the game and stop the server first.' }

function Copy-Checked($from, $to) {
    Copy-Item $from $to -Force
    if ((Get-FileHash $from).Hash -ne (Get-FileHash $to).Hash) { throw "Copy failed: $to" }
}

Add-Type -Path "$PSScriptRoot\PatchesWad.cs"
$wadBackup = "$backup\Root.wad"
$wadStamp = "$backup\Root.wad.installed.txt"
# Whether the game still has the archive this script made. False after a game update or another change to it.
$ours = (Test-Path $wadStamp) -and (Get-FileHash $Wad).Hash -eq (Get-Content $wadStamp)

if ($Remove) {
    if ($ours) { Copy-Checked $wadBackup "$Wad.new" }
    else {
        # Something else changed the archive since: only this script's files are taken out of it.
        Copy-Checked $Wad "$Wad.new"
        [PatchesWad]::Remove("$Wad.new")
    }
    Move-Item "$Wad.new" $Wad -Force
    if (Test-Path $wadStamp) { Remove-Item $wadStamp }
    'Removed.'; return
}
New-Item -ItemType Directory $backup -Force | Out-Null
# The backup never holds this script's own files, even when another change to the archive came after them.
if (-not $ours) { Copy-Checked $Wad $wadBackup; [PatchesWad]::Remove($wadBackup) }
# Made beside the archive and swapped in whole, so a failure halfway leaves the game's own file.
Copy-Checked $wadBackup "$Wad.new"
[PatchesWad]::Install("$Wad.new", "$PSScriptRoot\Patches.wad")
$made = (Get-FileHash "$Wad.new").Hash
Move-Item "$Wad.new" $Wad -Force
$made | Set-Content $wadStamp
"Installed into $Wad"
