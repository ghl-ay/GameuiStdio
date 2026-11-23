#!/usr/bin/env python3
"""录制创作台的真机操作演示：用 CDP 操作页面并连续截帧，最后编码成视频。

为什么不用屏幕录制：
  - 系统录屏受 DPI 缩放影响，取到的分辨率和页面实际渲染尺寸不一致；
  - CDP 的 Page.captureScreenshot 拿到的是精确的视口像素，且能和操作精确对时。

演示脚本是「输入提示词 → 提交生成 → 观察队列 → 展示结果」，
每一步之间按固定节奏截帧，形成有节奏的操作过程。

用法：
  python studio/build/record_demo.py [输出目录]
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
from urllib.parse import urlparse

BASE_URL = "http://127.0.0.1:8191/"
VIEWPORT_W, VIEWPORT_H = 1600, 1000
FPS = 15  # 交互演示不需要 30fps，体积和时间都省一半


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
        self.sock = self._connect(self._wait_target(port))
        self.next_id = 1

    @staticmethod
    def _wait_target(port: int) -> str:
        deadline = time.time() + 25
        while time.time() < deadline:
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=2) as r:
                    for t in json.load(r):
                        if t.get("type") == "page" and t.get("webSocketDebuggerUrl"):
                            return t["webSocketDebuggerUrl"]
            except Exception:
                pass
            time.sleep(0.4)
        raise SystemExit("等待调试端口超时")

    @staticmethod
    def _connect(ws_url: str):
        u = urlparse(ws_url)
        s = socket.create_connection((u.hostname, u.port), timeout=40)
        key = base64.b64encode(os.urandom(16)).decode()
        s.sendall((
            f"GET {u.path} HTTP/1.1\r\nHost: {u.hostname}:{u.port}\r\n"
            "Upgrade: websocket\r\nConnection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n"
        ).encode())
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = s.recv(4096)
            if not chunk:
                raise SystemExit("握手失败")
            buf += chunk
        if b"101" not in buf.split(b"\r\n")[0]:
            raise SystemExit(f"握手被拒: {buf[:120]!r}")
        return s

    def _send(self, payload: bytes) -> None:
        h = bytearray([0x81])
        n = len(payload)
        if n < 126:
            h.append(0x80 | n)
        elif n < 65536:
            h.append(0x80 | 126)
            h += n.to_bytes(2, "big")
        else:
            h.append(0x80 | 127)
            h += n.to_bytes(8, "big")
        mask = os.urandom(4)
        h += mask
        self.sock.sendall(bytes(h) + bytes(b ^ mask[i % 4] for i, b in enumerate(payload)))

    def _read(self, n: int) -> bytes:
        buf = b""
        while len(buf) < n:
            c = self.sock.recv(n - len(buf))
            if not c:
                raise SystemExit("连接断开")
            buf += c
        return buf

    def _recv(self) -> str:
        while True:
            b1, b2 = self._read(2)
            op = b1 & 0x0F
            ln = b2 & 0x7F
            if ln == 126:
                ln = int.from_bytes(self._read(2), "big")
            elif ln == 127:
                ln = int.from_bytes(self._read(8), "big")
            mask = self._read(4) if b2 & 0x80 else None
            data = self._read(ln)
            if mask:
                data = bytes(b ^ mask[i % 4] for i, b in enumerate(data))
            if op == 0x1:
                return data.decode("utf-8", "ignore")
            if op == 0x8:
                raise SystemExit("连接关闭")

    def call(self, method: str, **params) -> dict:
        mid = self.next_id
        self.next_id += 1
        self._send(json.dumps({"id": mid, "method": method, "params": params}).encode())
        while True:
            try:
                d = json.loads(self._recv())
            except Exception:
                continue
            if d.get("id") == mid:
                return d

    def eval(self, expr: str):
        r = self.call("Runtime.evaluate", expression=expr, returnByValue=True, awaitPromise=True)
        return r.get("result", {}).get("result", {}).get("value")

    def frame(self) -> bytes | None:
        r = self.call("Page.captureScreenshot", format="png")
        data = r.get("result", {}).get("data")
        return base64.b64decode(data) if data else None


def main() -> None:
    repo = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(repo, "output", "promo", "demo")
    os.makedirs(out_dir, exist_ok=True)

    chrome = find_chrome()
    port = free_port()
    profile = tempfile.mkdtemp(prefix="promo-demo-")
    proc = subprocess.Popen(
        [chrome, "--headless=new", f"--remote-debugging-port={port}",
         f"--user-data-dir={profile}", f"--window-size={VIEWPORT_W},{VIEWPORT_H}",
         "--force-device-scale-factor=1", "--hide-scrollbars",
         "--no-first-run", "--no-default-browser-check", "--disable-gpu", BASE_URL],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )

    frames_dir = os.path.join(out_dir, "frames")
    shutil.rmtree(frames_dir, ignore_errors=True)
    os.makedirs(frames_dir)

    try:
        cdp = CDP(port)
        cdp.call("Page.enable")
        cdp.call("Runtime.enable")
        cdp.call("Emulation.setDeviceMetricsOverride",
                 width=VIEWPORT_W, height=VIEWPORT_H, deviceScaleFactor=1, mobile=False)
        time.sleep(6.0)

        n = 0
        def grab(count: int, interval: float = 0.10) -> None:
            """连续截若干帧，构成一段"静止但真实"的画面。"""
            nonlocal n
            for _ in range(count):
                img = cdp.frame()
                if img:
                    with open(os.path.join(frames_dir, f"{n:05d}.png"), "wb") as f:
                        f.write(img)
                    n += 1
                time.sleep(interval)

        def type_into(selector_js: str, text: str, per_char: float = 0.055) -> None:
            """逐字输入，产生真实的打字节奏。

            React 的受控组件用 value tracker 拦截赋值，直接 el.value = x 不会触发
            onChange。必须拿 HTMLTextAreaElement.prototype 上的原生 setter 赋值，
            再手动派发 input 事件，React 才会认为值真的变了。
            """
            nonlocal n
            setup = f"""
                (() => {{
                  const el = {selector_js};
                  if (!el) return 'no-el';
                  el.focus();
                  const proto = el instanceof HTMLTextAreaElement
                    ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                  const setter = Object.getOwnPropertyDescriptor(proto, 'value').set;
                  setter.call(el, '');
                  el.dispatchEvent(new Event('input', {{bubbles: true}}));
                  window.__promoSet = (v) => {{
                    setter.call(el, v);
                    el.dispatchEvent(new Event('input', {{bubbles: true}}));
                  }};
                  window.__promoCurrent = '';
                  return 'ok';
                }})()
            """
            state = cdp.eval(setup)
            if state != "ok":
                print(f"  type_into: {state}")
                return
            for i, ch in enumerate(text, 1):
                cdp.eval(f"""
                    (() => {{
                      if (!window.__promoSet) return;
                      window.__promoCurrent += {json.dumps(ch)};
                      window.__promoSet(window.__promoCurrent);
                    }})()
                """)
                time.sleep(per_char)
                if i % 2 == 0:
                    img = cdp.frame()
                    if img:
                        with open(os.path.join(frames_dir, f"{n:05d}.png"), "wb") as f:
                            f.write(img)
                        n += 1

        # --- 演示 1：切到创作台，停留展示画布 ---
        cdp.eval("""
            (() => {
              const b = [...document.querySelectorAll('button')].find(x => x.textContent.includes('AI 创作台'));
              if (b) b.click();
            })()
        """)
        time.sleep(3.0)
        grab(45, 0.07)   # ≈3.1s

        # --- 演示 2：逐字输入提示词 ---
        prompt = "游戏技能图标：火焰箭矢，暗色背景，发光边缘，菱形边框"
        type_into("document.querySelector('textarea')", prompt)
        grab(20, 0.07)   # 输入完成后停顿，让人看清提示词

        # --- 演示 3：滚动画布，展示已有的资产 ---
        cdp.eval("window.scrollBy(0, 0);")
        for _ in range(3):
            cdp.eval("(() => { const c = document.querySelector('canvas'); if (c) c.dispatchEvent(new WheelEvent('wheel', {deltaY: -160, bubbles: true})); })()")
            time.sleep(0.35)
            grab(4)

        # --- 演示 4：切到资产库 ---
        cdp.eval("""
            (() => {
              const b = [...document.querySelectorAll('button')].find(x => x.textContent.includes('资产库'));
              if (b) b.click();
            })()
        """)
        time.sleep(3.0)
        grab(48, 0.07)   # ≈3.4s

        # --- 演示 5：切到图像工具 ---
        cdp.eval("""
            (() => {
              const b = [...document.querySelectorAll('button')].find(x => x.textContent.includes('图像工具'));
              if (b) b.click();
            })()
        """)
        time.sleep(3.0)
        grab(48, 0.07)

        # --- 演示 6：切到拆解生成 ---
        cdp.eval("""
            (() => {
              const b = [...document.querySelectorAll('button')].find(x => x.textContent.includes('拆解生成'));
              if (b) b.click();
            })()
        """)
        time.sleep(3.0)
        grab(48, 0.07)

        print(f"frames: {n} (~{n / FPS:.1f}s at {FPS}fps)")

    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        shutil.rmtree(profile, ignore_errors=True)

    # 编码成无声视频
    video = os.path.join(out_dir, "demo.mp4")
    subprocess.run([
        "ffmpeg", "-y", "-framerate", str(FPS),
        "-i", os.path.join(frames_dir, "%05d.png"),
        "-vf", f"scale={VIEWPORT_W}:{VIEWPORT_H},fps={FPS}",
        "-c:v", "libx264", "-preset", "medium", "-crf", "20",
        "-pix_fmt", "yuv420p", "-movflags", "+faststart",
        video,
    ], check=True, capture_output=True)
    print(f"video: {video} ({os.path.getsize(video) / 1024:.0f} KB)")


if __name__ == "__main__":
    main()
