"""Read-only regression check for the disposable jellyfin-test instance."""
import hashlib
import json
from pathlib import Path
from urllib.request import ProxyHandler, Request, build_opener

ROOT = Path(__file__).resolve().parents[1] / "jellyfin-test"
OPTION = "使用子目录存储媒体文件metadata"
CLIENT = build_opener(ProxyHandler({}))
BASE = "http://127.0.0.1:18096/"
AUTH = 'MediaBrowser Client="Organizer test", Device="Verifier", DeviceId="organizer-verifier", Version="1"'


def request(path, token=None, body=None):
    auth = AUTH + (f', Token="{token}"' if token else "")
    req = Request(BASE + path, data=body, headers={"Authorization": auth, "Content-Type": "application/json"})
    with CLIENT.open(req, timeout=20) as response:
        data = response.read()
        return json.loads(data) if "json" in response.headers.get("Content-Type", "") else data


def verify():
    assert request("System/Info/Public")["Version"] == "12.1.0"
    token = request("Users/AuthenticateByName", body=(ROOT / "test-login.json").read_bytes())["AccessToken"]
    tasks = request("ScheduledTasks", token)
    assert any(task["Key"] == "MetadataOrganizerMigrate" for task in tasks)
    cleanup = next(task for task in tasks if task["Key"] == "MetadataOrganizerClearBackupZips")
    assert cleanup["Triggers"] == []
    installed = next(p for p in request("Plugins", token) if p["Name"] == "Metadata Organizer")
    assert installed["Version"] == json.loads((ROOT.parent / "src/meta.json").read_text())["version"]
    assert b"metadata-organizer-library.js" in request("web/index.html")
    for is_new in ("true", "false"):
        options = request(f"Libraries/AvailableOptions?libraryContentType=tvshows&isNewLibrary={is_new}", token)
        assert next(o for o in options["MetadataSavers"] if o["Name"] == OPTION)["DefaultEnabled"] is False

    enabled = {lib["Name"] for lib in request("Library/VirtualFolders", token)
               if lib["LibraryOptions"]["SaveLocalMetadata"] and lib["LibraryOptions"]["SaveTrickplayWithMedia"]
               and OPTION in (lib["LibraryOptions"]["MetadataSavers"] or [])}
    assert enabled == {"Shows", "Movies"}, enabled
    items = request("Items?Recursive=true&IncludeItemTypes=Episode,Movie&Fields=Path,Trickplay", token)["Items"]
    for item in items:
        media = ROOT / item["Path"].lstrip("/")
        assert media.is_file(), media
        item_id = item["Id"]
        images = request(f"Items/{item_id}/Images", token)
        path = next(image["Path"] for image in images if image["ImageType"] == "Primary")
        if media.relative_to(ROOT / "media").parts[0] in enabled:
            assert Path(path).parent == Path(item["Path"]).parent / "metadata", path
            assert (media.parent / "metadata" / (media.stem + ".nfo")).is_file()
        assert request(f"Items/{item_id}/Images/Primary", token).startswith(b"\xff\xd8")
        widths = item["Trickplay"][item_id]
        assert widths
        for width in widths:
            url = f"Videos/{item_id}/Trickplay/{width}"
            assert b"#EXTM3U" in request(url + "/tiles.m3u8", token)
            assert request(url + "/0.jpg", token).startswith(b"\xff\xd8")
    for path, expected in json.loads((ROOT / "protected.json").read_text()).items():
        assert hashlib.sha256((ROOT / path).read_bytes()).hexdigest() == expected, path
    print(f"Verified {len(items)} videos, both library defaults, and original show, season and control files.")


if __name__ == "__main__":
    verify()
