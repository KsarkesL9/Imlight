# Puts the helpers' button (Client.lua) into the game's Root.wad; -Remove takes it out. The server's side comes with the server.
# The script takes the place of an unused KingsIsle script in the archive, so no other file in it moves.
# Run it again after a game update. Take it out before playing on the official server.
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$wad = (Get-Content "$root\imlight-install.json" -Raw | ConvertFrom-Json).RootWad
$slot = 'Scripts/HelperScripts/GetPath.lua'
$backup = "$root\Backup-przed-przyciskiem"
if (Get-Process Imlight.Director, WizardGraphicalClient -ErrorAction SilentlyContinue) { throw 'Close the game and stop the server first.' }

function Copy-Checked($from, $to) {
    Copy-Item $from $to -Force
    if ((Get-FileHash $from).Hash -ne (Get-FileHash $to).Hash) { throw "Copy failed: $to" }
}

# The checksum the game's archives use: CRC-32 that starts at 0 and is not inverted.
function Get-WadCrc([byte[]]$data) {
    [long]$crc = 0
    foreach ($b in $data) {
        $crc = $crc -bxor $b
        for ($i = 0; $i -lt 8; $i++) { $crc = if ($crc -band 1) { ($crc -shr 1) -bxor 0xEDB88320L } else { $crc -shr 1 } }
    }
    [uint32]$crc
}
function Set-WadScript($file, [byte[]]$data) {
    $stream = [IO.File]::Open($file, 'Open', 'ReadWrite', 'None')
    try {
        $table = New-Object byte[] 16MB
        $read = $stream.Read($table, 0, $table.Length)
        $latin = [Text.Encoding]::GetEncoding(28591)
        if ($latin.GetString($table, 0, 5) -ne 'KIWAD') { throw 'Root.wad is not a game archive.' }
        # An entry is offset, size, packed size, packed (1 byte), checksum, name length, name.
        $entry = $latin.GetString($table, 0, $read).IndexOf("$slot`0", [StringComparison]::Ordinal) - 21
        if ($entry -lt 0 -or [BitConverter]::ToUInt32($table, $entry + 17) -ne $slot.Length + 1) { throw "Root.wad has no $slot." }
        $offset = [BitConverter]::ToUInt32($table, $entry)
        $room = [BitConverter]::ToUInt32($table, $entry + 8)
        if ($table[$entry + 12] -ne 1 -or $data.Length -gt $room) { throw "The script does not fit in $slot ($room bytes)." }
        $head = [BitConverter]::GetBytes([uint32]$data.Length) + [BitConverter]::GetBytes([uint32]::MaxValue) + [byte]0 +
            [BitConverter]::GetBytes((Get-WadCrc $data))
        $stream.Position = $offset; $stream.Write($data, 0, $data.Length)
        $stream.Position = $entry + 4; $stream.Write([byte[]]$head, 0, $head.Length)
    } finally { $stream.Dispose() }
}
$wadBackup = "$backup\Root.wad"
$wadStamp = "$backup\Root.wad.installed.txt"
# Whether the game still has the archive this script made. False after a game update, whose archive must not be rolled back.
$ours = (Test-Path $wadStamp) -and (Get-FileHash $wad).Hash -eq (Get-Content $wadStamp)

if ($Remove) {
    if ($ours) { Copy-Checked $wadBackup $wad; Remove-Item $wadStamp } else { 'Root.wad is not the one installed here; left as it is.' }
    'Removed.'; return
}
New-Item -ItemType Directory $backup -Force | Out-Null
if (-not $ours) { Copy-Checked $wad $wadBackup }
# Made beside the archive and swapped in whole, so a failure halfway leaves the game's own file.
Copy-Checked $wadBackup "$wad.new"
Set-WadScript "$wad.new" ([IO.File]::ReadAllBytes("$PSScriptRoot\Client.lua"))
$made = (Get-FileHash "$wad.new").Hash
Move-Item "$wad.new" $wad -Force
$made | Set-Content $wadStamp
"Installed into $wad"
