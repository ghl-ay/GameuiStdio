#!/usr/bin/env python3
"""Run the MOSS-Image capability test suite and record a results manifest.

Each case is one generation. Results land in a JSON manifest that the HTML
report generator consumes, so re-running only the failed cases is cheap.
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
import time
from pathlib import Path

SUITE: list[dict] = [
    # ---- A. Text rendering: length and script gradient -------------------
    {
        "id": "A1",
        "group": "文字能力",
        "title": "2 字短标题",
        "expect": "两个汉字笔画完全正确，居中",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "101"],
        "prompt": '手机游戏主界面顶部标题写着"商店"两个大字，明亮卡通风格，暖色木质背景，下方是两排商品格子。',
    },
    {
        "id": "A2",
        "group": "文字能力",
        "title": "4 字按钮",
        "expect": "四个汉字正确，按钮质感完整",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "1:1", "--seed", "102"],
        "prompt": '一个居中的大型确认按钮，深蓝宝石底配金边，按钮上写着"立即开战"四个字，纯色深灰背景。',
    },
    {
        "id": "A3",
        "group": "文字能力",
        "title": "中英混排 + 数字",
        "expect": "LV.42 与中文同时正确，字号层级清晰",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "103"],
        "prompt": '奇幻游戏角色属性面板，上方写着"LV.42 龙裔战士"，下方三行分别是"力量 88"、"敏捷 64"、"智力 120"，深色皮革底纹。',
    },
    {
        "id": "A4",
        "group": "文字能力",
        "title": "8 字长标题",
        "expect": "较长中文串是否仍保持笔画正确",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "104"],
        "prompt": '游戏活动横幅，红色绸带背景配金色纹样，横幅中央写着"今日限时特惠礼包"八个字。',
    },
    {
        "id": "A5",
        "group": "文字能力",
        "title": "数字密集（价格）",
        "expect": "千分位逗号、斜杠、货币单位是否准确",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "1:1", "--seed", "105"],
        "prompt": '游戏商城商品卡片，深棕色卡片配金色描边，中央一把符文长剑，下方价格标签写着"1,250 / 2,000 金币"。',
    },
    {
        "id": "A6",
        "group": "文字能力",
        "title": "极限长文本（16 字）",
        "expect": "预期出现错字，用于标定能力上限",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "106"],
        "prompt": '游戏任务面板，羊皮纸质感背景，正文写着"前往北境冰原击败霜火龙并带回龙鳞五枚"。',
    },
    # ---- B. Layout complexity -------------------------------------------
    {
        "id": "B1",
        "group": "布局控制",
        "title": "3 区简单布局",
        "expect": "三段式分区严格对位",
        "mode": "moss-layout",
        "args": ["--allow-text", "--width", "1360", "--height", "768", "--seed", "201"],
        "prompt": "暗黑奇幻游戏设置界面，黑色磨砂玻璃配暗金描边",
        "layout": [
            {"type": "text", "text": "设置", "desc": "top centre title, gold serif", "bbox": [30, 380, 110, 620]},
            {"type": "obj", "desc": "left scrollable option list with six rows", "bbox": [150, 60, 800, 480]},
            {"type": "text", "text": "返回", "desc": "bottom right secondary button", "bbox": [850, 900, 940, 1150]},
        ],
    },
    {
        "id": "B2",
        "group": "布局控制",
        "title": "8 区中等布局",
        "expect": "八块区域全部落位，文字不与图形冲突",
        "mode": "moss-layout",
        "args": ["--allow-text", "--width", "1360", "--height", "768", "--seed", "202"],
        "prompt": "科幻机甲游戏装备改装界面，深灰金属面板配青色发光线条",
        "layout": [
            {"type": "text", "text": "机甲改装", "desc": "top left header", "bbox": [30, 50, 100, 300]},
            {"type": "obj", "desc": "centre mech silhouette with highlighted hardpoints", "bbox": [120, 400, 800, 720]},
            {"type": "obj", "desc": "left vertical slot list, four slots", "bbox": [120, 40, 700, 300]},
            {"type": "obj", "desc": "right vertical stat bars, five bars", "bbox": [120, 760, 700, 1000]},
            {"type": "text", "text": "装甲 上限", "desc": "small label under the stat bars", "bbox": [720, 760, 780, 950]},
            {"type": "text", "text": "确认改装", "desc": "primary action button bottom centre", "bbox": [860, 520, 950, 820]},
            {"type": "text", "text": "材料 12/20", "desc": "resource readout top right", "bbox": [40, 1050, 100, 1300]},
            {"type": "obj", "desc": "thin decorative divider line above the action button", "bbox": [840, 200, 850, 1160]},
        ],
    },
    {
        "id": "B3",
        "group": "布局控制",
        "title": "12 区复杂网格",
        "expect": "高密度框是否仍被逐一遵从",
        "mode": "moss-layout",
        "args": ["--allow-text", "--width", "1360", "--height", "768", "--seed", "203"],
        "prompt": "Q 版可爱风格技能树界面，薄荷绿与奶油白，圆润卡片",
        "layout": [
            {"type": "text", "text": "天赋树", "desc": "top centre title", "bbox": [20, 560, 90, 760]},
            *[
                {"type": "obj", "desc": f"talent node card number {i + 1}", "bbox": [140 + (i // 4) * 200, 80 + (i % 4) * 230, 300 + (i // 4) * 200, 280 + (i % 4) * 230]}
                for i in range(8)
            ],
            {"type": "text", "text": "技能点 3", "desc": "small badge bottom left", "bbox": [880, 60, 940, 250]},
            {"type": "text", "text": "重置", "desc": "small secondary button bottom right", "bbox": [880, 1120, 940, 1250]},
            {"type": "obj", "desc": "wide bottom summary bar", "bbox": [820, 400, 870, 1000]},
        ],
    },
    # ---- C. Style range --------------------------------------------------
    {
        "id": "C1",
        "group": "风格跨度",
        "title": "水墨国风",
        "expect": "水墨笔触与留白，中文标题准确",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "21:9", "--seed", "301"],
        "prompt": '中国水墨风格游戏通关界面，宣纸底纹，远山淡墨，中央竖排书法写着"天下无双"，落款印章点缀。',
    },
    {
        "id": "C2",
        "group": "风格跨度",
        "title": "赛博朋克",
        "expect": "霓虹色、扫描线、故障感，英文准确",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "302"],
        "prompt": 'Cyberpunk 2077 style game character stats screen, black and neon magenta-cyan, glitch scanlines, holo panels. Title reads "NETRUNNER" at the top, three stat rows read "INT 18", "REF 12", "BODY 9".',
    },
    {
        "id": "C3",
        "group": "风格跨度",
        "title": "像素风",
        "expect": "低分辨率像素块、有限调色板",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "303"],
        "prompt": '16-bit pixel art game shop menu, limited 32-color palette, crisp pixels, blocky borders. Header reads "SHOP" in chunky pixel capitals, two item rows below.',
    },
    {
        "id": "C4",
        "group": "风格跨度",
        "title": "蒸汽朋克",
        "expect": "黄铜齿轮、皮革、压力表",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "304"],
        "prompt": 'Steampunk airship control panel game UI, brass gears, riveted leather, pressure gauges, warm amber glow. One engraved brass plate reads "ENGINE ROOM", three dial labels read "STEAM", "OIL", "HEAT".',
    },
    {
        "id": "C5",
        "group": "风格跨度",
        "title": "日式动漫",
        "expect": "动画赛璐璐上色、角色立绘",
        "mode": "moss",
        "args": ["--allow-text", "--aspect", "16:9", "--seed", "305"],
        "prompt": 'Anime-style mobile gacha game character detail screen, cel-shaded, bright pastel UI, a cheerful adventurer girl portrait on the right. Title reads "冒险者档案", button reads "查看详情".',
    },
    {
        "id": "C6",
        "group": "风格跨度",
        "title": "写实照片级（非 UI）",
        "expect": "验证 raw prompt 下的写实能力",
        "mode": "moss",
        "args": ["--raw-prompt", "--aspect", "16:9", "--seed", "306"],
        "prompt": "Cinematic photograph of a weathered brass diving helmet resting on wet black basalt at dusk, sea spray, shallow depth of field, moody teal and amber rim light, 85mm lens.",
    },
    # ---- D. Components ---------------------------------------------------
    {
        "id": "D1",
        "group": "组件级",
        "title": "技能图标",
        "expect": "独立图标、轮廓清晰、便于抠图",
        "mode": "moss",
        "args": ["--raw-prompt", "--aspect", "1:1", "--seed", "401"],
        "prompt": "Single isolated game skill icon on a flat pure magenta background, centered with generous padding: a coiled emerald serpent biting a golden orb, thick clean silhouette, glossy 2D game art, no text, no frame.",
    },
    {
        "id": "D2",
        "group": "组件级",
        "title": "九宫格面板",
        "expect": "边框均匀、四角稳定、中心干净",
        "mode": "moss",
        "args": ["--raw-prompt", "--aspect", "1:1", "--seed", "402"],
        "prompt": "One square game UI panel designed for nine-slice scaling, isolated on a solid pure magenta background. Uniform border thickness, symmetrical ornate corners, completely blank uncluttered centre. Dark walnut wood with antique gold filigree. No text.",
    },
    {
        "id": "D3",
        "group": "组件级",
        "title": "物品卡框",
        "expect": "卡框结构完整、留出图标位",
        "mode": "moss",
        "args": ["--raw-prompt", "--aspect", "3:4", "--seed", "403"],
        "prompt": "Single isolated game item card frame on a flat pure magenta background, rounded rectangle, deep blue velvet inset with silver corner studs, empty icon area in the upper two thirds and a blank name plate at the bottom. No text, no contents.",
    },
    # ---- E. Text-free baseline -------------------------------------------
    {
        "id": "E1",
        "group": "无文字基线",
        "title": "同一构图的 text-free 版本",
        "expect": "所有文字位为空标签板，可直接进切图管线",
        "mode": "moss",
        "args": ["--aspect", "16:9", "--seed", "101"],
        "prompt": '手机游戏主界面顶部标题栏，明亮卡通风格，暖色木质背景，下方是两排商品格子，深色木质配金色描边。',
    },
    # ---- F. Edit ---------------------------------------------------------
    {
        "id": "F1",
        "group": "编辑能力",
        "title": "精确局部换色",
        "expect": "只改指定元素，其余布局与文字不变",
        "mode": "moss-edit",
        "fuel": "A2",
        "args": ["--seed", "501"],
        "prompt": "Change only the button's deep blue gemstone base to a deep crimson red. Keep the gold border, the four corner gems, the bevel, the shading and the exact text unchanged.",
    },
    {
        "id": "F2",
        "group": "编辑能力",
        "title": "添加元素",
        "expect": "新增元素且原布局保持",
        "mode": "moss-edit",
        "fuel": "A1",
        "args": ["--seed", "502"],
        "prompt": "Add a small golden crown badge icon to the top right corner of the layout. Keep every existing element, colour and all Chinese text exactly unchanged.",
    },
]


def run_case(case: dict, root: Path, host: str, out_dir: Path, timeout: float) -> dict:
    target = out_dir / f"{case['id']}.png"
    record = {
        "id": case["id"],
        "group": case["group"],
        "title": case["title"],
        "expect": case["expect"],
        "mode": case["mode"],
        "prompt": case["prompt"],
        "seed": None,
        "args": case["args"],
        "layout": case.get("layout"),
        "image": None,
        "ok": False,
        "error": None,
        "seconds": None,
    }
    command = [
        sys.executable,
        "-X",
        "utf8",
        str(root / "integrations" / "comfyui" / "comfyui_ui.py"),
        case["mode"],
        "--host",
        host,
        "--prompt",
        case["prompt"],
        "--output",
        str(target),
        "--force",
        "--timeout",
        str(timeout),
        *case["args"],
    ]
    if case.get("layout"):
        layout_path = out_dir / f"{case['id']}-layout.json"
        layout_path.write_text(json.dumps(case["layout"], ensure_ascii=False, indent=2), encoding="utf-8")
        command += ["--layout-file", str(layout_path)]
    if case.get("fuel"):
        source = out_dir / f"{case['fuel']}.png"
        if not source.is_file():
            record["error"] = f"source image {source.name} is missing"
            return record
        command += ["--image", str(source)]

    started = time.monotonic()
    completed = subprocess.run(command, capture_output=True, text=True, encoding="utf-8", timeout=timeout + 120)
    record["seconds"] = round(time.monotonic() - started, 1)
    if completed.returncode != 0:
        record["error"] = (completed.stderr or completed.stdout or "").strip()[:2000]
        return record
    try:
        payload = json.loads(completed.stdout)
    except json.JSONDecodeError:
        record["error"] = "adapter returned non-JSON output: " + completed.stdout[:500]
        return record
    if not payload.get("ok"):
        record["error"] = payload.get("error") or "generation failed"
        return record
    images = payload.get("images") or []
    if not images:
        record["error"] = "no images returned"
        return record
    record["ok"] = True
    record["image"] = str(Path(images[0]["path"]))
    record["seed"] = payload.get("seed")
    record["dimensions"] = images[0].get("dimensions")
    record["bytes"] = images[0].get("bytes")
    return record


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="http://127.0.0.1:8188")
    parser.add_argument("--out", default="output/moss-suite")
    parser.add_argument("--manifest", default="output/moss-suite/manifest.json")
    parser.add_argument("--only", action="append", help="Run only these case ids; repeatable")
    parser.add_argument("--timeout", type=float, default=900)
    args = parser.parse_args()

    root = Path(__file__).resolve().parents[1]
    out_dir = (root / args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    manifest_path = (root / args.manifest).resolve()
    manifest_path.parent.mkdir(parents=True, exist_ok=True)

    cases = [case for case in SUITE if not args.only or case["id"] in args.only]
    records: list[dict] = []
    for index, case in enumerate(cases, 1):
        print(f"[{index}/{len(cases)}] {case['id']} {case['title']} ...", flush=True)
        try:
            record = run_case(case, root, args.host, out_dir, args.timeout)
        except subprocess.TimeoutExpired:
            record = {
                "id": case["id"], "group": case["group"], "title": case["title"],
                "expect": case["expect"], "mode": case["mode"], "prompt": case["prompt"],
                "args": case["args"], "layout": case.get("layout"),
                "ok": False, "error": "timed out", "image": None,
            }
        except Exception as exc:  # keep the suite going
            record = {
                "id": case["id"], "group": case["group"], "title": case["title"],
                "expect": case["expect"], "mode": case["mode"], "prompt": case["prompt"],
                "args": case["args"], "layout": case.get("layout"),
                "ok": False, "error": str(exc), "image": None,
            }
        records.append(record)
        status = "ok" if record["ok"] else "FAIL " + str(record["error"])[:120]
        print(f"    {status} ({record.get('seconds')}s)", flush=True)
        manifest_path.write_text(
            json.dumps({"cases": records}, ensure_ascii=False, indent=2), encoding="utf-8"
        )
    failed = [item["id"] for item in records if not item["ok"]]
    print(f"done: {len(records) - len(failed)}/{len(records)} ok; failed={failed}")
    return 0 if not failed else 1


if __name__ == "__main__":
    raise SystemExit(main())
