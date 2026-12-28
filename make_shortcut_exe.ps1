# make_shortcut_exe.ps1 - point the desktop "Memory Bubble" shortcut at MemoryBubble.exe.
# The shortcut keeps the original "run as administrator" flag; the exe also self-elevates
# and falls back to the limited (safe-only) mode if UAC is declined.
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$target = Join-Path $dir 'MemoryBubble.exe'
if (-not (Test-Path -LiteralPath $target)) { throw ('TARGET MISSING: ' + $target) }

$desktop = [Environment]::GetFolderPath('Desktop')
$lnkPath = Join-Path $desktop 'Memory Bubble.lnk'
# WScript.Shell can shuffle Arguments/IconLocation when updating an existing .lnk (or a path it has cached).
# Build the shortcut from a brand-new temporary file, then copy the finished .lnk into place.
# No test backup is made by this script; keep any manual backup you want separately.
$tmpLnk = Join-Path $dir ('MemoryBubble_shortcut_' + [Guid]::NewGuid().ToString('N') + '.lnk')
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut($tmpLnk)
$sc.TargetPath = $target
$sc.Arguments = ''
$sc.WorkingDirectory = $dir
$icon = Join-Path $dir 'bubble.ico'
if (Test-Path -LiteralPath $icon) { $sc.IconLocation = ($icon + ',0') } else { $sc.IconLocation = ($target + ',0') }
$sc.Description = 'Desktop RAM bubble (MemoryBubble.exe)'
$sc.WindowStyle = 1
$sc.Save()

# Set RunAsUser in the Shell Link Header LinkFlags at offset 20.
# The real SLDF_RUNAS_USER flag is 0x00002000. (0x20 is HasArguments and would corrupt the link when args are empty.)
$b = [System.IO.File]::ReadAllBytes($tmpLnk)
if ($b.Length -ge 24 -and $b[0] -eq 76 -and $b[1] -eq 0) {
    $flags = [BitConverter]::ToInt32($b, 20)
    if (($flags -band 0x2000) -eq 0) {
        [void][BitConverter]::GetBytes([int]($flags -bor 0x2000)).CopyTo($b, 20)
        [System.IO.File]::WriteAllBytes($tmpLnk, $b)
        Write-Output ('runas flag: set (LinkFlags was ' + $flags + ')')
    } else {
        Write-Output 'runas flag: already set'
    }
    $b2 = [System.IO.File]::ReadAllBytes($tmpLnk)
    $f2 = [BitConverter]::ToInt32($b2, 20)
    Write-Output ('runas readback LinkFlags: ' + $f2 + '  RUNAS=' + (($f2 -band 0x2000) -ne 0))
} else {
    Write-Output 'runas flag: SKIPPED (not a valid shell link header)'
}

$chk = $shell.CreateShortcut($tmpLnk)
$targetOk = ($chk.TargetPath -ieq $target)
$argsOk = ([string]::IsNullOrEmpty($chk.Arguments))
$iconOk = ($chk.IconLocation -ieq ($icon + ',0'))
Write-Output ('temp shortcut check: target=' + $targetOk + ' argsEmpty=' + $argsOk + ' icon=' + $iconOk +
    ' flags=' + $chk.WindowStyle + ' readbackArgs=[' + $chk.Arguments + '] readbackIcon=' + $chk.IconLocation)
if (-not ($targetOk -and $argsOk -and $iconOk)) { Remove-Item -LiteralPath $tmpLnk -Force -ErrorAction SilentlyContinue; throw 'shortcut readback mismatch' }

Copy-Item -LiteralPath $tmpLnk -Destination $lnkPath -Force
Remove-Item -LiteralPath $tmpLnk -Force -ErrorAction SilentlyContinue
Write-Output ('shortcut: ' + $lnkPath)
Write-Output ('target:   ' + $target + ' exists=' + (Test-Path -LiteralPath $target))
