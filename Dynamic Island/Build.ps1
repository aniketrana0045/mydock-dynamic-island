param([string]$OutputPath = (Join-Path $PSScriptRoot 'Dynamic Island.exe'), [string]$LauncherOutputPath)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
$references = @('System.Windows.Forms.dll', 'System.Drawing.dll', 'Microsoft.CSharp.dll', 'System.Runtime.WindowsRuntime.dll', 'System.Xaml.dll',
    'System.Net.Http.dll', 'System.Web.Extensions.dll', 'System.Security.dll', 'System.Management.dll') |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$references += @('WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll', 'UIAutomationClient.dll', 'UIAutomationTypes.dll') |
    ForEach-Object { '/reference:' + (Join-Path $wpf $_) }
$manifest = Join-Path $PSScriptRoot 'Island.manifest'
$icon = Join-Path $PSScriptRoot 'Island.ico'
$alert = Join-Path $PSScriptRoot 'mixkit-guitar-notification-alert-2320.wav'
$files = @('Island.cs', 'IslandTools.cs', 'IslandNotes.cs', 'IslandActivities.cs', 'IslandAlarms.cs', 'IslandCompletion.cs', 'IslandPreferences.cs', 'IslandLyrics.cs', 'ArtworkPalette.cs',
    'TimerWheel.cs', 'BluetoothDevices.cs', 'WindowsIntegration.cs', 'IslandStartup.cs', 'AudioSpectrum.cs', 'IslandLevels.cs',
    'IslandMusic.cs', 'IslandSavedPlayer.cs', 'SpotifyTabBridge.cs', 'IslandCalls.cs', 'EverythingSearch.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
& $compiler /nologo /target:winexe /optimize+ "/out:$OutputPath" "/win32manifest:$manifest" "/win32icon:$icon" "/resource:$alert,DockIsland.Alert.wav" @references @files
if ($LASTEXITCODE -ne 0) { throw "Island compilation failed with exit code $LASTEXITCODE." }

if ($LauncherOutputPath) {
    $forms = Join-Path $framework 'System.Windows.Forms.dll'
    $launcher = Join-Path $PSScriptRoot 'PortableDockLauncher.cs'
    & $compiler /nologo /target:winexe /optimize+ "/out:$LauncherOutputPath" "/reference:$forms" "/win32icon:$icon" $launcher
    if ($LASTEXITCODE -ne 0) { throw "Dock launcher compilation failed with exit code $LASTEXITCODE." }
}
