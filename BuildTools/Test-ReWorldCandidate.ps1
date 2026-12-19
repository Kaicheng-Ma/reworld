#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$UnityEditor,
    [string]$Apk,
    [string]$EvidenceDirectory,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.2.4',
    [ValidateRange(1,2100000000)][int]$VersionCode = 6
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$EvidenceDirectory){$EvidenceDirectory=Join-Path $root 'Documentation\Evidence\WP09'}
$evidence=(Resolve-Path -LiteralPath $EvidenceDirectory).Path
if(!$Apk){$Apk=Join-Path $evidence 'ReWorld-WP09.apk'}
$apkPath=(Resolve-Path -LiteralPath $Apk).Path
$aarPath=Join-Path $evidence 'reality-engine-release.aar'
$android=Join-Path (Split-Path -Parent $UnityEditor) 'Data\PlaybackEngines\AndroidPlayer'
$env:JAVA_HOME=Join-Path $android 'OpenJDK'
$tools=Join-Path $android 'SDK\build-tools\36.0.0'

# The native aapt binary requires an ASCII APK argument on Windows.
Push-Location -LiteralPath (Split-Path -Parent $apkPath)
try {
    $name=Split-Path -Leaf $apkPath
    $signature=& "$tools\apksigner.bat" verify --verbose --print-certs $name
    if($LASTEXITCODE){throw 'APK signature verification failed.'}
    $badging=& "$tools\aapt.exe" dump badging $name
    if($LASTEXITCODE){throw 'APK metadata could not be read.'}
    $tree=& "$tools\aapt.exe" dump xmltree $name AndroidManifest.xml
    if($LASTEXITCODE){throw 'APK manifest could not be read.'}
} finally {Pop-Location}
$metadata=$badging -join [char]10
foreach($pattern in @(
    "(?m)^package: name='edu\.dku\.reworld' versionCode='$VersionCode' versionName='$([regex]::Escape($Version))'",
    "(?m)^sdkVersion:'29'$", "(?m)^targetSdkVersion:'36'$",
    "(?m)^native-code: 'arm64-v8a'\s*$",
    "(?m)^uses-permission: name='android\.permission\.CAMERA'",
    "(?m)^uses-permission: name='android\.permission\.ACCESS_FINE_LOCATION'",
    "(?m)^uses-permission: name='android\.permission\.FOREGROUND_SERVICE_LOCATION'"
)){
    if($metadata -notmatch $pattern){throw "APK metadata does not match $pattern"}
}
$manifest=$tree -join [Environment]::NewLine
if($manifest -notmatch 'ExplorationService[^\r\n]*\r?\n\s+A: android:exported[^\r\n]*0x0\r?\n\s+A: android:foregroundServiceType[^\r\n]*0x8' -or
   $manifest -notmatch 'VisionCameraActivity[^\r\n]*\r?\n\s+A: android:exported[^\r\n]*0x0'){
    throw 'Expected private camera and private location foreground service.'
}

function Get-ZipHash($archive,[string]$path) {
    $entry=$archive.GetEntry($path)
    if(!$entry){throw "Archive entry missing: $path"}
    $stream=$entry.Open()
    try {(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash}
    finally {$stream.Dispose()}
}

$staged=(Get-Content -LiteralPath (Join-Path $evidence 'unity-build-workdir.log') -Raw).Trim()
$aarHash=(Get-FileHash -LiteralPath $aarPath).Hash
$stagedAar=Join-Path $staged 'Assets\Plugins\Android\reality-engine-release.aar'
if((Get-FileHash -LiteralPath $stagedAar).Hash -ne $aarHash){throw 'Staged AAR differs from the rebuilt artifact.'}
$declared=Get-Content -LiteralPath (Join-Path $root 'Program\reality-engine\runtime-dependencies.json') -Raw | ConvertFrom-Json
$gradle=Get-Content -LiteralPath (Join-Path $staged 'Assets\Plugins\Android\mainTemplate.gradle') -Raw
foreach($dependency in $declared) {
    if(!$gradle.Contains("implementation '$dependency'")){throw "Missing Unity dependency $dependency"}
}

$apkZip=[IO.Compression.ZipFile]::OpenRead($apkPath)
$aarZip=[IO.Compression.ZipFile]::OpenRead($aarPath)
try {
    foreach($entry in @('lib/arm64-v8a/libil2cpp.so','lib/arm64-v8a/libunity.so',
        'lib/arm64-v8a/libmlkitcommonpipeline.so','assets/mlkit_label_default_model/mobile_ica_8bit_with_metadata_tflite')){
        $packed=$apkZip.GetEntry($entry)
        if(!$packed -or $packed.Length -le 0){throw "Required runtime entry missing: $entry"}
    }
    $configs=Get-ChildItem -LiteralPath (Join-Path $root 'Config') -File -Filter '*.json'
    foreach($config in $configs) {
        $hash=(Get-FileHash -LiteralPath $config.FullName).Hash
        $relative="ReWorldConfig/$($config.Name)"
        $unityConfig=Join-Path $staged "Assets\StreamingAssets\$relative"
        if((Get-ZipHash $apkZip "assets/$relative") -ne $hash -or
           (Get-ZipHash $aarZip "assets/$relative") -ne $hash -or
           (Get-FileHash -LiteralPath $unityConfig).Hash -ne $hash){
            throw "Runtime config differs from source: $($config.Name)"
        }
    }
} finally {
    $apkZip.Dispose()
    $aarZip.Dispose()
}

@(
    "APK SHA-256 $((Get-FileHash -LiteralPath $apkPath).Hash)"
    "Rebuilt and staged AAR SHA-256 $aarHash"
    "Verified $($configs.Count) shared configuration files against source, AAR, Unity stage and APK."
    "Configured $($declared.Count) runtime dependencies. Bundled ML Kit model, IL2CPP and private location foreground service verified."
    ($badging | Where-Object {$_ -match '^(package|sdkVersion|targetSdkVersion|native-code):'})
    $signature
) | Set-Content -LiteralPath (Join-Path $evidence 'candidate-validation.log') -Encoding utf8
Get-Content -LiteralPath (Join-Path $evidence 'candidate-validation.log')
