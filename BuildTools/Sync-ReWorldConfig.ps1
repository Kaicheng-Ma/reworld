param([string]$UnityProject, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'Config'
$config = @{}
$names = @('assets','blueprints','economy','seasons','exploration','habitats','style','vision','performance')
foreach ($name in $names) {
    $config[$name] = Get-Content -LiteralPath (Join-Path $source "$name.json") -Raw | ConvertFrom-Json -AsHashtable
    if ($config[$name].schemaVersion -ne 1) { throw "Unsupported config version: $name" }
}

# Validate references and amounts before writing either runtime copy.
$assets = @{}
$blueprints = @{}
$windows = @{}
$habitats = @{}
$tags = @{}
foreach ($row in $config.seasons.windows) { $windows.Add($row.id, $row) }
foreach ($row in $config.habitats.rules) { $habitats.Add($row.id, $row) }
foreach ($row in $config.blueprints.blueprints) { $blueprints.Add($row.blueprintId, $row) }
$essence = $config.economy.essence
$maxSize = $config.economy.maxIslandSize
foreach ($asset in $config.assets.assets) {
    $assets.Add($asset.assetId, $asset)
    if ($asset.assetId -cnotmatch '^[a-z][a-z0-9_]+$' -or !$blueprints.ContainsKey($asset.blueprintId)) {
        throw "Invalid asset ID or blueprint: $($asset.assetId)"
    }
    if ($asset.cost.vitality -lt 0 -or $asset.footprint.width -notin (1..$maxSize) -or $asset.footprint.depth -notin (1..$maxSize)) {
        throw "Invalid cost or footprint: $($asset.assetId)"
    }
    foreach ($pair in $asset.cost.essence.GetEnumerator()) {
        if ($pair.Key -cnotin $essence -or $pair.Value -lt 0) { throw "Invalid essence cost: $($asset.assetId)" }
    }
    foreach ($tag in $asset.tags) { $tags[$tag] = $true }
}
foreach ($row in $config.blueprints.blueprints) {
    if (!$assets.ContainsKey($row.blueprintId)) { throw "Blueprint has no asset: $($row.blueprintId)" }
    $condition = $row.condition
    if ($condition.window -and !$windows.ContainsKey($condition.window)) { throw "Unknown season: $($condition.window)" }
    foreach ($id in $condition.requiresBlueprints) {
        if (!$blueprints.ContainsKey($id) -or $id -eq $row.blueprintId) { throw "Invalid blueprint dependency: $id" }
    }
    foreach ($id in $condition.requiresHabitats) {
        if (!$habitats.ContainsKey($id)) { throw "Unknown habitat: $id" }
    }
    foreach ($category in @($condition.discoveries, $condition.anyDiscoveries)) {
        if ($null -eq $category) { continue }
        foreach ($pair in $category.GetEnumerator()) {
            if ($pair.Key -cnotin $essence -or $pair.Value -le 0) { throw "Invalid discovery condition: $($row.blueprintId)" }
        }
    }
    foreach ($rule in $condition.contextDiscoveries) {
        if ($rule.essence -cnotin $essence -or $rule.count -le 0 -or !$rule.tag) { throw 'Invalid context condition' }
    }
}
foreach ($row in $config.habitats.rules) {
    if (!$tags.ContainsKey($row.anchorTag)) { throw "Unknown habitat anchor: $($row.anchorTag)" }
    foreach ($pair in $row.requiredTags.GetEnumerator()) {
        if (!$tags.ContainsKey($pair.Key) -or $pair.Value -le 0) { throw "Invalid required habitat tag: $($pair.Key)" }
    }
}

if (!$CheckOnly) {
    $destinations = @((Join-Path $root 'Program\reality-engine\build\generated\reworld-assets\ReWorldConfig'))
    if ($UnityProject) { $destinations += Join-Path (Resolve-Path -LiteralPath $UnityProject) 'Assets\StreamingAssets\ReWorldConfig' }
    foreach ($destination in $destinations) {
        [IO.Directory]::CreateDirectory($destination) | Out-Null
        $manifest = [ordered]@{ schemaVersion = 1; sha256 = [ordered]@{} }
        foreach ($name in $names) {
            $input = Join-Path $source "$name.json"
            $output = Join-Path $destination "$name.json"
            $hash = (Get-FileHash -LiteralPath $input).Hash
            if (!(Test-Path -LiteralPath $output) -or (Get-FileHash -LiteralPath $output).Hash -ne $hash) {
                Copy-Item -LiteralPath $input -Destination $output -Force
            }
            if ((Get-FileHash -LiteralPath $output).Hash -ne $hash) { throw "Config copy mismatch: $output" }
            $manifest.sha256["$name.json"] = $hash
        }
        $index = Join-Path $destination 'index.json'
        $json = $manifest | ConvertTo-Json -Depth 4
        if (!(Test-Path -LiteralPath $index) -or (Get-Content -LiteralPath $index -Raw).Trim() -cne $json.Trim()) {
            Set-Content -LiteralPath $index -Value $json -Encoding utf8
        }
    }
}
"Config validation passed: $($assets.Count) assets, $($blueprints.Count) blueprints, $($habitats.Count) habitats."
