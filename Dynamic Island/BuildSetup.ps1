param(
    [string]$OutputPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Dynamic Island Setup.exe'),
    [switch]$RebuildApp
)

$ErrorActionPreference = 'Stop'

$appExe = Join-Path $PSScriptRoot 'Dynamic Island.exe'
if ($RebuildApp -or -not (Test-Path $appExe)) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -OutputPath $appExe
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$icon = Join-Path $PSScriptRoot 'Island.ico'
$manifest = Join-Path $PSScriptRoot 'Island.manifest'
$setupCs = Join-Path $PSScriptRoot 'Setup.cs'

$gzPath = Join-Path $env:TEMP 'DynamicIsland.exe.gz'
try {
    $inStream = [System.IO.File]::OpenRead($appExe)
    $outStream = [System.IO.File]::Create($gzPath)
    $gzStream = New-Object System.IO.Compression.GZipStream($outStream, [System.IO.Compression.CompressionLevel]::Optimal)
    try {
        $inStream.CopyTo($gzStream)
    }
    finally {
        $gzStream.Dispose()
        $outStream.Dispose()
        $inStream.Dispose()
    }

    $references = @(
        'System.Windows.Forms.dll',
        'System.Drawing.dll',
        'Microsoft.CSharp.dll'
    ) | ForEach-Object { '/reference:' + (Join-Path $framework $_) }

    & $compiler /nologo /warn:4 /target:winexe /optimize+ `
        "/out:$OutputPath" `
        "/win32manifest:$manifest" `
        "/win32icon:$icon" `
        "/resource:$gzPath,DynamicIsland.exe.gz" `
        @references `
        $setupCs

    if ($LASTEXITCODE -ne 0) {
        throw "Setup compilation failed with exit code $LASTEXITCODE."
    }

    $info = Get-Item $OutputPath
    Write-Output ("Built setup: {0} ({1:N0} bytes)" -f $info.FullName, $info.Length)
}
finally {
    if (Test-Path $gzPath) {
        Remove-Item $gzPath -Force -ErrorAction SilentlyContinue
    }
}
