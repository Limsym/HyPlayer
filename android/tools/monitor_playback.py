"""Read-only MediaSession/PowerManager sampler for an already playing, screen-off preview.

Use the five generated clips in repeat-all mode. The observer never presses Play or Next,
does not save addresses, file names, or song titles, and will not reconnect a stopped player.
"""
import argparse
import datetime as dt
import json
import os
import re
import subprocess
import time
from pathlib import Path

PACKAGE = "io.github.limsym.hyplayer.preview"


def observe(serial):
    command = [
        "adb", "-s", serial, "shell",
        "cat /proc/uptime; dumpsys power | grep 'mWakefulness=' | head -1; "
        "dumpsys media_session | grep -F -A 12 'package=" + PACKAGE + "' | head -13",
    ]
    result = subprocess.run(command, timeout=12, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                            encoding="utf-8", errors="replace", check=True).stdout
    power = re.search(r"mWakefulness=(\w+)", result)
    playback = re.search(r"state=PlaybackState \{state=(\w+)\(\d+\), position=(-?\d+), .+?updated=(\d+), .*?active item id=(-?\d+), error=(.*?)\}", result)
    queue = re.search(r"queueTitle=[^\n]+size=(\d+)", result)
    if not power or not playback or not queue or "active=true" not in result:
        return {"status": "NO_SESSION"}
    state, position, updated, slot, problem = playback.groups()
    return {
        "status": state, "slot": int(slot), "positionMs": int(position), "updated": int(updated),
        "size": int(queue.group(1)), "wakefulness": power.group(1), "error": problem != "null",
        "uptime": float(result.split()[0]),
    }


def utc():
    return dt.datetime.now(dt.timezone.utc).isoformat(timespec="milliseconds")


def snapshot(target, report):
    temp = target.with_suffix(".new")
    temp.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    os.replace(temp, target)


def run(args):
    where = Path(args.output)
    where.mkdir(parents=True, exist_ok=False)
    first = observe(args.serial)
    if (first.get("status") != "PLAYING" or first.get("size") != 5 or first.get("error")
            or first.get("wakefulness") not in ("Dozing", "Asleep")):
        raise SystemExit("Start the five-item queue in repeat-all mode and turn the test screen off before observing.")
    started = time.monotonic()
    summary = dict(startedUTC=utc(), targetSeconds=args.seconds, samples=0, transitions=0, wraps=0,
                   unexpectedOrder=0, awake=0, unavailable=0, badQueue=0, errors=0, notPlaying=0,
                   longestGap=0, longestUnchanged=0, states={}, finished=False)
    last_slot = None
    last_motion = previous = 0
    prior = None
    interval = 5
    checkpoint = 1800
    out = where / "status.json"
    with (where / "samples.jsonl").open("x", encoding="utf-8") as samples:
        while True:
            try:
                data = first if not summary["samples"] else observe(args.serial)
            except (subprocess.SubprocessError, OSError, ValueError):
                data = {"status": "ADB_SAMPLE_FAILED"}
            elapsed = round(time.monotonic()-started, 3)
            data.update(elapsed=elapsed, utc=utc())
            samples.write(json.dumps(data) + "\n")
            samples.flush()
            summary["elapsed"] = elapsed
            summary["lastUTC"] = data["utc"]
            summary["samples"] += 1
            summary["longestGap"] = max(summary["longestGap"], round(elapsed - previous, 3))
            previous = elapsed
            state = data["status"]
            summary["states"][state] = summary["states"].get(state, 0) + 1
            if "slot" not in data:
                summary["unavailable"] += 1
            else:
                summary["deviceSeconds"] = round(data["uptime"] - first["uptime"], 3)
                summary["awake"] += int(data["wakefulness"] not in ("Dozing", "Asleep"))
                summary["badQueue"] += int(data["size"] != 5 or data["slot"] not in range(5))
                summary["errors"] += int(data["error"])
                summary["notPlaying"] += int(state not in ("PLAYING", "BUFFERING"))
                point = (data["slot"], data["positionMs"])
                if point != prior:
                    prior = point
                    last_motion = elapsed
                summary["longestUnchanged"] = max(summary["longestUnchanged"], round(elapsed - last_motion, 3))
                slot = data["slot"]
                if last_slot is not None and slot != last_slot:
                    if slot == (last_slot + 1) % 5:
                        summary["transitions"] += 1
                        summary["wraps"] += int(slot == 0)
                    else:
                        summary["unexpectedOrder"] += 1
                last_slot = slot
                summary["lastSlot"] = slot
            if elapsed >= checkpoint:
                snapshot(where / ("at-%ds.json" % checkpoint), summary)
                checkpoint += 1800
            summary["finished"] = elapsed >= args.seconds
            snapshot(out, summary)
            if summary["finished"]:
                print(json.dumps(summary, indent=2), flush=True)
                return
            time.sleep(max(0.5, min(args.seconds - elapsed + 1, interval - elapsed % interval)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--serial", required=True)
    parser.add_argument("--seconds", type=int, default=7220)
    parser.add_argument("--output", required=True)
    options = parser.parse_args()
    if options.seconds < 1:
        parser.error("Seconds must be positive")
    run(options)
