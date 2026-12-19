#Requires -Version 7.4
param(
    [ValidateSet('Samples','Generate','Verify')]
    [string]$Stage = 'Generate',
    [Parameter(Mandatory)][string]$UnityEditor,
    [Parameter(Mandatory)][string]$UnityProject,
    [string]$ScratchRoot = ([IO.Path]::GetTempPath())
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = (Resolve-Path -LiteralPath $UnityProject).Path
$editor = (Resolve-Path -LiteralPath $UnityEditor).Path
$evidence = Join-Path $root 'Documentation\Evidence\WP06'
[IO.Directory]::CreateDirectory($evidence) | Out-Null
$env:UPM_CACHE_ROOT = Join-Path $ScratchRoot 'ReWorldBuildTools\upm'
$env:REWORLD_ART_CONFIG = Join-Path $root 'Config'
$env:REWORLD_ART_EVIDENCE = $evidence
$log = Join-Path $evidence ("art-" + $Stage.ToLowerInvariant() + ".log")
# Graphics stays enabled so thumbnails and portfolio previews render actual Unity meshes.
$arguments = @('-batchmode','-quit','-force-d3d11','-projectPath',('"' + $project + '"'),
    '-executeMethod',"ReWorld.Art.Editor.ArtFactory.$Stage",'-logFile',('"' + $log + '"'))
$process = Start-Process -FilePath $editor -ArgumentList $arguments -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode -ne 0) { throw "Art Factory exited with $($process.ExitCode). Review $log." }
Select-String -LiteralPath $log 'REWORLD WP06'
