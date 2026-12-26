#!/usr/bin/env python3
"""Bytes on the wire that browsers get from the map server, and the processor time it takes. Compressed, as a real browser asks for it.

Usage: tools/measure-map.py PORT PID BROWSERS ZOOM [SECONDS]
The browsers all look at the whole of London (zoom below 13) or at about a phone's worth of the centre.
"""
import json, os, socket, struct, sys, threading, time

port, pid, browsers, zoom = int(sys.argv[1]), sys.argv[2], int(sys.argv[3]), float(sys.argv[4])
seconds = int(sys.argv[5]) if len(sys.argv) > 5 else 60
SETTLE = 5
BOX = [-0.6, 51.2, 0.4, 51.8] if zoom < 13 else [-0.155, 51.485, -0.085, 51.535]
first, later, lost = [0] * browsers, [0] * browsers, []
began = time.monotonic()


def frame(kind, body):
    mask = os.urandom(4)
    size = bytes([128 | len(body)]) if len(body) < 126 else bytes([254]) + struct.pack(">H", len(body))
    return bytes([128 | kind]) + size + mask + bytes(b ^ mask[i % 4] for i, b in enumerate(body))


def browse(i):
    try:
        wire = socket.create_connection(("127.0.0.1", port))
        wire.sendall((f"GET /ws/map HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\n"
                      "Sec-WebSocket-Key: MDEyMzQ1Njc4OWFiY2RlZg==\r\nSec-WebSocket-Extensions: permessage-deflate; client_max_window_bits\r\n\r\n").encode())  # gitleaks:allow (the sample key of RFC 6455)
        read = wire.makefile("rb")
        head = b""
        while not head.endswith(b"\r\n\r\n"):
            head += read.readline()
        assert b" 101 " in head and b"permessage-deflate" in head, head
        wire.sendall(frame(1, json.dumps({"type": "view", "bbox": BOX, "zoom": zoom}).encode()))
        while True:
            kind, size = read.read(2)
            long = {126: 2, 127: 8}.get(size, 0)
            if long:
                size = int.from_bytes(read.read(long), "big")
            body = read.read(size)
            if kind & 15 == 9:
                wire.sendall(frame(10, body))  # the server drops a browser that does not answer a ping
            (first if time.monotonic() - began < SETTLE else later)[i] += 2 + long + size
    except Exception as e:
        lost.append(repr(e))


def cpu():
    parts = open(f"/proc/{pid}/stat").read().rsplit(")", 1)[1].split()
    return (int(parts[11]) + int(parts[12])) / os.sysconf("SC_CLK_TCK")


for i in range(browsers):
    threading.Thread(target=browse, args=(i,), daemon=True).start()
time.sleep(SETTLE)
start = cpu()
time.sleep(seconds)
used = cpu() - start
rss = next(int(l.split()[1]) // 1024 for l in open(f"/proc/{pid}/status") if l.startswith("VmRSS"))
print(f"{browsers} browsers at zoom {zoom:g}: first {sum(first) / browsers / 1000:.0f} KB, then {sum(later) / browsers / 1000 * 60 / seconds:.0f} KB a minute each; "
      f"processor {used / seconds * 100:.1f}% of one core; {rss} MB; lost {len(lost)} {lost[:1]}")
