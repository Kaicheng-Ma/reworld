# Re:World

Re:World is a playable Android prototype by Kaicheng Ma. Outdoor activity, GPS exploration, and photo discoveries contribute to milestones. Meeting blueprint requirements opens up building options, and earned resources let players shape a personal low-poly island.

[Read the case study and watch the demo](https://kaicheng-ma.github.io/projects/reworld.html)

## What you can do

- Start a verified outdoor session and uncover cells on a real-world exploration map.
- Photograph something you notice. On-device image labeling proposes eligible categories, and you choose one primary Essence to record.
- Unlock blueprints by meeting their requirements. Use Vitality and Essence to place newly purchased objects and spend Land to expand the island or change terrain. Arrange objects together to activate local habitats.

## How it works

Kotlin handles CameraX, on-device ML Kit image labeling, GPS sessions, and durable SQLite events. The vision worker labels images and computes fingerprints. The activity worker handles session timing and GPS, and the storage worker checks for duplicate discoveries and records ordered events. Unity and C# handle the interface, rewards, and island. The JNI bridge delivers pending events, and Unity acknowledges them after successfully saving the new game state on its background save worker. Persisted event IDs protect rewards from duplicate delivery.

The explored grid and saved island are stored locally. Online AMap imagery is optional and requires a separately configured AMap Web Service credential. The app can show the recorded grid without the online basemap.

## Build on Windows

Use PowerShell 7.4 or newer and Unity 6000.3.14f1 with Android Build Support, Android SDK & NDK Tools, and OpenJDK. The verified toolchain uses OpenJDK 17, Gradle 8.13, Android Gradle Plugin 8.10.0, Kotlin 2.1.21, SDK and Build Tools 36, and NDK 27.2.12479018. The first build may need network access for dependencies. From the repo root, adjust the Unity path and choose a writable ASCII scratch directory.

```powershell
$editor = 'C:\Program Files\Unity\Hub\Editor\6000.3.14f1\Editor\Unity.exe'
$scratch = 'C:\ReWorldBuildScratch'
$output = Join-Path $PWD 'BuildOutput'

.\BuildTools\Invoke-ReWorld.ps1 -Stage All -WorkPackage WP09 -UnityEditor $editor -UnityProject (Join-Path $PWD 'Unity') -ScratchRoot $scratch -EvidenceDirectory $output
.\BuildTools\Test-ReWorldCandidate.ps1 -UnityEditor $editor -EvidenceDirectory $output -Version 0.2.6 -VersionCode 8
```

The build runs the Kotlin tests and Unity checks, regenerates the thin Android bridge, and writes `BuildOutput/ReWorld-WP09.apk`. Install the APK on an ARM64 device running Android 10 or later through an authorized ADB connection.

```powershell
adb install -r .\BuildOutput\ReWorld-WP09.apk
```

## Repository layout

| Path | Contents |
| --- | --- |
| `Unity/` | Unity project, island builder, interface, and game assets |
| `Program/reality-engine/` | Kotlin Android engine and tests |
| `Program/test-app/` | Native contract-check application |
| `Config/` and `Contracts/` | Shared configuration, event schema, and contract test fixtures |
| `BuildTools/` | Build, configuration synchronization, packaging, and candidate validation |

This repository is based on the v0.2.6 source snapshot. An Android 10 field run used v0.2.3 and verified one outdoor-to-build sequence through a restart. A separate v0.2.6 test verified retaining the local grid offline and restoring the online basemap after reconnecting. These checks cover one handset. The case study also includes separate debug builder footage and staged Unity renders.

[Technical references](REFERENCES.md) · [Third-party notices](THIRD_PARTY_NOTICES.md)
