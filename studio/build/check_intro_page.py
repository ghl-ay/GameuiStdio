#!/usr/bin/env python3
"""用无头 Chrome 截图检查介绍页的排版与交互。

为什么不只看一眼：单文件页面的问题都在细节——素材没内联、交互状态
没切换、移动端横向溢出。这里按桌面 / 移动两个视口截图，并模拟点击
拆解演示里的框，确认结果面板真的换图。

复用 record_demo.py 里的零依赖 CDP 客户端，不额外装 websocket 库。

用法：
  python studio/build/check_intro_page.py [页面路径] [输出目录]
"""

from __future__ import annotations

import base64
import importlib.util
import json
import os
import subprocess
import sys
import tempfile
import time
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))


def load_cdp():
    """从 record_demo.py 复用零依赖 CDP 客户端。"""
    spec = importlib.util.spec_from_file_location("rec", os.path.join(HERE, "record_demo.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)  # type: ignore[union-attr]
    return mod


def main() -> None:
    page = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "site", "index.html"))
    out = os.path.abspath(sys.argv[2] if len(sys.argv) > 2 else os.path.join(REPO, "output", "intro-preview"))
    os.makedirs(out, exist_ok=True)
    if not os.path.exists(page):
        raise SystemExit(f"页面不存在: {page}")

    rec = load_cdp()
    url = "file:///" + page.replace("\\", "/")
    port = rec.free_port()
    profile = tempfile.mkdtemp(prefix="guis-intro-")
    chrome = rec.find_chrome()
    proc = subprocess.Popen(
        [chrome, "--headless=new", f"--remote-debugging-port={port}",
         f"--user-data-dir={profile}", "--force-device-scale-factor=1",
         "--hide-scrollbars", "--no-first-run", "--no-default-browser-check",
         "--disable-gpu", "about:blank"],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )

    results: dict[str, object] = {}
    try:
        cdp = rec.CDP(port)
        cdp.call("Page.enable")
        cdp.call("Runtime.enable")

        def shot(name: str) -> None:
            r = cdp.call("Page.captureScreenshot", format="png",
                         captureBeyondViewport=True)
            data = r.get("result", {}).get("data")
            if data:
                with open(os.path.join(out, name), "wb") as fh:
                    fh.write(base64.b64decode(data))

        # ---- 桌面 ----
        cdp.call("Emulation.setDeviceMetricsOverride", width=1440, height=1000,
                 deviceScaleFactor=1, mobile=False)
        cdp.call("Page.navigate", url=url)
        time.sleep(2.4)
        cdp.eval("document.querySelectorAll('.reveal').forEach(e=>e.classList.add('in'))")
        time.sleep(0.5)

        results["data_images"] = cdp.eval(
            "Array.from(document.images).filter(i=>i.src.startsWith('data:')).length")
        results["broken_images"] = cdp.eval(
            "Array.from(document.images).filter(i=>!i.complete||i.naturalWidth===0).length")
        results["total_images"] = cdp.eval("document.images.length")
        results["spots"] = cdp.eval("document.querySelectorAll('.spot').length")
        results["default_title"] = cdp.eval("document.getElementById('rTitle').textContent")
        results["scroll_w"] = cdp.eval("document.documentElement.scrollWidth")
        results["inner_w"] = cdp.eval("window.innerWidth")
        results["page_h"] = cdp.eval("document.body.scrollHeight")
        shot("page-desktop.png")

        # ---- 交互：点第 8 个框（主按钮）----
        cdp.eval("document.querySelectorAll('.spot')[7].click()")
        time.sleep(0.7)
        results["clicked_title"] = cdp.eval("document.getElementById('rTitle').textContent")
        results["clicked_kind"] = cdp.eval("document.getElementById('rKind').textContent")
        results["clicked_img_is_data"] = cdp.eval(
            "document.getElementById('rImg').src.startsWith('data:')")
        results["active_spots"] = cdp.eval("document.querySelectorAll('.spot.on').length")

        # ---- 全部组件视图 ----
        cdp.eval("document.getElementById('decompose').scrollIntoView()")
        time.sleep(0.4)
        shot("page-decompose.png")
        cdp.eval("document.getElementById('btnAll').click()")
        time.sleep(0.6)
        results["all_grid_display"] = cdp.eval(
            "getComputedStyle(document.getElementById('allGrid')).display")
        results["all_grid_items"] = cdp.eval("document.querySelectorAll('#allGrid figure').length")
        results["all_grid_images_ok"] = cdp.eval(
            "Array.from(document.querySelectorAll('#allGrid img')).every(i=>i.naturalWidth>0)")
        shot("page-all-components.png")

        # ---- 明暗主题 ----
        cdp.eval("document.getElementById('btnSingle').click()")
        cdp.eval("document.getElementById('themeBtn').click()")
        time.sleep(0.7)
        results["theme_now"] = cdp.eval("document.documentElement.dataset.theme")
        shot("page-light.png")

        # ---- 移动端 ----
        cdp.call("Emulation.setDeviceMetricsOverride", width=390, height=844,
                 deviceScaleFactor=2, mobile=True)
        cdp.call("Page.navigate", url=url)
        time.sleep(2.0)
        cdp.eval("document.querySelectorAll('.reveal').forEach(e=>e.classList.add('in'))")
        time.sleep(0.4)
        results["mobile_scroll_w"] = cdp.eval("document.documentElement.scrollWidth")
        results["mobile_inner_w"] = cdp.eval("window.innerWidth")
        shot("page-mobile.png")

        print(json.dumps(results, ensure_ascii=False, indent=1))
        print("\n截图：")
        for name in ("page-desktop.png", "page-decompose.png", "page-all-components.png",
                     "page-light.png", "page-mobile.png"):
            p = os.path.join(out, name)
            if os.path.exists(p):
                print(f"  {p}  {os.path.getsize(p)//1024} KB")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=6)
        except Exception:
            proc.kill()


if __name__ == "__main__":
    main()
