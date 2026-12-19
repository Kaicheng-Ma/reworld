"""Package the buildable Kotlin and Unity sources without cached or personal files."""
from argparse import ArgumentParser
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
PROGRAM_FILES = ("build.gradle", "settings.gradle", "gradle.properties", "gradlew", "gradlew.bat")
MODULE_FILES = ("build.gradle", "runtime-dependencies.json", "consumer-rules.pro")
EXCLUDED_DIRS = {".git", ".gradle", ".kotlin", ".idea", ".agents", ".codex",
                 "library", "temp", "logs", "obj", "usersettings", "build", "__pycache__"}
EXCLUDED_FILES = {"local.properties", "debug.keystore", ".env", "credentials.json"}
EXCLUDED_SUFFIXES = {".apk", ".aab", ".key", ".pem", ".jks", ".p12", ".pfx", ".keystore",
                     ".db", ".db-wal", ".db-shm", ".sqlite", ".sqlite3", ".log", ".zip"}


def included(path, base):
    relative = path.relative_to(base)
    return (not path.is_symlink()
            and path.resolve().is_relative_to(base.resolve())
            and not any(part.lower() in EXCLUDED_DIRS for part in relative.parts)
            and path.name.lower() not in EXCLUDED_FILES
            and path.suffix.lower() not in EXCLUDED_SUFFIXES)


def add_tree(zip_file, folder, prefix):
    if not folder.is_dir():
        raise FileNotFoundError(folder)
    for path in sorted(folder.rglob("*")):
        if path.is_file() and included(path, folder):
            zip_file.write(path, (prefix / path.relative_to(folder)).as_posix())


def pack(unity, output):
    prefix = Path("SourceCode")
    if output == unity or output.is_relative_to(unity):
        raise ValueError("Place the output ZIP outside the Unity project.")
    output.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(output, "w", compression=ZIP_DEFLATED, compresslevel=6) as archive:
        for name in ("Config", "Contracts", "BuildTools"):
            add_tree(archive, ROOT / name, prefix / name)
        for name in ("README.md", "REFERENCES.md", "THIRD_PARTY_NOTICES.md"):
            archive.write(ROOT / name, (prefix / name).as_posix())
        add_tree(archive, ROOT / "Program/gradle", prefix / "Program/gradle")
        for name in PROGRAM_FILES:
            archive.write(ROOT / "Program" / name, (prefix / "Program" / name).as_posix())
        for name in ("reality-engine", "test-app"):
            module = ROOT / "Program" / name
            destination = prefix / "Program" / name
            add_tree(archive, module / "src", destination / "src")
            for file in MODULE_FILES:
                path = module / file
                if path.is_file():
                    archive.write(path, (destination / file).as_posix())
        for name in ("Assets", "Packages", "ProjectSettings"):
            add_tree(archive, unity / name, prefix / "Unity" / name)
    required = (
        "Program/gradle/wrapper/gradle-wrapper.jar", "Program/reality-engine/build.gradle",
        "Unity/Assets/Scenes/ReWorldMain.unity", "Unity/Assets/GeneratedAssets/Art/AssetVisualRegistry.asset",
        "Unity/Assets/Editor/UiFactory/Wp09Build.cs", "Unity/Packages/manifest.json",
        "Unity/ProjectSettings/ProjectVersion.txt", "BuildTools/Test-ReWorldCandidate.ps1",
        "Config/vision.json",
    )
    with ZipFile(output) as archive:
        names = set(archive.namelist())
        missing = [name for name in required if f"SourceCode/{name}" not in names]
        first_bad_crc = archive.testzip()
        if missing or first_bad_crc:
            raise ValueError(f"Source archive verification failed. Missing {missing}. Bad CRC {first_bad_crc}.")
        print(f"{len(names)} entries validated in {output}")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--unity", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    options = parser.parse_args()
    pack(options.unity.resolve(strict=True), options.output.resolve())
