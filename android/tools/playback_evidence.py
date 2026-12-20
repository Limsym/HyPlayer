"""Generate deterministic local WAVs or audit a completed monitor_playback.py run offline.

The monitor samples MediaSession transport state. A successful audit cannot establish audible
gaplessness, sound quality, device energy usage, or behavior in between two observations.
"""
import argparse
import array
import hashlib
import json
import math
import sys
import wave
from pathlib import Path

CLIPS = (
    ("01-Tide", 44100, 19, 220),
    ("02-Still", 48000, 23, 246.94),
    ("03-Echo", 44100, 25, 261.63),
    ("04-Dawn", 48000, 30, 329.63),
    ("05-Long-play", 44100, 120, 392),
)
DURATIONS = tuple(seconds * 1000 for _, _, seconds, _ in CLIPS)


def clips(directory):
    directory.mkdir(parents=True, exist_ok=False)
    for name, rate, seconds, base in CLIPS:
        path = directory / (name + ".wav")
        with wave.open(str(path), "wb") as writer:
            writer.setnchannels(1)
            writer.setsampwidth(2)
            writer.setframerate(rate)
            parts = []
            for k, semitones in enumerate([0, 4, 7, 14, 12, 7, 4, 2]):
                pitch = base * 2 ** (semitones / 12)
                amplitude = 450 * (0.65 + 0.35 * math.cos(k))
                samples = array.array("h", (
                    round(amplitude * math.sin(math.pi * i / rate) ** 2 *
                          (math.sin(2 * math.pi * pitch * i / rate) +
                           0.25 * math.sin(4 * math.pi * pitch * i / rate)))
                    for i in range(rate)))
                if sys.byteorder != "little":
                    samples.byteswap()
                parts.append(samples.tobytes())
            for second in range(seconds):
                writer.writeframesraw(parts[second % len(parts)])
        print(hashlib.sha256(path.read_bytes()).hexdigest(), path.name)


def audit(samples, status, minimum_seconds, minimum_tracks):
    """Recalculate independent counters, including comparisons with the elapsed device clock."""
    faults = []
    gaps = []
    prior = None
    last_elapsed = -1
    last_motion_time = None
    expected_ms = 0
    moved_ms = 0
    largest_step_error = 0
    first_uptime = None
    totals = dict(samples=0, unavailable=0, awake=0, errors=0, notPlaying=0, badQueue=0,
                  transitions=0, unexpectedOrder=0, wraps=0)
    states = {}
    max_interval = 0
    valid = 0
    sequence_errors = 0

    def fault(reason, row):
        nonlocal sequence_errors
        sequence_errors += 1
        if len(faults) < 12:
            faults.append(dict(reason=reason, elapsed=row))

    for row in samples:
        elapsed = row["elapsed"]
        if not math.isfinite(elapsed) or elapsed < 0 or elapsed <= last_elapsed:
            raise ValueError("Elapsed time is not a strictly increasing finite sequence")
        if last_elapsed < 0 and elapsed > 10:
            fault("missing-start", elapsed)
        last_elapsed = elapsed
        totals["samples"] += 1
        state = row["status"]
        states[state] = states.get(state, 0) + 1
        if "slot" not in row:
            if state != "ADB_SAMPLE_FAILED":
                fault("missing-active-session", elapsed)
            totals["unavailable"] += 1
            if len(gaps) < 12:
                gaps.append(elapsed)
            continue

        valid += 1
        slot, position = row["slot"], row["positionMs"]
        uptime, updated = row["uptime"], row["updated"]
        if first_uptime is None:
            first_uptime = uptime
        totals["awake"] += int(row["wakefulness"] not in ("Asleep", "Dozing"))
        totals["errors"] += int(row["error"])
        totals["notPlaying"] += int(state not in ("PLAYING", "BUFFERING"))
        if row["size"] != len(DURATIONS) or slot not in range(len(DURATIONS)):
            totals["badQueue"] += 1
            fault("invalid-queue", elapsed)
            prior = None
            continue
        if not math.isfinite(uptime) or not 0 <= position <= DURATIONS[slot]:
            fault("invalid-clock-or-position", elapsed)

        if prior is None:
            last_motion_time = elapsed
        else:
            prior_slot = prior["slot"]
            interval = elapsed - prior["elapsed"]
            max_interval = max(interval, max_interval)
            if interval > 10 and len(gaps) < 12:
                gaps.append({"from": prior["elapsed"], "to": elapsed,
                             "sameSlot": prior_slot == slot, "advanceMs": position - prior["positionMs"]})
            if uptime < prior["uptime"] or updated < prior["updated"]:
                fault("backwards-clock", elapsed)
            if prior_slot != slot:
                if slot == (prior_slot + 1) % len(DURATIONS):
                    totals["transitions"] += 1
                    totals["wraps"] += int(slot == 0)
                else:
                    totals["unexpectedOrder"] += 1
                    fault("wrong-order", elapsed)
            advance = position - prior["positionMs"] + (DURATIONS[prior_slot] if slot != prior_slot else 0)
            if advance < 0:
                fault("backwards-position", elapsed)
            if advance > 0:
                last_motion_time = elapsed
            elif elapsed - last_motion_time >= 15:
                fault("stationary", elapsed)
            # MediaSession.position is measured at updated, earlier than the adb read.
            # Compare these timestamps, not the position to the wall clock of the sample.
            delta = updated - prior["updated"]
            step_error = abs(advance - delta)
            largest_step_error = max(largest_step_error, step_error)
            if step_error > 1500:
                fault("media-clock-mismatch", elapsed)
            moved_ms += advance
            expected_ms += delta
        prior = row

    duration = round(prior["uptime"] - first_uptime, 3) if prior else 0
    if not status.get("finished") or last_elapsed < minimum_seconds or duration < minimum_seconds or (
            not math.isfinite(duration) or abs(duration - last_elapsed) > 10):
        fault("duration-or-completion", last_elapsed)
    if prior is not None and prior["status"] != "PLAYING":
        fault("not-playing-at-end", last_elapsed)
    if expected_ms < minimum_seconds * 1000 - 10000 or moved_ms < minimum_seconds * 980:
        fault("insufficient-movement", last_elapsed)
    if totals["transitions"] < minimum_tracks:
        fault("too-few-transitions", last_elapsed)
    if not valid or any(totals[k] for k in ("awake", "errors", "notPlaying", "badQueue", "unexpectedOrder")):
        fault("session-health", last_elapsed)
    for key, value in {**totals, "states": states, "elapsed": last_elapsed}.items():
        if status.get(key) != value:
            fault("summary-mismatch-" + key, last_elapsed)
    incomplete = bool(gaps) or totals["unavailable"] > 0
    result = "failed" if sequence_errors else ("incomplete" if incomplete else "passed")
    return dict(result=result, elapsed=last_elapsed, deviceSeconds=duration, valid=valid, **totals, states=states,
                maximumValidInterval=round(max_interval, 3), gaps=gaps, mediaAdvanceMs=moved_ms,
                mediaClockMs=expected_ms, maximumStepErrorMs=largest_step_error, issueCount=sequence_errors,
                issues=faults)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="mode", required=True)
    make = commands.add_parser("clips")
    make.add_argument("directory", type=Path)
    verify = commands.add_parser("verify")
    verify.add_argument("directory", type=Path)
    verify.add_argument("--seconds", type=int, default=7200)
    verify.add_argument("--transitions", type=int, default=20)
    opts = parser.parse_args()
    if opts.mode == "clips":
        clips(opts.directory)
        return 0
    if opts.seconds < 1 or opts.transitions < 1:
        parser.error("Both thresholds must be positive")
    source = opts.directory / "samples.jsonl"
    meta = json.loads((opts.directory / "status.json").read_text(encoding="utf-8"))
    with source.open(encoding="utf-8") as stream:
        report = audit((json.loads(line) for line in stream), meta, opts.seconds, opts.transitions)
    report["samplesSHA256"] = hashlib.sha256(source.read_bytes()).hexdigest()
    print(json.dumps(report, ensure_ascii=True, indent=2, allow_nan=False))
    return {"passed": 0, "failed": 1, "incomplete": 2}[report["result"]]


if __name__ == "__main__":
    sys.exit(main())
