"""Allowlisted progress events for the native benchmark subprocesses."""
from datetime import datetime, timezone
import json
import math
import os
import re
import threading
import time

PREFIX = "ORCHESTRIX_PROGRESS "
CHOICES = {
    "benchmark": {"paired", "growth", "qualified"},
    "phase": {"setup", "idle", "warmup", "load", "reconcile", "delivery", "visibility", "replay",
              "cleanup", "build", "seed", "reference", "upgrade", "empty", "authority", "checkpoint",
              "structure", "mutation", "projection", "targets", "transport", "profiles"},
    "state": {"executing", "waiting", "stalled", "completed", "failed"},
    "order": {"on-first", "off-first"}, "arm": {"on", "off"},
}
LIMITS = {"completedWorkflows": 100, "requiredWorkflows": 100, "historySize": 10000, "requiredHistorySize": 10000,
          "workers": 2, "elapsedSeconds": 604800, "loadAverage1m": 1000000}
REQUIRED = {"benchmark", "phase", "state", "lastActivityUtc", "elapsedSeconds"}


def parse_progress(line):
    if not line.startswith(PREFIX) or len(line) > 1024:
        return None
    try:
        event = json.loads(line[len(PREFIX):])
        if not isinstance(event, dict) or not REQUIRED <= event.keys() <= CHOICES.keys() | LIMITS.keys() | {"lastActivityUtc"}:
            return None
        for name in CHOICES.keys() & event.keys():
            if event[name] not in CHOICES[name]:
                return None
        for name in LIMITS.keys() & event.keys():
            value = event[name]
            if type(value) not in (int, float) or not math.isfinite(value) or not 0 <= value <= LIMITS[name]:
                return None
            if name not in ("elapsedSeconds", "loadAverage1m") and type(value) is not int:
                return None
        if (event.get("completedWorkflows", 0) > event.get("requiredWorkflows", 100) or
                event.get("historySize", 0) > event.get("requiredHistorySize", 10000)):
            return None
        stamp = event["lastActivityUtc"]
        if not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z", stamp):
            return None
        datetime.fromisoformat(stamp[:-1])
        return event
    except (ValueError, TypeError, OverflowError, RecursionError):
        return None


class Progress:
    def __init__(self, benchmark, **configuration):
        self.fields = {"benchmark": benchmark, "phase": "setup", "state": "executing", **configuration}
        self.started = self.last_activity = time.monotonic()
        self.last_wall = time.time()
        self.seed_counter = None
        self.lock = threading.Lock()
        self.stop = threading.Event()
        self.thread = threading.Thread(target=self.heartbeat, daemon=True)

    def __enter__(self):
        self.emit()
        self.thread.start()
        return self

    def __exit__(self, kind, *_):
        self.stop.set()
        self.thread.join()
        self.update(state="failed" if kind or self.fields["state"] == "failed" else "completed")

    def update(self, **values):
        with self.lock:
            self.fields.update(values)
            self.last_activity, self.last_wall = time.monotonic(), time.time()
        self.emit()

    def completed(self):
        # Updating memory keeps formatting, pipes and process sampling out of each workflow.
        with self.lock:
            self.fields["completedWorkflows"] += 1
            self.last_activity, self.last_wall = time.monotonic(), time.time()

    def event(self):
        with self.lock:
            if self.fields["phase"] == "seed" and self.seed_counter is not None:
                try:
                    with self.seed_counter.open("r", encoding="ascii") as counter:
                        text = counter.read(6)
                    if re.fullmatch(r"[0-9]{1,5}", text):
                        count = int(text)
                        if self.fields["historySize"] < count <= self.fields["requiredHistorySize"]:
                            self.fields["historySize"] = count
                            self.last_activity, self.last_wall = time.monotonic(), time.time()
                except (FileNotFoundError, UnicodeError):
                    pass
            event = self.fields.copy()
            now = time.monotonic()
            if event["phase"] == "load" and event["state"] == "executing" and now - self.last_activity > 60:
                event["state"] = "stalled"
            event["lastActivityUtc"] = datetime.fromtimestamp(self.last_wall, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
            event["elapsedSeconds"] = round(now - self.started, 3)
        try:
            event["loadAverage1m"] = round(os.getloadavg()[0], 2)
        except (AttributeError, OSError):
            pass
        return event

    def emit(self):
        line = PREFIX + json.dumps(self.event(), separators=(",", ":"))
        if parse_progress(line) is None:
            raise ValueError("Invalid benchmark progress record")
        print(line, flush=True)

    def heartbeat(self):
        while not self.stop.wait(10):
            self.emit()
