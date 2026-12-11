"""Run on a fresh private jellyfin-test copy with the new plugin installed.

Expose Organizer Show S01E01.mkv as /jellyfin/jellyfin-web/strm-fixture.mkv in the test container.
"""
import argparse
import json
import shutil
import time
from pathlib import Path
from urllib.request import ProxyHandler, Request, build_opener

SEED = Path(__file__).resolve().parents[1] / "jellyfin-test"
SHOW = Path("media/Shows/Organizer Show/Season 01")
CONTROL = Path("media/Control/Control Show/Season 01")


def verify(root, base, with_sidecar):
    assert root.resolve() != SEED.resolve()
    client = build_opener(ProxyHandler({}))
    headers = {"Authorization": 'MediaBrowser Client="STRM test", Device="Verifier", DeviceId="strm-test", Version="1"',
               "Content-Type": "application/json"}

    def api(path, data=None):
        with client.open(Request(base + "/" + path, data=data, headers=headers), timeout=20) as response:
            raw = response.read()
            return json.loads(raw) if raw and "json" in response.headers.get("Content-Type", "") else raw

    token = api("Users/AuthenticateByName", (SEED / "test-login.json").read_bytes())["AccessToken"]
    headers["Authorization"] += f', Token="{token}"'
    if with_sidecar:
        assert any(p["Name"] == "STRM Trickplay" and p["Status"] == "Active" for p in api("Plugins"))
    tasks = {task["Key"]: task for task in api("ScheduledTasks")}
    repair = tasks["MetadataOrganizerRepairStrmTrickplay"]
    assert any(t["Type"] == "DailyTrigger" and t["TimeOfDayTicks"] == 4 * 3600 * 10_000_000
               for t in repair["Triggers"])

    def run(task):
        path = "ScheduledTasks/" + task["Id"]
        before = api(path).get("LastExecutionResult", {}).get("EndTimeUtc")
        api("ScheduledTasks/Running/" + task["Id"], b"")
        for _ in range(90):
            state = api(path)
            last = state.get("LastExecutionResult", {})
            if state["State"] == "Idle" and last.get("EndTimeUtc") != before:
                assert last["Status"] == "Completed", last
                return
            time.sleep(0.5)
        raise TimeoutError(task["Key"])

    source = root / SHOW / "trickplay/Organizer Show S01E01.trickplay/320 - 10x10/0.jpg"

    def add_episode(folder, stem):
        path = root / folder / (stem + ".strm")
        with path.open("x") as stream:
            stream.write("http://127.0.0.1:8096/web/strm-fixture.mkv\n")
        return path

    def add_tiles(media, organized=True):
        parent = media.parent / "trickplay" if organized else media.parent
        tiles = parent / (media.stem + ".trickplay") / "320 - 10x10"
        tiles.mkdir(parents=True)
        shutil.copyfile(source, tiles / "0.jpg")

    auto = add_episode(SHOW, "Organizer Show S01E11")
    late = add_episode(SHOW, "Organizer Show S01E12")
    empty = add_episode(SHOW, "Organizer Show S01E13")
    control = add_episode(CONTROL, "Control Show S01E11")
    add_tiles(auto)
    add_tiles(control)
    run(tasks["RefreshLibrary"])

    def lookup():
        rows = api("Items?Recursive=true&IncludeItemTypes=Episode&Fields=Path,Trickplay,MediaSources")["Items"]
        return {root / row["Path"].lstrip("/"): row for row in rows if row["Path"].endswith(".strm")}

    def check_tile(item):
        ident = item["Id"]
        assert any(s["Id"] == ident and s["IsRemote"] for s in item["MediaSources"])
        assert "320" in item["Trickplay"].get(ident, {}), item.get("Trickplay")
        path = f"Videos/{ident}/Trickplay/320/"
        assert b"#EXTM3U" in api(path + "tiles.m3u8")
        assert api(path + "0.jpg") == source.read_bytes()

    rows = lookup()
    check_tile(rows[auto])
    info = rows[auto]["Trickplay"][rows[auto]["Id"]]["320"]
    # Jellyfin does not probe every remote STRM during a scan. Its native fallback
    # counts all cells in the tile when the item does not yet have a duration.
    if not rows[auto].get("RunTimeTicks"):
        assert info["ThumbnailCount"] == info["TileWidth"] * info["TileHeight"], info
    for media in (late, empty, control):
        assert not rows[media].get("Trickplay"), media
    add_tiles(late, organized=False)
    run(repair)
    updated = lookup()
    check_tile(updated[late])
    assert updated[auto]["Trickplay"] == rows[auto]["Trickplay"]
    run(repair)
    final = lookup()
    for media in (auto, late):
        assert final[media]["Trickplay"] == updated[media]["Trickplay"]
    for media in (empty, control):
        assert not final[media].get("Trickplay"), media
    if with_sidecar:
        # The decorator can serve legacy tiles without a database row. Verify native
        # discovery actually saved each width, including the one added after import.
        name = next(f["Name"] for f in api("System/Logs") if f["Name"].startswith("log_"))
        log = api("System/Logs/Log?name=" + name).decode()
        for media in (auto, late):
            assert any("Discovered existing trickplay 320" in line and media.name in line for line in log.splitlines())
    print("Verified STRM discovery on import, late legacy tiles, daily trigger, repeat repair, empty and disabled controls.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("private_fixture", type=Path)
    parser.add_argument("test_url")
    parser.add_argument("--with-sidecar", action="store_true")
    args = parser.parse_args()
    verify(args.private_fixture, args.test_url, args.with_sidecar)
