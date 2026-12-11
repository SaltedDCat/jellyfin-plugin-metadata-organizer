"""Prepare and verify a private copy of the jellyfin-test fixture for the migration task."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import sqlite3
import time
from urllib.request import ProxyHandler, Request, build_opener
from zipfile import ZipFile

SEED = Path(__file__).resolve().parents[1] / "jellyfin-test"
SEASON = Path("media/Shows/Organizer Show/Season 01")


def episodes(root):
    files = sorted((root / SEASON).glob("Organizer Show S01E0[1-5].mkv"))
    assert len(files) == 5
    return files


def source_nfo(media):
    return f"<episodedetails><title>Legacy {media.stem}</title></episodedetails>".encode()


def movie_sources(root):
    movie = next((root / "media/Movies").rglob("*.mkv"))
    return {movie.with_suffix(".nfo"): b"<movie><title>File name</title></movie>",
            movie.parent / "movie.nfo": b"<movie><title>Generic</title></movie>"}


def prepare(root, package):
    shutil.copytree(SEED / "media", root / "media")
    shutil.copytree(SEED / "config", root / "config", ignore=shutil.ignore_patterns("Metadata Organizer_*", "log"))
    with ZipFile(package) as archive:
        version = json.loads(archive.read("meta.json"))["version"]
        archive.extractall(root / "config/plugins" / f"Metadata Organizer_{version}")
    for path, content in movie_sources(root).items():
        path.write_bytes(content)
    with sqlite3.connect(root / "config/data/jellyfin.db") as db:
        ids = []
        for media in episodes(root):
            path = "/" + media.relative_to(root).as_posix()
            ids.append(db.execute("SELECT Id FROM BaseItems WHERE Path=?", (path,)).fetchone()[0])
            media.with_suffix(".nfo").write_bytes(source_nfo(media))
            old = media.with_suffix(".trickplay")
            (media.parent / "trickplay" / old.name).rename(old)
        # A primary with a linked and an owned alternate, plus a group with no visible primary.
        for alternate, primary, owner in [(1, 0, None), (4, 0, ids[0]), (2, 3, None), (3, 2, None)]:
            db.execute("UPDATE BaseItems SET PrimaryVersionId=?, OwnerId=? WHERE Id=?",
                       (ids[primary], owner, ids[alternate]))


def tiles(tree):
    return {p.relative_to(tree): hashlib.sha256(p.read_bytes()).digest() for p in tree.rglob("*.jpg")}


def verify(root, base):
    client = build_opener(ProxyHandler({}))
    headers = {"Authorization": 'MediaBrowser Client="Migration test", Device="Test", DeviceId="versions", Version="1"',
               "Content-Type": "application/json"}

    def api(path, data=None):
        with client.open(Request(base + "/" + path, headers=headers, data=data), timeout=20) as response:
            raw = response.read()
            return json.loads(raw) if raw else None

    token = api("Users/AuthenticateByName", (SEED / "test-login.json").read_bytes())["AccessToken"]
    headers["Authorization"] += f', Token="{token}"'
    files = episodes(root)
    visible = {x.get("Path") for x in api("Items?Recursive=true&IncludeItemTypes=Episode&Fields=Path")["Items"]}
    assert ["/" + f.relative_to(root).as_posix() in visible for f in files] == [True, False, False, False, False]
    expected = {f: tiles(f.with_suffix(".trickplay")) for f in files}
    assert all(expected.values())
    task = next(t for t in api("ScheduledTasks") if t["Key"] == "MetadataOrganizerMigrate")
    movie_nfos = movie_sources(root)
    preferred = next(iter(movie_nfos))
    for _ in range(2):
        previous = api("ScheduledTasks/" + task["Id"]).get("LastExecutionResult", {}).get("EndTimeUtc")
        api("ScheduledTasks/Running/" + task["Id"], b"")
        for attempt in range(60):
            result = api("ScheduledTasks/" + task["Id"])
            last = result.get("LastExecutionResult", {})
            if result["State"] == "Idle" and last.get("EndTimeUtc") != previous:
                assert last["Status"] == "Completed", last
                break
            time.sleep(1)
        else:
            raise RuntimeError("Migration did not finish")
        for path, contents in movie_nfos.items():
            assert path.read_bytes() == contents, path
        assert (preferred.parent / "metadata" / preferred.name).read_bytes() == movie_nfos[preferred]
        for media in files:
            old = media.with_suffix(".trickplay")
            assert not old.exists(), old
            assert tiles(media.parent / "trickplay" / old.name) == expected[media], media
            assert not media.with_suffix(".nfo").exists(), media
            assert (media.parent / "metadata" / media.with_suffix(".nfo").name).read_bytes() == source_nfo(media), media
    print("Verified visible primary, owned and linked alternates, fully hidden group, NFO overwrite, tiles and retry.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["prepare", "verify"])
    parser.add_argument("fixture", type=Path)
    parser.add_argument("package_or_test_url")
    args = parser.parse_args()
    if args.action == "prepare":
        prepare(args.fixture, args.package_or_test_url)
    else:
        verify(args.fixture, args.package_or_test_url)
