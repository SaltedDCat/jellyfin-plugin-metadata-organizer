"""Build a Jellyfin package and its repository manifest for a GitHub tag."""
import hashlib
import json
import os
from datetime import datetime, timezone
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from urllib.parse import quote
from zipfile import ZipFile


def main():
    tag = os.environ["GITHUB_REF_NAME"]
    repository = os.environ["GITHUB_REPOSITORY"]
    meta = json.loads(Path("src/meta.json").read_text())
    match = re.fullmatch(r"v?([0-9]+(?:\.[0-9]+){1,3})", tag)
    version = match[1] if match else meta["version"]
    parts = [int(part) for part in version.split(".")]
    if any(part > 65534 for part in parts):
        raise ValueError(f"Assembly version component exceeds 65534: {version}")
    version = ".".join(str(part) for part in parts)
    meta["version"] = ".".join(str(part) for part in parts + [0] * (4 - len(parts)))

    output = Path(os.environ["RELEASE_DIR"]).resolve()
    output.mkdir(parents=True, exist_ok=True)
    archive = output / f"MetadataOrganizer-{version}.zip"
    with tempfile.TemporaryDirectory() as temp:
        stamped = Path(temp, "meta.json")
        stamped.write_text(json.dumps(meta, ensure_ascii=False, indent=2))
        subprocess.run([
            "dotnet", "msbuild", "src/MetadataOrganizer.csproj", "-restore", "-t:PackagePlugin",
            "-p:Configuration=Release", f"-p:Version={version}", f"-p:AssemblyVersion={meta['version']}",
            f"-p:PackageMetadata={stamped}", f"-p:JellyfinDir={os.environ['JELLYFIN_DIR']}",
            f"-p:OutputPath={temp}/build/",
        ], check=True)
        shutil.copyfile(Path(temp, "build", archive.name), archive)

    with ZipFile(archive) as package:
        required = {"meta.json", "runtime/0Harmony.dll", "runtime/Harmony.LICENSE", *meta["assemblies"]}
        if (not required.issubset(package.namelist()) or package.testzip() is not None
                or json.loads(package.read("meta.json")) != meta):
            raise ValueError("Invalid plugin package or mismatched metadata")

    base = f"{os.environ['GITHUB_SERVER_URL']}/{repository}/releases"
    encoded_tag = quote(tag, safe="")
    manifest = [{
        "guid": meta["guid"], "name": meta["name"], "description": meta["description"],
        "overview": meta["description"], "owner": repository.split("/")[0], "category": "Metadata",
        "versions": [{
            "version": meta["version"], "targetAbi": meta["targetAbi"],
            "sourceUrl": f"{base}/download/{encoded_tag}/{archive.name}",
            "checksum": hashlib.md5(archive.read_bytes(), usedforsecurity=False).hexdigest(),
            "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "changelog": f"{base}/tag/{encoded_tag}",
        }],
    }]
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
    with open(os.environ["GITHUB_OUTPUT"], "a") as outputs:
        print(f"prerelease={'false' if match else 'true'}", file=outputs)
        print(f"archive={archive.name}", file=outputs)


if __name__ == "__main__":
    main()
