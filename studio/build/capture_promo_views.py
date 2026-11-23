#!/usr/bin/env python3
"""通过 Chrome DevTools Protocol 点击导航后截图，抓取创作台的各个视图。

为什么不用 URL 参数：创作台的视图是 React useState，没有路由，
换视图只能真的点按钮。这里用 CDP 驱动无头 Chrome，点完再截。

用法：
  python studio/build/capture_promo_views.py [输出目录]
"""

from __future__ import annotations

import base64
import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.request

BASE_URL = "http://127.0.0.1:8191/"
VIEWPORT_W, VIEWPORT_H = 1600, 1000

# 侧边栏按钮文案（对应 App.tsx 的 nav 定义）
VIEWS = [
    ("create", "AI 创作台"),
    ("assets", "资产库"),
    ("decompose", "拆解生成"),
    ("tools", "图像工具"),
    ("templates", "模板配方"),
]


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def find_chrome() -> str:
    for path in (
        r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    ):
        if os.path.exists(path):
            return path
    raise SystemExit("找不到 Chrome 或 Edge")


class CDP:
    def __init__(self, port: int) -> None:
        self.ws_url = self._wait_for_target(port)
        self.next_id = 1
        self.sock = self._connect(self.ws_url)

    @staticmethod
    def _wait_for_target(port: int) -> str:
        deadline = time.time() + 25
        while time.time() < deadline:
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=2) as r:
                    targets = json.load(r)
                for t in targets:
                    if t.get("type") == "page" and t.get("webSocketDebuggerUrl"):
                        return t["webSocketDebuggerUrl"]
            except Exception:
                pass
            time.sleep(0.4)
        raise SystemExit("等待 Chrome 调试端口超时")

    @staticmethod
    def _connect(ws_url: str):
        # 极简 WebSocket 客户端，避免依赖第三方库
        from urllib.parse import urlparse

        u = urlparse(ws_url)
        s = socket.create_connection((u.hostname, u.port), timeout=30)
        key = base64.b64encode(os.urandom(16)).decode()
        handshake = (
            f"GET {u.path} HTTP/1.1\r\n"
            f"Host: {u.hostname}:{u.port}\r\n"
            "Upgrade: websocket\r\n"
            "Connection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\n"
            "Sec-WebSocket-Version: 13\r\n\r\n"
        )
        s.sendall(handshake.encode())
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = s.recv(4096)
            if not chunk:
                raise SystemExit("WebSocket 握手失败")
            buf += chunk
        if b"101" not in buf.split(b"\r\n")[0]:
            raise SystemExit(f"WebSocket 握手被拒绝: {buf[:200]!r}")
        return s

    def _send(self, payload: bytes) -> None:
        header = bytearray([0x81])
        n = len(payload)
        if n < 126:
            header.append(0x80 | n)
        elif n < 65536:
            header.append(0x80 | 126)
            header += n.to_bytes(2, "big")
        else:
            header.append(0x80 | 127)
            header += n.to_bytes(8, "big")
        mask = os.urandom(4)
        header += mask
        masked = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
        self.sock.sendall(bytes(header) + masked)

    def _recv_exact(self, n: int) -> bytes:
        buf = b""
        while len(buf) < n:
            chunk = self.sock.recv(n - len(buf))
            if not chunk:
                raise SystemExit("WebSocket 连接中断")
            buf += chunk
        return buf

    def _recv(self) -> str:
        while True:
            b1, b2 = self._recv_exact(2)
            opcode = b1 & 0x0F
            masked = b2 & 0x80
            length = b2 & 0x7F
            if length == 126:
                length = int.from_bytes(self._recv_exact(2), "big")
            elif length == 127:
                length = int.from_bytes(self._recv_exact(8), "big")
            mask = self._recv_exact(4) if masked else None
            data = self._recv_exact(length)
            if mask:
                data = bytes(b ^ mask[i % 4] for i, b in enumerate(data))
            if opcode == 0x1:
                return data.decode("utf-8", "ignore")
            if opcode == 0x8:
                raise SystemExit("WebSocket 被关闭")

    def call(self, method: str, **params) -> dict:
        msg_id = self.next_id
        self.next_id += 1
        self._send(json.dumps({"id": msg_id, "method": method, "params": params}).encode())
        while True:
            text = self._recv()
            try:
                data = json.loads(text)
            except Exception:
                continue
            if data.get("id") == msg_id:
                return data

    def eval(self, expression: str) -> object:
        res = self.call("Runtime.evaluate", expression=expression, returnByValue=True, awaitPromise=True)
        return res.get("result", {}).get("result", {}).get("value")

    def shot(self, path: str) -> bool:
        res = self.call("Page.captureScreenshot", format="png")
        data = res.get("result", {}).get("data")
        if not data:
            return False
        with open(path, "wb") as f:
            f.write(base64.b64decode(data))
        return True


def main() -> None:
    repo = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(repo, "output", "promo", "web")
    os.makedirs(out_dir, exist_ok=True)

    chrome = find_chrome()
    port = free_port()
    profile = tempfile.mkdtemp(prefix="promo-cdp-")
    proc = subprocess.Popen(
        [
            chrome,
            "--headless=new",
            f"--remote-debugging-port={port}",
            f"--user-data-dir={profile}",
            f"--window-size={VIEWPORT_W},{VIEWPORT_H}",
            "--force-device-scale-factor=1",
            "--hide-scrollbars",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-gpu",
            BASE_URL,
        ],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )

    try:
        cdp = CDP(port)
        cdp.call("Page.enable")
        cdp.call("Runtime.enable")
        cdp.call("Emulation.setDeviceMetricsOverride",
                 width=VIEWPORT_W, height=VIEWPORT_H, deviceScaleFactor=1, mobile=False)
        time.sleep(5.0)  # 等 React 挂载 + 首次数据拉取

        for key, label in VIEWS:
            clicked = cdp.eval(f"""
                (() => {{
                  const btns = [...document.querySelectorAll('button')];
                  const target = btns.find(b => b.textContent.trim().startsWith({json.dumps(label)}));
                  if (!target) return 'not-found';
                  target.click();
                  return 'clicked';
                }})()
            """)
            print(f"  {key}: {clicked}")
            time.sleep(3.2)
            out = os.path.join(out_dir, f"studio-{key}.png")
            if cdp.shot(out):
                print(f"    saved {os.path.basename(out)} ({os.path.getsize(out) // 1024} KB)")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        shutil.rmtree(profile, ignore_errors=True)

    print(f"outdir: {out_dir}")


if __name__ == "__main__":
    main()
