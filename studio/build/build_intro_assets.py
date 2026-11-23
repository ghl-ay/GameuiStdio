#!/usr/bin/env python3
"""从 output/ 的真实产出生成介绍页用的压缩素材。

介绍页是单文件静态页，图片全部内联成 base64，所以这里统一压到
WebP、控制单图体积，并把相对路径写进 site/assets/manifest.json。

用法：
  python studio/build/build_intro_assets.py
"""

from __future__ import annotations

import base64
import io
import json
import os
import sys

from PIL import Image

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(REPO, "output", "intro-assets")
SITE = os.path.join(REPO, "site")

# 手写清单：网页上每一张图的来源与角色。
# 全部取自本项目的真实产出；不使用第三方游戏截图。
IMAGES = [
    # 主视觉
    ("hero", os.path.join(REPO, "output", "moss-demo", "boss-hud.png"), 1400, "MOSS-Image 生成的 Boss HUD"),
    # 拆解演示：源图 + 拆出的组件（全部由本项目生成，可公开发布）
    ("source-page", os.path.join(REPO, "output", "intro-assets", "_source-page.png"), 720, "拆解源图"),
    ("c-title-banner", os.path.join(OUT, "title-banner.png"), 900, "标题横幅"),
    ("c-name-card", os.path.join(OUT, "name-card.png"), 820, "信息卡片"),
    ("c-avatar", os.path.join(OUT, "avatar.png"), 300, "圆形徽章"),
    ("c-bubble", os.path.join(OUT, "bubble.png"), 760, "对话气泡"),
    ("c-mascot", os.path.join(OUT, "mascot.png"), 420, "角色立绘"),
    ("c-nav-scroll", os.path.join(OUT, "nav-scroll.png"), 220, "图鉴图标"),
    ("c-nav-realm", os.path.join(OUT, "nav-realm.png"), 220, "境界图标"),
    ("c-cta-button", os.path.join(OUT, "cta-button.png"), 640, "主按钮"),
    # 界面截图
    ("ui-create", os.path.join(REPO, "output", "promo", "web", "studio-create.png"), 1200, "创作台"),
    ("ui-assets", os.path.join(REPO, "output", "promo", "web", "studio-assets.png"), 1200, "资产库"),
    ("ui-decompose", os.path.join(REPO, "output", "promo", "web", "studio-decompose.png"), 1200, "拆解生成"),
    ("ui-tools", os.path.join(REPO, "output", "promo", "web", "studio-tools.png"), 1200, "图像工具"),
    ("host-overview", os.path.join(REPO, "output", "promo", "raw", "nav-overview.png"), 1200, "启动器概览"),
    ("host-mcp", os.path.join(REPO, "output", "promo", "raw", "nav-mcp.png"), 1200, "MCP 服务"),
    # 真实产出的整屏页面
    ("page-cute", os.path.join(
        os.path.expanduser("~"),
        ".game-ui-studio", "workbench", "projects", "prj_502ae00466b5", "assets",
        "20261108-214343_page_6701_ab2b31.png",
    ), 620, "绷绷训练营主界面"),
    ("page-mech", os.path.join(REPO, "output", "moss-suite", "B2.png"), 900, "机甲改装（MOSS）"),
    ("page-shop", os.path.join(REPO, "output", "moss-suite", "F2.png"), 900, "商店（MOSS）"),
    ("page-calligraphy", os.path.join(REPO, "output", "moss-suite", "C1.png"), 820, "书法标题（MOSS）"),
    ("page-inventory", os.path.join(REPO, "output", "moss-demo", "cn-inventory.png"), 820, "背包（MOSS）"),
    ("page-shop2", os.path.join(REPO, "output", "moss-demo", "shop.png"), 820, "每日特惠（MOSS）"),
    ("btn-battle", os.path.join(REPO, "output", "moss-suite", "A2.png"), 560, "按钮（MOSS）"),
]


def encode(path: str, max_w: int, quality: int = 74) -> tuple[bytes, tuple[int, int]]:
    with Image.open(path) as src:
        im = src.convert("RGBA" if src.mode in ("RGBA", "LA", "P") else "RGB")
    if im.size[0] > max_w:
        im = im.resize((max_w, round(im.size[1] * max_w / im.size[0])), Image.LANCZOS)
    buf = io.BytesIO()
    im.save(buf, "WEBP", quality=quality, method=6)
    return buf.getvalue(), im.size


def main() -> None:
    os.makedirs(os.path.join(SITE, "assets"), exist_ok=True)

    # 拆解源图：用项目自己生成的整屏页，而不是第三方截图
    src_page = os.path.join(
        os.path.expanduser("~"),
        ".game-ui-studio", "workbench", "projects", "prj_502ae00466b5", "assets",
        "20261108-214343_page_6701_ab2b31.png",
    )
    os.makedirs(OUT, exist_ok=True)
    if os.path.exists(src_page):
        with Image.open(src_page) as im:
            im.convert("RGB").save(os.path.join(OUT, "_source-page.png"))
    else:
        print(f"[warn] 缺少自有源图，拆解演示将无法生成: {src_page}", file=sys.stderr)

    manifest = {}
    total = 0
    for key, path, width, note in IMAGES:
        if not os.path.exists(path):
            print(f"[skip] {key}: {path}", file=sys.stderr)
            continue
        data, size = encode(path, width)
        manifest[key] = {
            "note": note,
            "width": size[0],
            "height": size[1],
            "bytes": len(data),
            "data": "data:image/webp;base64," + base64.b64encode(data).decode(),
        }
        total += len(data)
        print(f"{key:16s} {size[0]:>4}x{size[1]:<4} {len(data)/1024:7.1f} KB  {note}")

    out_json = os.path.join(SITE, "assets", "manifest.json")
    with open(out_json, "w", encoding="utf-8") as fh:
        json.dump(manifest, fh, ensure_ascii=False)
    print(f"\n{len(manifest)} 张，原始合计 {total/1024:.0f} KB，base64 后约 {total*1.37/1024:.0f} KB")
    print(f"manifest: {out_json}")

    build_page(manifest)


def build_page(manifest: dict) -> None:
    """把素材内联进模板，产出自包含的 site/index.html。"""
    tpl_path = os.path.join(SITE, "template.html")
    if not os.path.exists(tpl_path):
        print(f"[warn] 缺少模板: {tpl_path}", file=sys.stderr)
        return
    tpl = open(tpl_path, encoding="utf-8").read()
    payload = {k: {"data": v["data"]} for k, v in manifest.items()}
    html = tpl.replace("/*__ASSETS__*/{}", json.dumps(payload, ensure_ascii=False))
    out_html = os.path.join(SITE, "index.html")
    with open(out_html, "w", encoding="utf-8") as fh:
        fh.write(html)
    print(f"页面: {out_html}  {os.path.getsize(out_html)/1024:.0f} KB")


if __name__ == "__main__":
    main()
