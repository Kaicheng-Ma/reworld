#Requires -Version 7.4
param(
    [ValidateSet('All','Android','UnityVerify','Unity','Install','Log','Screenshot')]
    [string]$Stage = 'All',
    [ValidatePattern('^WP[0-9]{2}$')]
    [string]$WorkPackage = 'WP01',
    [string]$UnityEditor,
    [string]$UnityProject,
    [string]$Adb,
    [string]$Apk,
    [string]$DeviceSerial,
    [string]$AndroidPackage = 'edu.dku.reworld',
    [string]$ScratchRoot = ([IO.Path]::GetTempPath()),
    [string]$ToolCache,
    [string]$ReusableUnityWorkspace,
    [string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$evidence = if ($EvidenceDirectory) { [IO.Path]::GetFullPath($EvidenceDirectory) } else {
    Join-Path $root "Documentation\Evidence\$WorkPackage"
}
[IO.Directory]::CreateDirectory($evidence) | Out-Null
$tools = if ($UnityEditor) { Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $UnityEditor).Path) 'Data\PlaybackEngines\AndroidPlayer' }

# Device operations are explicit stages, so all build and verification stages can run without USB.
if ($Stage -in @('Install','Log','Screenshot')) {
    if (!$Adb -and $tools) { $Adb = Join-Path $tools 'SDK\platform-tools\adb.exe' }
    if (!$Adb) { throw 'Provide -Adb or -UnityEditor.' }
    # Keep even the single USB selector as an array when splatting native adb arguments.
    $device = @('-d')
    if ($DeviceSerial) { $device = @('-s', $DeviceSerial) }
    $state = & $Adb @device get-state
    if ($LASTEXITCODE -ne 0 -or $state -ne 'device') { throw 'The requested Android device is unavailable.' }
    if ($Stage -eq 'Install') {
        if (!$Apk) { $Apk = Join-Path $evidence "ReWorld-$WorkPackage.apk" }
        $file = (Resolve-Path -LiteralPath $Apk).Path
        # Pass the basename from the containing directory so adb also works with Unicode project roots.
        Push-Location -LiteralPath (Split-Path -Parent $file)
        try {
            & $Adb @device install -r (Split-Path -Leaf $file)
            if ($LASTEXITCODE -ne 0) { throw 'adb install failed.' }
        } finally {
            Pop-Location
        }
    } elseif ($Stage -eq 'Log') {
        $appPid = & $Adb @device shell pidof $AndroidPackage
        if ($appPid -notmatch '^\d+$') { throw "Target process is unavailable: $AndroidPackage" }
        & $Adb @device logcat -d -v time "--pid=$appPid" -s Unity:I ReWorldWP02:I AndroidRuntime:E |
            Tee-Object -FilePath (Join-Path $evidence 'device-log.txt')
        if ($LASTEXITCODE -ne 0) { throw 'adb logcat failed.' }
    } else {
        $active = & $Adb @device shell dumpsys activity activities | Select-String 'mResumedActivity' | Select-Object -Last 1
        if (!$active -or $active.Line -notmatch ([regex]::Escape($AndroidPackage) + '/')) {
            throw "Bring $AndroidPackage to the foreground before capturing its screen."
        }
        & $Adb @device exec-out screencap -p > (Join-Path $evidence 'device-screen.png')
        if ($LASTEXITCODE -ne 0) { throw 'adb screencap failed.' }
    }
    return
}

if (!$tools) { throw 'Provide -UnityEditor.' }
if (!$ToolCache) { $ToolCache = Join-Path $ScratchRoot 'ReWorldBuildTools' }
$ToolCache = [IO.Path]::GetFullPath($ToolCache)
$staging = Join-Path ([IO.Path]::GetFullPath($ScratchRoot)) ("ReWorld${WorkPackage}-" + [Guid]::NewGuid().ToString('N'))
if ($staging -cmatch '[^\x00-\x7F]') { throw 'Set TEMP to an ASCII path for Windows Android tools.' }
[IO.Directory]::CreateDirectory($staging) | Out-Null
[IO.Directory]::CreateDirectory($ToolCache) | Out-Null
$env:JAVA_HOME = Join-Path $tools 'OpenJDK'
$env:ANDROID_HOME = Join-Path $tools 'SDK'
$env:UPM_CACHE_ROOT = Join-Path $ToolCache 'upm'
$env:GRADLE_USER_HOME = Join-Path $ToolCache 'gradle-home'
$env:ANDROID_USER_HOME = Join-Path $ToolCache 'android-home'
$env:REWORLD_FIXTURES = Join-Path $root 'Contracts\fixtures\reality-events.v1.json'
$aar = Join-Path $evidence 'reality-engine-release.aar'

if ($Stage -in @('All','Android')) {
    & (Join-Path $PSScriptRoot 'Sync-ReWorldConfig.ps1')
    # Use a fresh ASCII staging copy for AGP test workers and native tools.
    $program = Join-Path $staging 'Program'
    [IO.Directory]::CreateDirectory($program) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'Contracts'),(Join-Path $root 'Config') -Destination $staging -Recurse
    foreach ($name in @('build.gradle','settings.gradle','gradle.properties','gradle')) {
        Copy-Item -LiteralPath (Join-Path $root "Program\$name") -Destination $program -Recurse
    }
    foreach ($module in @('reality-engine','test-app')) {
        $src = Join-Path $root "Program\$module"
        $out = Join-Path $program $module
        [IO.Directory]::CreateDirectory($out) | Out-Null
        foreach ($item in @('build.gradle','src','consumer-rules.pro','runtime-dependencies.json')) {
            $input = Join-Path $src $item
            if (Test-Path -LiteralPath $input) { Copy-Item -LiteralPath $input -Destination $out -Recurse }
        }
    }
    $assets = Join-Path $program 'reality-engine\build\generated'
    [IO.Directory]::CreateDirectory($assets) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'Program\reality-engine\build\generated\reworld-assets') -Destination $assets -Recurse
    $java = Join-Path $env:JAVA_HOME 'bin\java.exe'
    $launcher = Join-Path $tools 'Tools\gradle\lib\gradle-launcher-8.13.jar'
    $args = @("-Duser.home=$ToolCache",'-classpath',$launcher,'org.gradle.launcher.GradleMain','-p',$program,
        "-Duser.home=$ToolCache",'--console=plain','--no-daemon',':reality-engine:testDebugUnitTest',
        ':reality-engine:assembleRelease',':test-app:assembleDebug')
    & $java @args 2>&1 | Tee-Object -FilePath (Join-Path $evidence 'android-build.log')
    if ($LASTEXITCODE -ne 0) { throw "Android tasks exited with $LASTEXITCODE." }
    foreach ($item in @('reality-engine\build\outputs\aar\reality-engine-release.aar',
            'test-app\build\outputs\apk\debug\test-app-debug.apk')) {
        Copy-Item -LiteralPath (Join-Path $program $item) -Destination $evidence
    }
    Get-ChildItem -LiteralPath (Join-Path $program 'reality-engine\build\test-results\testDebugUnitTest') -File -Filter 'TEST-*.xml' |
        Copy-Item -Destination $evidence
}
if ($Stage -eq 'Android') { return }

if (!$UnityProject) { throw 'Provide -UnityProject.' }
$project = (Resolve-Path -LiteralPath $UnityProject).Path
$unity = Join-Path $staging 'Unity'
[IO.Directory]::CreateDirectory($unity) | Out-Null
if ($ReusableUnityWorkspace) {
    $cache = (Resolve-Path -LiteralPath $ReusableUnityWorkspace).Path
    $scratch = [IO.Path]::GetFullPath($ScratchRoot).TrimEnd([char]92) + [char]92
    if (!$cache.StartsWith($scratch, [StringComparison]::OrdinalIgnoreCase) -or
        (Split-Path -Leaf $cache) -ne 'Unity' -or !(Test-Path -LiteralPath (Join-Path $cache 'Library')) -or
        $cache -cmatch '[^\x00-\x7F]') {
        throw 'ReusableUnityWorkspace must be a staged ASCII Unity folder with its Library under ScratchRoot.'
    }
    $unity = $cache
    foreach ($folder in @('Assets','Packages','ProjectSettings')) {
        # Keep the native compilation cache. This copy never deletes staged or source files.
        & robocopy (Join-Path $project $folder) (Join-Path $unity $folder) /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1
        if ($LASTEXITCODE -ge 8) { throw "Unity stage sync failed for $folder." }
    }
} else {
    foreach ($folder in @('Assets','Packages','ProjectSettings')) {
        Copy-Item -LiteralPath (Join-Path $project $folder) -Destination $unity -Recurse
    }
}
$manifestPath = Join-Path $unity 'Packages\manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
if ($manifest.dependencies['com.unity.nuget.newtonsoft-json'] -ne '3.2.2') {
    $manifest.dependencies['com.unity.nuget.newtonsoft-json'] = '3.2.2'
    Set-Content -LiteralPath $manifestPath -Value ($manifest | ConvertTo-Json -Depth 30) -Encoding utf8
}
& (Join-Path $PSScriptRoot 'Sync-ReWorldConfig.ps1') -UnityProject $unity
if ($Stage -ne 'UnityVerify') {
    # Unity does not pull Maven runtime dependencies from a local thin AAR.
    $plugins = Join-Path $unity 'Assets\Plugins\Android'
    [IO.Directory]::CreateDirectory($plugins) | Out-Null
    Copy-Item -LiteralPath $aar -Destination $plugins
    $templates = Join-Path $tools 'Tools\GradleTemplates'
    $mainPath = Join-Path $plugins 'mainTemplate.gradle'
    $main = if (Test-Path -LiteralPath $mainPath) { Get-Content -LiteralPath $mainPath -Raw } else {
        Get-Content -LiteralPath (Join-Path $templates 'mainTemplate.gradle') -Raw
    }
    if (!$main.Contains('**DEPS**')) { throw 'Unity main template is missing its dependency marker.' }
    # The native library and Unity import use the same transitive version declarations.
    $coordinates = Get-Content -LiteralPath (Join-Path $root 'Program\reality-engine\runtime-dependencies.json') -Raw |
        ConvertFrom-Json
    $start = '// REWORLD_RUNTIME_DEPENDENCIES_BEGIN'
    $end = '// REWORLD_RUNTIME_DEPENDENCIES_END'
    $managed = '(?ms)^[ \t]*' + [regex]::Escape($start) + '.*?^[ \t]*' + [regex]::Escape($end) + '\r?\n'
    $main = [regex]::Replace($main, $managed, '')
    $main = [regex]::Replace($main, "(?m)^[ \t]*implementation 'org\.jetbrains\.kotlin:kotlin-stdlib:2\.1\.21'\r?\n", '')
    $lines = @("    $start")
    $lines += foreach ($coordinate in $coordinates) { "    implementation '$coordinate'" }
    $lines += "    $end"
    $main = $main.Replace('**DEPS**', ($lines -join [Environment]::NewLine) + [Environment]::NewLine + '**DEPS**')
    Set-Content -LiteralPath $mainPath -Value $main.TrimEnd() -Encoding utf8
    $propertiesPath = Join-Path $plugins 'gradleTemplate.properties'
    $properties = if (Test-Path -LiteralPath $propertiesPath) { Get-Content -LiteralPath $propertiesPath -Raw } else {
        Get-Content -LiteralPath (Join-Path $templates 'gradleTemplate.properties') -Raw
    }
    if (!$properties.Contains('android.useAndroidX=true')) {
        Set-Content -LiteralPath $propertiesPath -Value ($properties.TrimEnd() + [Environment]::NewLine + 'android.useAndroidX=true') -Encoding utf8
    }
    $env:REWORLD_APK = Join-Path $unity "ReWorld-$WorkPackage.apk"
}
$entry = switch ($WorkPackage) {
    'WP05' { 'Wp05Build' }
    'WP06' { 'Wp06Build' }
    'WP07' { 'Wp07Build' }
    'WP08' { 'Wp08Build' }
    'WP09' { 'Wp09Build' }
    default { 'Wp01Build' }
}
$method = if ($Stage -eq 'UnityVerify') { "ReWorld.Editor.$entry.Verify" } else { "ReWorld.Editor.$entry.BuildAndroid" }
$log = Join-Path $evidence $(if ($Stage -eq 'UnityVerify') { 'unity-editor.log' } else { 'unity-android.log' })
$parameters = @('-batchmode','-quit','-nographics','-projectPath',('"' + $unity + '"'))
if ($Stage -ne 'UnityVerify') { $parameters += @('-buildTarget','Android') }
$parameters += @('-executeMethod',$method,'-logFile',('"' + $log + '"'))
Set-Content -LiteralPath (Join-Path $evidence 'unity-build-workdir.log') -Value $unity -Encoding utf8
$process = Start-Process -FilePath (Resolve-Path -LiteralPath $UnityEditor).Path -ArgumentList $parameters -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode -ne 0) { throw "Unity exited with $($process.ExitCode). Review $log." }
if ($Stage -ne 'UnityVerify') { Copy-Item -LiteralPath $env:REWORLD_APK -Destination $evidence }
Select-String -LiteralPath $log 'REWORLD WP0[156789]'
