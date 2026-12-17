#!/usr/bin/env python3
"""Protocol checks for oses-statusd. Usage: status-proto.py <socket>
Prints "ok: ..." / "FAIL: ..." lines, exit code 1 on any failure."""
import json
import re
import socket
import sys
import time

path = sys.argv[1]
failed = False


def check(cond, msg):
    global failed
    print(("  ok: " if cond else "  FAIL: ") + msg)
    if not cond:
        failed = True


def connect():
    s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    s.settimeout(2)
    s.connect(path)
    return s, s.makefile("rb")


s, f = connect()
t0 = time.monotonic()
s.sendall(b"status\n")
line = f.readline()
dt = (time.monotonic() - t0) * 1000
print("  reply: " + line.decode().rstrip())
check(line.endswith(b"\n") and line.count(b"\n") == 1, "one line ending in \\n")
d = json.loads(line)
check(set(d) == {"time", "tz", "wifi", "battery"}, "keys time, tz, wifi, battery")
check(re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d[+-]\d\d:\d\d", d["time"]) is not None, "time is ISO 8601 with offset: " + d["time"])
check(d["tz"] is None or isinstance(d["tz"], str), "tz: %r" % d["tz"])
w = d["wifi"]
check(w["state"] in ("connected", "disconnected", "unavailable"), "wifi.state: " + w["state"])
if w["state"] == "connected":
    check(isinstance(w["ssid"], str) and isinstance(w["signal"], (int, type(None))), "connected: ssid string, signal int")
else:
    check(w["ssid"] is None and w["signal"] is None, "not connected: ssid and signal null")
check(d["battery"] is None or (0 <= d["battery"]["percent"] <= 100), "battery: %r" % d["battery"])
print("  first reply took %.1f ms" % dt)

# Several commands on one connection, one split across two writes.
s.sendall(b"bogus\n")
check(json.loads(f.readline()) == {"error": "unknown command"}, "unknown command -> error")
s.sendall(b"sta")
time.sleep(0.1)
s.sendall(b"tus\r\n")
check("time" in json.loads(f.readline()), "command split across writes, CRLF")
s.sendall(b"status\nstatus\n")
check("time" in json.loads(f.readline()) and "time" in json.loads(f.readline()), "two commands in one write")
t0 = time.monotonic()
for _ in range(100):
    s.sendall(b"status\n")
    f.readline()
print("  100 status requests: %.1f ms" % ((time.monotonic() - t0) * 1000))
s.close()

# Over-long line -> error, connection closed.
s, f = connect()
s.sendall(b"x" * 300)
check(json.loads(f.readline()) == {"error": "line too long"}, "long line -> error")
try:
    closed = f.readline() == b""
except ConnectionResetError:  # unread bytes left in our buffer -> RST
    closed = True
check(closed, "connection closed after long line")
s.close()

# Many clients at once (limit 16): the daemon must survive.
socks = []
for _ in range(20):
    try:
        socks.append(connect()[0])
    except OSError:
        pass
for x in socks:
    x.close()
s, f = connect()
s.sendall(b"status\n")
check("time" in json.loads(f.readline()), "still serving after 20 parallel connections")
s.close()

sys.exit(1 if failed else 0)
