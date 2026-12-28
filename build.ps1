# build.ps1 - compile the C# (native .NET Framework 4.8) Memory Bubble into a single small exe.
# Uses only the C# compiler shipped with Windows; no SDK or NuGet package is required.
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $dir 'src'
$out = Join-Path $dir 'MemoryBubble.exe'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe not found: $csc" }

# Ensure UTF-8 with BOM for all C# sources (the built-in compiler on a Chinese locale may otherwise mis-read UTF-8 literals).
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
Get-ChildItem -LiteralPath $srcDir -Filter *.cs -File | ForEach-Object {
    $text = [System.IO.File]::ReadAllText($_.FullName, [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText($_.FullName, $text, $utf8Bom)
}

$files = @(Get-ChildItem -LiteralPath $srcDir -Filter *.cs -File | Sort-Object Name | ForEach-Object { $_.FullName })
if ($files.Count -eq 0) { throw 'No .cs files found under src' }

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/codepage:65001',
    ('/win32icon:' + (Join-Path $dir 'bubble.ico')),
    ('/win32manifest:' + (Join-Path $dir 'app.manifest')),
    ('/out:' + $out),
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Xml.dll',
    '/reference:Microsoft.CSharp.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll'
) + $files

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw ('csc failed with exit code ' + $LASTEXITCODE) }
$fi = Get-Item -LiteralPath $out
Write-Output ('BUILD OK: ' + $fi.FullName + '  bytes=' + $fi.Length + ' (' + [Math]::Round($fi.Length / 1KB, 1) + ' KB)')
