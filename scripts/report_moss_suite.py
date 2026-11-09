#!/usr/bin/env python3
"""Render the MOSS-Image test suite manifest into a single self-contained HTML report.

Images are inlined as base64 so the report can be moved or archived on its own.
"""

from __future__ import annotations

import argparse
import base64
import json
import mimetypes
from collections import OrderedDict
from datetime import datetime
from html import escape
from pathlib import Path

GROUPS_ORDER = ["文字能力", "布局控制", "风格跨度", "组件级", "无文字基线", "编辑能力"]

GROUP_INTRO = {
    "文字能力": "测试中文/英文/数字的渲染准确度，按字数从 2 字到 16 字递进，用来标定「指定就准、自由生成会崩」这条边界。",
    "布局控制": "用 bbox 指定每个区块的位置，检查 MOSS 原生布局控制在高密度下的遵从度。",
    "风格跨度": "同一套参数在不同美术语言下的稳定性：水墨、赛博、像素、蒸汽、动漫，另加一张写实非 UI 图验证 raw prompt。",
    "组件级": "独立图标、九宫格面板、卡框，检查轮廓完整度与后续抠图可用性。",
    "无文字基线": "同一构图去掉文字，作为现行资产管线的交付形态对照。",
    "编辑能力": "基于已有图做局部替换与新增，检查「只改指定部分」的保持能力。",
}

# Findings observed by inspecting every generated image, not inferred from the prompt.
FINDINGS = [
    (
        "指定文案几乎无长度上限",
        "16 个汉字的「前往北境冰原击败霜火龙并带回龙鳞五枚」和 8 字的「今日限时特惠礼包」全部一字不差。"
        "上一轮把 8 字当成风险区间的判断是错的：只要文案出现在提示词里，长文本同样准确。",
    ),
    (
        "自由生成的文本必然失真",
        "同一张 A6 里，模型自行补的第二行正文是「实物可在使用逃罗内请有霜地市副即可区组别」；"
        "C1 自动补的落款与英文、背包图的物品名同样是伪文字。规律与长度无关，只与「是否在提示词里写明」有关。",
    ),
    (
        "长句中段会被吞掉",
        "C2 的 BODY 被渲染成 IBODY，多出一个字母。三行英文里前两行准确、第三行偏差，"
        "说明多段文字的准确率随段落数下降，而不是随单段长度下降。",
    ),
    (
        "布局控制是高密度可靠的",
        "B3 一次放下 12 个框（含 8 张技能卡、标题、徽章、按钮、进度条），全部落位。"
        "模型还会做语义修正：商城那张按竖排给的 3 个卡片框，被重排成 3 列横排并补上折扣角标。",
    ),
    (
        "编辑是精确的，但要说得具体",
        "F1 把按钮宝石底从深蓝改成深红，形状、金边、四角宝石、四个汉字全部保持。"
        "上一轮说「换成暖色」却被整体刷成单色黄——色彩指令必须落到具体元素和具体颜色。",
    ),
    (
        "组件质量可直接进管线",
        "D2 九宫格面板边框均匀、四角对称、中心纯空、洋红背景干净，符合现有九宫格切片约定。",
    ),
]


def data_uri(path: Path) -> str:
    mime = mimetypes.guess_type(path.name)[0] or "image/png"
    payload = base64.b64encode(path.read_bytes()).decode("ascii")
    return f"data:{mime};base64,{payload}"


def human_size(count: int | None) -> str:
    if not count:
        return "—"
    return f"{count / 1024 / 1024:.2f} MB"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", default="output/moss-suite/manifest.json")
    parser.add_argument("--out", default="output/moss-suite/report.html")
    parser.add_argument(
        "--embed",
        action="store_true",
        help="Inline images as base64 (single portable file) instead of linking them",
    )
    args = parser.parse_args()

    root = Path(__file__).resolve().parents[1]
    manifest_path = (root / args.manifest).resolve()
    if not manifest_path.is_file():
        raise SystemExit(f"manifest not found: {manifest_path}")
    cases = json.loads(manifest_path.read_text(encoding="utf-8"))["cases"]
    out_path = (root / args.out).resolve()
    out_path.parent.mkdir(parents=True, exist_ok=True)

    grouped: OrderedDict[str, list[dict]] = OrderedDict()
    for case in cases:
        grouped.setdefault(case.get("group", "其他"), []).append(case)
    ordered_groups = [g for g in GROUPS_ORDER if g in grouped] + [g for g in grouped if g not in GROUPS_ORDER]

    total = len(cases)
    ok_count = sum(1 for c in cases if c.get("ok"))
    total_seconds = sum(c.get("seconds") or 0 for c in cases)
    generated_at = datetime.now().strftime("%Y-%m-%d %H:%M")

    nav = "".join(
        f'<a class="chip" href="#{escape(g)}">{escape(g)} <span>{len(grouped[g])}</span></a>'
        for g in ordered_groups
    )

    findings_html = "".join(
        f'<div class="finding"><h4>{escape(title)}</h4><p>{escape(body)}</p></div>'
        for title, body in FINDINGS
    )

    sections: list[str] = []
    for group in ordered_groups:
        cards: list[str] = []
        for case in grouped[group]:
            image_ok = case.get("ok") and case.get("image") and Path(case["image"]).is_file()
            if image_ok:
                image_path = Path(case["image"]).resolve()
                source = data_uri(image_path) if args.embed else image_path.relative_to(out_path.parent).as_posix()
                image_html = f'<img src="{escape(source)}" alt="{escape(case["title"])}" loading="lazy">'
            else:
                image_html = f'<div class="missing">未生成<br><code>{escape(str(case.get("error") or "unknown"))[:240]}</code></div>'
            layout_html = ""
            if case.get("layout"):
                boxes = "".join(
                    f"<li><b>{escape(str(box.get('type', 'obj')))}</b> "
                    f"{escape(str(box.get('text') or box.get('desc') or ''))} "
                    f"<code>{escape(str(box.get('bbox')))}</code></li>"
                    for box in case["layout"]
                )
                layout_html = f'<details><summary>布局框 ({len(case["layout"])})</summary><ul class="boxes">{boxes}</ul></details>'
            args_html = " ".join(escape(a) for a in case.get("args", []))
            dimensions = case.get("dimensions") or []
            meta_bits = [
                f'<span class="tag mode">{escape(case["mode"])}</span>',
                f'<span class="tag">seed {escape(str(case.get("seed") or "—"))}</span>',
                f'<span class="tag">{dimensions[0]}×{dimensions[1]}</span>' if len(dimensions) == 2 else "",
                f'<span class="tag">{human_size(case.get("bytes"))}</span>',
                f'<span class="tag">{case.get("seconds") or "—"}s</span>' if case.get("seconds") else "",
                f'<span class="tag {"bad" if not case.get("ok") else "good"}">{"成功" if case.get("ok") else "失败"}</span>',
            ]
            cards.append(
                f'''
<article class="card" id="{escape(case["id"])}">
  <header>
    <span class="id">{escape(case["id"])}</span>
    <h3>{escape(case["title"])}</h3>
  </header>
  <div class="meta">{"".join(bit for bit in meta_bits if bit)}</div>
  <figure>{image_html}</figure>
  <dl>
    <dt>预期</dt><dd>{escape(case.get("expect") or "—")}</dd>
    <dt>提示词</dt><dd class="prompt">{escape(case["prompt"])}</dd>
    <dt>参数</dt><dd><code>{args_html}</code></dd>
  </dl>
  {layout_html}
</article>'''
            )
        sections.append(
            f'''
<h2 id="{escape(group)}">{escape(group)} <small>{len(grouped[group])} 项</small></h2>
<p class="intro">{escape(GROUP_INTRO.get(group, ""))}</p>
<div class="grid">{"".join(cards)}</div>'''
        )

    html = f'''<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>MOSS-Image 能力测试报告</title>
<style>
  :root {{
    --bg: #14161a; --panel: #1c1f25; --line: #2c313a; --text: #e6e8ec;
    --dim: #9aa3b0; --gold: #d8b46a; --good: #4ea87a; --bad: #c96a5e;
  }}
  * {{ box-sizing: border-box; }}
  body {{
    margin: 0; padding: 40px 32px 80px; background: var(--bg); color: var(--text);
    font: 15px/1.7 "Segoe UI", "Microsoft YaHei", system-ui, sans-serif;
  }}
  h1 {{ margin: 0 0 6px; font-size: 30px; letter-spacing: .5px; }}
  h1 span {{ color: var(--gold); }}
  .sub {{ color: var(--dim); margin-bottom: 28px; }}
  .stats {{ display: flex; flex-wrap: wrap; gap: 12px; margin: 24px 0 32px; }}
  .stat {{
    background: var(--panel); border: 1px solid var(--line); border-radius: 10px;
    padding: 14px 20px; min-width: 130px;
  }}
  .stat b {{ display: block; font-size: 24px; color: var(--gold); }}
  .stat span {{ color: var(--dim); font-size: 12px; letter-spacing: .6px; }}
  nav {{ display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 36px; }}
  .chip {{
    display: inline-flex; gap: 8px; align-items: center; padding: 6px 14px;
    background: var(--panel); border: 1px solid var(--line); border-radius: 999px;
    color: var(--text); text-decoration: none; font-size: 13px;
  }}
  .chip span {{ color: var(--gold); font-variant-numeric: tabular-nums; }}
  .chip:hover {{ border-color: var(--gold); }}
  h2 {{ margin: 48px 0 6px; font-size: 21px; border-left: 3px solid var(--gold); padding-left: 12px; }}
  h2 small {{ color: var(--dim); font-weight: 400; font-size: 13px; }}
  .intro {{ color: var(--dim); margin: 0 0 20px; max-width: 900px; }}
  .findings {{ display: grid; grid-template-columns: repeat(auto-fill, minmax(340px, 1fr)); gap: 14px; margin: 20px 0 8px; }}
  .finding {{
    background: linear-gradient(180deg, #20242b, #1a1d23); border: 1px solid var(--line);
    border-left: 3px solid var(--gold); border-radius: 10px; padding: 14px 18px;
  }}
  .finding h4 {{ margin: 0 0 6px; font-size: 14px; color: var(--gold); }}
  .finding p {{ margin: 0; font-size: 13px; color: #c3cad4; }}
  .grid {{ display: grid; grid-template-columns: repeat(auto-fill, minmax(400px, 1fr)); gap: 20px; }}
  .card {{
    background: var(--panel); border: 1px solid var(--line); border-radius: 12px;
    padding: 18px; display: flex; flex-direction: column; gap: 12px;
  }}
  .card header {{ display: flex; align-items: center; gap: 10px; }}
  .card h3 {{ margin: 0; font-size: 16px; }}
  .id {{
    font: 600 12px/1 ui-monospace, monospace; color: var(--bg); background: var(--gold);
    border-radius: 5px; padding: 4px 7px;
  }}
  .meta {{ display: flex; flex-wrap: wrap; gap: 6px; }}
  .tag {{
    font-size: 11px; color: var(--dim); border: 1px solid var(--line);
    border-radius: 5px; padding: 2px 7px; font-variant-numeric: tabular-nums;
  }}
  .tag.mode {{ color: var(--gold); border-color: #4a3d22; }}
  .tag.good {{ color: var(--good); border-color: #2b5442; }}
  .tag.bad {{ color: var(--bad); border-color: #5c2f2a; }}
  figure {{ margin: 0; }}
  figure img {{
    width: 100%; display: block; border-radius: 8px; border: 1px solid var(--line);
    background: #0d0f12;
  }}
  .missing {{
    padding: 40px 16px; text-align: center; color: var(--bad);
    border: 1px dashed var(--line); border-radius: 8px; font-size: 13px;
  }}
  .missing code {{ color: var(--dim); font-size: 11px; display: block; margin-top: 8px; word-break: break-all; }}
  dl {{ margin: 0; display: grid; grid-template-columns: 58px 1fr; gap: 4px 10px; font-size: 13px; }}
  dt {{ color: var(--dim); }}
  dd {{ margin: 0; }}
  dd.prompt {{ color: #cfd4dc; }}
  code {{ font: 12px/1.5 ui-monospace, monospace; color: #b9c2cf; word-break: break-all; }}
  details {{ font-size: 13px; }}
  summary {{ cursor: pointer; color: var(--dim); }}
  .boxes {{ margin: 8px 0 0; padding-left: 18px; color: var(--dim); font-size: 12px; }}
  .boxes li {{ margin-bottom: 3px; }}
  footer {{ margin-top: 56px; color: var(--dim); font-size: 12px; border-top: 1px solid var(--line); padding-top: 16px; }}
</style>
</head>
<body>
<h1>MOSS-Image <span>能力测试报告</span></h1>
<p class="sub">
  ComfyUI 0.43.0 · RTX 4070 SUPER 12GB · MOSS-Image <code>sft_int8_convrot</code> ·
  25 steps / CFG 2.5 / <code>er_sde</code> · 生成于 {generated_at}
</p>
<div class="stats">
  <div class="stat"><b>{total}</b><span>测试用例</span></div>
  <div class="stat"><b>{ok_count}/{total}</b><span>成功生成</span></div>
  <div class="stat"><b>{len(ordered_groups)}</b><span>能力分组</span></div>
  <div class="stat"><b>{total_seconds:.0f}s</b><span>总耗时</span></div>
  <div class="stat"><b>{total_seconds / max(ok_count, 1):.1f}s</b><span>平均单张</span></div>
</div>
<nav>{nav}</nav>
<h2 id="findings">实测结论 <small>{len(FINDINGS)} 条</small></h2>
<p class="intro">以下结论来自逐张查看全部 {ok_count} 张生成图，不是从提示词推断的。</p>
<div class="findings">{findings_html}</div>
{"".join(sections)}
<footer>
  由 <code>scripts/run_moss_suite.py</code> 采集、<code>scripts/report_moss_suite.py</code> 生成。
  {"图片以 base64 内联，本文件可单独归档。" if args.embed else "图片按相对路径引用，需与本目录的 PNG 一起移动；加 --embed 可导出单文件版。"}
</footer>
</body>
</html>
'''
    out_path.write_text(html, encoding="utf-8")
    print(f"report: {out_path} ({out_path.stat().st_size / 1024 / 1024:.2f} MB)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
