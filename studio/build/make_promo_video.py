#!/usr/bin/env python3
"""生成 Game UI Studio 宣传短片。

设计取舍：
  - 不用 ffmpeg 的 slide 滤镜拼静态图（转场生硬、文字排版做不了），
    而是用 Pillow 逐帧绘制，直接 pipe 给 ffmpeg 编码。
  - 1080p / 30fps，画面里所有动效（淡入、位移、扫描光）都在像素层做，
    不依赖 ffmpeg 的 xfade，方便精确对时。
  - 每个镜头自带淡入淡出，镜头之间自然有黑场过渡，不用额外拼接。

用法：
  python studio/build/make_promo_video.py [输出路径]
"""

from __future__ import annotations

import glob
import json
import math
import os
import subprocess
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

# ---------- 画布与品牌色 ----------
W, H = 1920, 1080
FPS = 30
BG_TOP = (10, 14, 22)
BG_BOTTOM = (18, 26, 38)
GREEN = (23, 74, 53)
GOLD = (215, 179, 107)
INK = (245, 247, 250)
MUTED = (150, 163, 180)
ACCENT = (88, 132, 255)

FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"
FONT_REG = r"C:\Windows\Fonts\msyh.ttc"
FONT_SERIF = r"C:\Windows\Fonts\georgiab.ttf"
FONT_MONO = r"C:\Windows\Fonts\consolab.ttf"


def font(path: str, size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(path, size)


def ease_out(t: float) -> float:
    """cubic ease-out，让位移有"减速停稳"的手感。"""
    return 1 - (1 - min(max(t, 0.0), 1.0)) ** 3


def ease_in_out(t: float) -> float:
    t = min(max(t, 0.0), 1.0)
    return t * t * (3 - 2 * t)


def gradient_bg() -> Image.Image:
    """竖向渐变底图。一次性生成，后续每帧 copy。"""
    base = Image.new("RGB", (W, H))
    draw = ImageDraw.Draw(base)
    for y in range(H):
        k = y / (H - 1)
        color = tuple(int(BG_TOP[i] + (BG_BOTTOM[i] - BG_TOP[i]) * k) for i in range(3))
        draw.line([(0, y), (W, y)], fill=color)
    return base


BACKGROUND = gradient_bg()


def add_vignette(img: Image.Image, strength: int = 90) -> Image.Image:
    """四周压暗，让视线集中到中间。用低分辨率遮罩放大，够快也够平滑。"""
    small = Image.new("L", (64, 36), 0)
    d = ImageDraw.Draw(small)
    d.ellipse([-8, -6, 72, 42], fill=255)
    mask = small.resize((W, H), Image.BICUBIC).filter(ImageFilter.GaussianBlur(60))
    dark = Image.new("RGB", (W, H), (0, 0, 0))
    return Image.composite(img, Image.blend(img, dark, strength / 255), mask)


def draw_text(
    draw: ImageDraw.ImageDraw,
    xy: tuple[int, int],
    text: str,
    fnt: ImageFont.FreeTypeFont,
    fill: tuple[int, int, int],
    anchor: str = "la",
    alpha: float = 1.0,
) -> None:
    """带透明度的文字绘制。Pillow 的 fill 支持 RGBA，但在 RGB 图上会忽略 alpha，
    所以手动按 alpha 混合颜色。"""
    color = tuple(int(c * alpha + bg * (1 - alpha)) for c, bg in zip(fill, BG_BOTTOM))
    draw.text(xy, text, font=fnt, fill=color, anchor=anchor)


def rounded_panel(size: tuple[int, int], radius: int, fill: tuple[int, int, int], border=None) -> Image.Image:
    panel = Image.new("RGBA", size, (0, 0, 0, 0))
    d = ImageDraw.Draw(panel)
    d.rounded_rectangle([0, 0, size[0] - 1, size[1] - 1], radius=radius, fill=fill,
                        outline=border, width=2 if border else 0)
    return panel


def paste_with_alpha(base: Image.Image, overlay: Image.Image, xy: tuple[int, int], alpha: float = 1.0) -> None:
    if alpha <= 0.001:
        return
    if alpha < 0.999:
        overlay = overlay.copy()
        r, g, b, a = overlay.split()
        a = a.point(lambda v: int(v * alpha))
        overlay = Image.merge("RGBA", (r, g, b, a))
    base.paste(overlay, xy, overlay)


def fit_image(path: str, box: tuple[int, int], radius: int = 14) -> Image.Image:
    """把素材缩放并裁进指定尺寸，圆角裁切。"""
    im = Image.open(path).convert("RGBA")
    target_w, target_h = box
    scale = max(target_w / im.width, target_h / im.height)
    im = im.resize((max(1, int(im.width * scale)), max(1, int(im.height * scale))), Image.LANCZOS)
    left = (im.width - target_w) // 2
    top = (im.height - target_h) // 2
    im = im.crop((left, top, left + target_w, top + target_h))
    mask = Image.new("L", (target_w, target_h), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, target_w - 1, target_h - 1], radius=radius, fill=255)
    im.putalpha(mask)
    return im


def screenshot(path: str, box: tuple[int, int], radius: int = 16) -> Image.Image:
    """截图按原始比例完整放入 box，不裁切、不留黑边。

    两类素材比例差别很大（系统窗口截图 2.47:1，Web 创作台 1.60:1），
    用固定尺寸要么裁掉内容、要么留出大片黑边。这里让结果尺寸跟随图片
    自身比例，只用 box 做上限约束。
    """
    im = Image.open(path).convert("RGBA")
    max_w, max_h = box
    scale = min(max_w / im.width, max_h / im.height)
    w = max(1, int(im.width * scale))
    h = max(1, int(im.height * scale))
    im = im.resize((w, h), Image.LANCZOS)

    mask = Image.new("L", (w, h), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, w - 1, h - 1], radius=radius, fill=255)
    im.putalpha(mask)

    border = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    ImageDraw.Draw(border).rounded_rectangle(
        [0, 0, w - 1, h - 1], radius=radius, outline=(70, 84, 104, 255), width=2)
    return Image.alpha_composite(im, border)


# ---------- 镜头 ----------

class Scene:
    duration: float = 3.0

    def render(self, t: float) -> Image.Image:
        """t 是镜头内的秒数。"""
        raise NotImplementedError


class TitleScene(Scene):
    """开场：品牌名 + 一句话定位。"""

    def __init__(self, duration: float = 3.4) -> None:
        self.duration = duration

    def render(self, t: float) -> Image.Image:
        frame = BACKGROUND.copy()
        d = ImageDraw.Draw(frame)

        # 图标：绿色圆盘 + 金色 G，从中心放大淡入
        appear = ease_out(t / 0.9)
        size = int(140 * (0.86 + 0.14 * appear))
        icon = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        di = ImageDraw.Draw(icon)
        di.ellipse([0, 0, size - 1, size - 1], fill=GREEN + (255,))
        gf = font(FONT_SERIF, int(size * 0.62))
        di.text((size / 2, size / 2), "G", font=gf, fill=GOLD + (255,), anchor="mm")
        # 图标中心放在 y=250，标题基线在 y=430，两者留足间距不重叠
        paste_with_alpha(frame, icon, ((W - size) // 2, 250 - size // 2), appear)

        # 标题
        title_a = ease_out((t - 0.45) / 0.8)
        if title_a > 0:
            draw_text(d, (W // 2, 430 + int(26 * (1 - title_a))), "Game UI Studio",
                      font(FONT_SERIF, 100), INK, anchor="mm", alpha=title_a)

        # 副标题
        sub_a = ease_out((t - 0.85) / 0.8)
        if sub_a > 0:
            draw_text(d, (W // 2, 528), "AI 驱动的游戏 UI 资产生产线",
                      font(FONT_BOLD, 40), GOLD, anchor="mm", alpha=sub_a)

        # 底部细线 + 技术栈
        line_a = ease_out((t - 1.3) / 0.9)
        if line_a > 0:
            half = int(320 * line_a)
            d.line([(W // 2 - half, 616), (W // 2 + half, 616)], fill=(60, 74, 92), width=2)
            draw_text(d, (W // 2, 664), "ComfyUI · FLUX 3 · Qwen-Image 2.1 · MCP",
                      font(FONT_MONO, 26), MUTED, anchor="mm", alpha=line_a)

        return add_vignette(frame)


class FeatureScene(Scene):
    """功能镜头：左侧文案 + 右侧截图，截图缓慢上浮。

    排版要点：文案区固定占左侧 840px，截图从 x=940 起，两者不重叠。
    标题按可用宽度自动缩字号，避免长句压到截图上。
    """

    TEXT_LEFT = 120
    SHOT_LEFT = 940
    SHOT_TOP = 250
    SHOT_W = 830
    SHOT_H = 580
    TEXT_RIGHT_LIMIT = 880  # 文字最大右边界

    def __init__(self, kicker: str, title: str, bullets: list[str], shot: str | None,
                 duration: float = 4.2, reverse: bool = False) -> None:
        self.kicker = kicker
        self.title = title
        self.bullets = bullets
        self.shot = shot
        self.duration = duration
        self.reverse = reverse

    def _fit_font(self, text: str, start: int, min_size: int = 40) -> ImageFont.FreeTypeFont:
        """按可用宽度收敛字号，保证标题不越过截图区。"""
        available = self.TEXT_RIGHT_LIMIT - self.TEXT_LEFT
        size = start
        while size > min_size:
            f = font(FONT_BOLD, size)
            if f.getlength(text) <= available:
                return f
            size -= 2
        return font(FONT_BOLD, min_size)

    def render(self, t: float) -> Image.Image:
        frame = BACKGROUND.copy()
        d = ImageDraw.Draw(frame)

        text_x = self.TEXT_LEFT
        shot_x = self.SHOT_LEFT

        a = ease_out(t / 0.55)
        draw_text(d, (text_x, 268 + int(20 * (1 - a))), self.kicker,
                  font(FONT_MONO, 24), GOLD, alpha=a)

        ta = ease_out((t - 0.15) / 0.6)
        title_font = self._fit_font(self.title, 58)
        draw_text(d, (text_x, 316 + int(30 * (1 - ta))), self.title,
                  title_font, INK, alpha=ta)

        for i, bullet in enumerate(self.bullets):
            ba = ease_out((t - 0.45 - i * 0.16) / 0.6)
            if ba <= 0:
                continue
            y = 470 + i * 60 + int(16 * (1 - ba))
            d.ellipse([text_x, y + 13, text_x + 9, y + 22], fill=GOLD)
            draw_text(d, (text_x + 28, y), bullet, font(FONT_REG, 28), (214, 222, 232), alpha=ba)

        if self.shot and os.path.exists(self.shot):
            img = screenshot(self.shot, (self.SHOT_W, self.SHOT_H))
            sa = ease_out((t - 0.25) / 0.85)
            if sa > 0:
                offset = int(44 * (1 - sa))
                drift = int(12 * ease_in_out(t / self.duration))
                # 宽扁的截图按顶部对齐、竖向居中的截图居中摆放，避免忽高忽低
                y = self.SHOT_TOP + (self.SHOT_H - img.height) // 2 + offset + drift
                shadow = Image.new("RGBA", img.size, (0, 0, 0, 0))
                ImageDraw.Draw(shadow).rounded_rectangle(
                    [0, 0, img.width - 1, img.height - 1], radius=16, fill=(0, 0, 0, 160))
                shadow = shadow.filter(ImageFilter.GaussianBlur(20))
                paste_with_alpha(frame, shadow, (shot_x + 10, y + 14), sa * 0.85)
                paste_with_alpha(frame, img, (shot_x, y), sa)

        return add_vignette(frame)


class GalleryScene(Scene):
    """作品墙：真实生成结果滚动展示。"""

    def __init__(self, images: list[str], duration: float = 5.0) -> None:
        self.images = images
        self.duration = duration

    def render(self, t: float) -> Image.Image:
        frame = BACKGROUND.copy()
        d = ImageDraw.Draw(frame)

        a = ease_out(t / 0.5)
        draw_text(d, (140, 110 + int(18 * (1 - a))), "REAL OUTPUT",
                  font(FONT_MONO, 24), GOLD, alpha=a)
        draw_text(d, (140, 155), "真实生成结果",
                  font(FONT_BOLD, 56), INK,
                  alpha=ease_out((t - 0.1) / 0.6))

        cell_w, cell_h = 232, 340
        cols, rows = 7, 2
        start_x = 140
        start_y = 280
        gap = 18

        # 两行反向缓慢平移，视觉上像在浏览作品集
        shift = int(40 * ease_in_out(t / self.duration))

        for idx in range(cols * rows):
            row = idx // cols
            col = idx % cols
            src = self.images[(idx * 2 + row * 5) % len(self.images)]
            try:
                img = fit_image(src, (cell_w, cell_h), radius=10)
            except Exception:
                continue
            delay = 0.18 + (col * 0.06) + (row * 0.10)
            ca = ease_out((t - delay) / 0.5)
            if ca <= 0:
                continue
            x = start_x + col * (cell_w + gap) + (shift if row == 1 else -shift)
            y = start_y + row * (cell_h + gap) + int(26 * (1 - ca))
            if x < -cell_w or x > W:
                continue
            paste_with_alpha(frame, img, (x, y), ca * 0.97)

        return add_vignette(frame, 110)


class StatsScene(Scene):
    """能力概览：大数字。"""

    def __init__(self, duration: float = 4.0) -> None:
        self.duration = duration
        self.stats = [
            ("8", "种生成模式"),
            ("7", "种图像工具"),
            ("22", "个 MCP 工具"),
            ("2", "套明暗主题"),
        ]

    def render(self, t: float) -> Image.Image:
        frame = BACKGROUND.copy()
        d = ImageDraw.Draw(frame)

        a = ease_out(t / 0.5)
        draw_text(d, (W // 2, 200), "能力一览", font(FONT_BOLD, 52), INK, anchor="mm",
                  alpha=ease_out((t - 0.1) / 0.6))

        col_w = 380
        total = len(self.stats) * col_w
        start = (W - total) // 2

        for i, (num, label) in enumerate(self.stats):
            x = start + i * col_w + col_w // 2
            ca = ease_out((t - 0.3 - i * 0.12) / 0.6)
            if ca <= 0:
                continue
            y_off = int(34 * (1 - ca))
            draw_text(d, (x, 470 + y_off), num, font(FONT_SERIF, 118), GOLD, anchor="mm", alpha=ca)
            draw_text(d, (x, 580 + y_off), label, font(FONT_REG, 30), MUTED, anchor="mm", alpha=ca)

        return add_vignette(frame)


class OutroScene(Scene):
    def __init__(self, duration: float = 3.2) -> None:
        self.duration = duration
    def render(self, t: float) -> Image.Image:
        frame = BACKGROUND.copy()
        d = ImageDraw.Draw(frame)

        size = 120
        icon = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        di = ImageDraw.Draw(icon)
        di.ellipse([0, 0, size - 1, size - 1], fill=GREEN + (255,))
        di.text((size / 2, size / 2), "G", font=font(FONT_SERIF, 74), fill=GOLD + (255,), anchor="mm")
        ia = ease_out(t / 0.6)
        paste_with_alpha(frame, icon, ((W - size) // 2, 380), ia)

        draw_text(d, (W // 2, 570), "Game UI Studio", font(FONT_SERIF, 72), INK,
                  anchor="mm", alpha=ease_out((t - 0.25) / 0.7))
        draw_text(d, (W // 2, 650), "从一张参考图，到一套可用的游戏 UI 资产",
                  font(FONT_REG, 30), MUTED, anchor="mm",
                  alpha=ease_out((t - 0.5) / 0.7))
        draw_text(d, (W // 2, 760), "github.com/game-ui-studio", font(FONT_MONO, 24), GOLD,
                  anchor="mm", alpha=ease_out((t - 0.8) / 0.7))

        return add_vignette(frame)


class DemoScene(Scene):
    """实机演示：播放录好的操作视频，带标题条与进度指示。

    画面按"设备演示"的方式包装——视频居中放在圆角框里，
    下方一条进度线跟着播放走，右上角打 REC 标记，强化"这是真实操作"。
    """

    def __init__(self, video_path: str, label: str, duration: float | None = None) -> None:
        self.video_path = video_path
        self.label = label
        self._frames: list[Image.Image] = []
        self._loaded = False
        self.duration = duration or 6.0

    def _load(self) -> None:
        """把演示视频解码成 PIL 帧序列。只解一次，之后按下标取。"""
        if self._loaded:
            return
        self._loaded = True
        if not os.path.exists(self.video_path):
            return
        res = subprocess.run(
            ["ffprobe", "-v", "error", "-show_entries", "stream=width,height,r_frame_rate",
             "-show_entries", "format=duration", "-of", "json", self.video_path],
            capture_output=True, text=True,
        )
        try:
            meta = json.loads(res.stdout)
            dur = float(meta["format"]["duration"])
        except Exception:
            dur = self.duration
        if not self.duration or self.duration <= 6.0:
            self.duration = dur

        # 按目标帧率抽帧，避免演示视频帧率与成片不一致导致抖动
        w, h = 1280, 800
        tmp = self.video_path + f".scaled.mp4"
        subprocess.run(
            ["ffmpeg", "-y", "-i", self.video_path,
             "-vf", f"scale={w}:{h}:force_original_aspect_ratio=decrease,"
                    f"pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:color=0x0d1116,fps={FPS}",
             "-c:v", "libx264", "-crf", "20", "-preset", "veryfast", tmp],
            capture_output=True, check=False,
        )
        src = tmp if os.path.exists(tmp) else self.video_path
        proc = subprocess.Popen(
            ["ffmpeg", "-v", "error", "-i", src, "-f", "image2pipe", "-vcodec", "png", "-"],
            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
        )
        raw = proc.stdout.read() if proc.stdout else b""
        proc.wait()
        try:
            os.remove(tmp)
        except OSError:
            pass

        # 按 PNG 签名切分管道输出
        sig = b"\x89PNG\r\n\x1a\n"
        start = 0
        while True:
            idx = raw.find(sig, start)
            if idx < 0:
                break
            nxt = raw.find(sig, idx + 1)
            chunk = raw[idx:] if nxt < 0 else raw[idx:nxt]
            try:
                from io import BytesIO
                self._frames.append(Image.open(BytesIO(chunk)).convert("RGBA"))
            except Exception:
                pass
            if nxt < 0:
                break
            start = nxt

    def render(self, t: float) -> Image.Image:
        self._load()
        frame = BACKGROUND.copy()
        d = ImageDraw.Draw(frame)

        # 标题条
        a = ease_out(t / 0.5)
        draw_text(d, (140, 92), "LIVE DEMO", font(FONT_MONO, 22), GOLD, alpha=a)
        draw_text(d, (140, 128), self.label, font(FONT_BOLD, 40), INK, alpha=a)

        # 右上角 REC 指示，缓慢闪烁
        blink = 0.55 + 0.45 * abs(math.sin(t * 2.2))
        if t < self.duration - 0.6:
            cx, cy = W - 190, 105
            d.ellipse([cx - 7, cy - 7, cx + 7, cy + 7],
                      fill=tuple(int(c * blink) for c in (232, 84, 92)))
            draw_text(d, (cx + 16, cy), "REC", font(FONT_MONO, 20), (232, 84, 92), anchor="lm", alpha=blink)

        # 演示画面：圆角框 + 阴影
        if self._frames:
            progress = min(1.0, max(0.0, t / max(self.duration, 0.01)))
            idx = min(len(self._frames) - 1, int(progress * len(self._frames)))
            img = self._frames[idx]

            box_w, box_h = 1320, 700
            scale = min(box_w / img.width, box_h / img.height)
            shown = img.resize((int(img.width * scale), int(img.height * scale)), Image.LANCZOS)

            mask = Image.new("L", shown.size, 0)
            ImageDraw.Draw(mask).rounded_rectangle(
                [0, 0, shown.width - 1, shown.height - 1], radius=14, fill=255)
            shown.putalpha(mask)

            px = (W - shown.width) // 2
            py = 210 + (box_h - shown.height) // 2

            shadow = Image.new("RGBA", shown.size, (0, 0, 0, 0))
            ImageDraw.Draw(shadow).rounded_rectangle(
                [0, 0, shown.width - 1, shown.height - 1], radius=14, fill=(0, 0, 0, 170))
            shadow = shadow.filter(ImageFilter.GaussianBlur(22))
            paste_with_alpha(frame, shadow, (px + 8, py + 14), 0.8)

            paste_with_alpha(frame, shown, (px, py), a)

            border = Image.new("RGBA", shown.size, (0, 0, 0, 0))
            ImageDraw.Draw(border).rounded_rectangle(
                [0, 0, shown.width - 1, shown.height - 1], radius=14,
                outline=(72, 86, 106, 255), width=2)
            paste_with_alpha(frame, border, (px, py), a)

            # 进度条
            bar_y = py + shown.height + 26
            bar_w = shown.width
            d.rounded_rectangle([px, bar_y, px + bar_w, bar_y + 4], radius=2, fill=(44, 54, 68))
            d.rounded_rectangle([px, bar_y, px + int(bar_w * progress), bar_y + 4],
                                radius=2, fill=GOLD)

        return add_vignette(frame)




def render_scene(scene: Scene, frames: int, fade: float = 0.22) -> list[np.ndarray]:
    """渲染单个镜头的所有帧。

    fade 是首尾淡入淡出时长。太短会跳帧，太长会出现明显的"黑屏等待"——
    之前 0.45s 在 30fps 下等于 13 帧纯黑，剪辑上看就是卡住了。
    """
    out: list[np.ndarray] = []
    total = frames
    fade_frames = max(1, int(FPS * fade))
    for i in range(total):
        t = i / FPS
        img = scene.render(t)
        env = 1.0
        if fade > 0:
            in_a = min(1.0, (i + 1) / fade_frames)
            out_a = min(1.0, (total - i) / fade_frames)
            env = ease_in_out(min(in_a, out_a))
        if env < 0.999:
            img = Image.blend(Image.new("RGB", (W, H), (0, 0, 0)), img, env)
        out.append(np.asarray(img.convert("RGB"), dtype=np.uint8))
    return out


def probe_duration(path: str) -> float:
    """读音频时长（秒）。旁白要按实际长度对齐镜头。"""
    res = subprocess.run(
        ["ffprobe", "-v", "error", "-show_entries", "format=duration",
         "-of", "csv=p=0", path],
        capture_output=True, text=True,
    )
    try:
        return float(res.stdout.strip())
    except ValueError:
        return 0.0


def main() -> None:
    repo = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    out_path = sys.argv[1] if len(sys.argv) > 1 else os.path.join(repo, "output", "promo", "game-ui-studio-promo.mp4")
    os.makedirs(os.path.dirname(out_path), exist_ok=True)

    promo = os.path.join(repo, "output", "promo")
    raw = os.path.join(promo, "raw")
    web = os.path.join(promo, "web")
    vo_dir = os.path.join(promo, "vo")

    # 真实生成结果：优先取竖版海报类素材
    asset_dir = r"C:\Users\20633\.game-ui-studio\workbench\projects\prj_502ae00466b5\assets"
    gallery = sorted(glob.glob(os.path.join(asset_dir, "*.png")))
    gallery = [p for p in gallery if "cutout" not in os.path.basename(p)]
    if len(gallery) < 14:
        gallery = sorted(glob.glob(os.path.join(repo, "output", "**", "*.png"), recursive=True))[:40]

    # 旁白。每个镜头至少留 0.9s 余量，避免语速一快就截断。
    narration = [
        ("01", "把一张参考图，变成一整套可以上线的游戏资产。"),
        ("02", "Game UI Studio，是跑在你自己机器上的 AI 生产线。"),
        ("03", "它接管你已有的 ComfyUI，自动发现模型，一键探测后端状态。"),
        ("04", "创作台里，十种生成模式按任务类型排布，串行队列让十二 G 显存也能稳稳跑。"),
        ("05", "看一遍完整流程：选模式，写提示词，提交，然后等队列出图。"),
        ("06", "抠图、放大、风格重绘、局部重绘、生成式扩图，全部在本地完成。"),
        ("07", "拆解生成，把一张游戏截图拆成透明底的独立组件。"),
        ("08", "二十二个 MCP 工具，让 AI Agent 直接调用这条生产线。"),
        ("09", "从一张图，到一套资产。"),
    ]

    def vo_len(key: str) -> float:
        p = os.path.join(vo_dir, f"{key}.mp3")
        return probe_duration(p) if os.path.exists(p) else 0.0

    def scene_time(key: str, minimum: float = 2.6) -> float:
        """镜头时长 = 旁白时长 + 呼吸余量。"""
        return max(minimum, vo_len(key) + 0.95)

    demo_video = os.path.join(promo, "demo", "demo.mp4")

    scenes: list[Scene] = [
        TitleScene(vo_len("01") + 0.9),
        FeatureScene(
            "01 / HOST", "一个启动器，接管你的 ComfyUI",
            ["自动发现本机 ComfyUI 安装", "一键探测 FLUX 3 / Qwen 2.1 / BiRefNet / MOSS", "本机或局域网监听，生成安装提示词"],
            os.path.join(raw, "nav-overview.png"),
            duration=scene_time("02"),
        ),
        FeatureScene(
            "02 / STUDIO", "AI 创作台：从提示词到成品",
            ["10 种生成模式，按任务类型分组", "项目 / 资产库 / 历史全都在本地", "双击任意资产即可继续加工"],
            os.path.join(web, "studio-create.png"),
            duration=scene_time("03"),
        ),
        GalleryScene(gallery, scene_time("04")),
        DemoScene(demo_video, "生成 → 资产库 → 图像工具 → 拆解", scene_time("05", 8.0)),
        FeatureScene(
            "03 / PIPELINE", "不是画一张图，是产出一套资产",
            ["一键抠图、4× 放大、风格重绘", "局部重绘、生成式扩图", "全部在本地 GPU 完成"],
            os.path.join(web, "studio-tools.png"),
            duration=scene_time("06"),
        ),
        FeatureScene(
            "03 / DECOMPOSE", "拆解生成：一张截图，一套组件",
            ["拖拽框选组件并指定类别", "AI 重绘去文字杂质，或直接抠图", "批量输出透明底素材，保留血缘"],
            os.path.join(web, "studio-decompose.png"),
            duration=scene_time("07"),
        ),
        FeatureScene(
            "04 / MCP", "让 AI Agent 直接调用你的生产线",
            ["22 个 MCP 工具，HTTP 与 stdio 双传输", "生成、抠图、拆解、资产管理全覆盖", "一键生成接入提示词"],
            os.path.join(raw, "nav-mcp.png"),
            duration=scene_time("08"),
        ),
        OutroScene(scene_time("09", 3.0)),
    ]

    print(f"scenes: {len(scenes)}")

    all_frames: list[np.ndarray] = []
    for idx, scene in enumerate(scenes):
        frames = int(round(scene.duration * FPS))
        print(f"  scene {idx + 1}/{len(scenes)} {type(scene).__name__} {frames}f ({scene.duration:.1f}s)")
        all_frames.extend(render_scene(scene, frames))

    total = len(all_frames)
    total_seconds = total / FPS
    print(f"total frames: {total} ({total_seconds:.1f}s)")

    # 先出无声视频
    silent = out_path.replace(".mp4", "-silent.mp4")
    cmd = [
        "ffmpeg", "-y",
        "-f", "rawvideo", "-vcodec", "rawvideo",
        "-s", f"{W}x{H}", "-pix_fmt", "rgb24", "-r", str(FPS),
        "-i", "-",
        "-c:v", "libx264", "-preset", "slow", "-crf", "18",
        "-pix_fmt", "yuv420p", "-movflags", "+faststart",
        silent,
    ]
    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    for i, arr in enumerate(all_frames):
        proc.stdin.write(arr.tobytes())
        if i % 120 == 0:
            print(f"  encode {i}/{total}", flush=True)
    proc.stdin.close()
    err = proc.stderr.read().decode("utf-8", "ignore")
    code = proc.wait()
    if code != 0:
        print(err[-3000:])
        raise SystemExit(f"ffmpeg failed: {code}")

    # 生成配乐（时长跟成片一致）
    bgm_path = os.path.join(promo, "bgm.wav")
    subprocess.run([sys.executable, os.path.join(repo, "studio", "build", "make_promo_bgm.py"),
                    f"{total_seconds + 1:.2f}", bgm_path], check=True)

    # 混音：旁白按镜头起点摆放，配乐压到 -18dB 左右垫底
    starts: list[float] = []
    cursor = 0.0
    for scene in scenes:
        starts.append(cursor)
        cursor += scene.duration

    inputs: list[str] = ["-i", silent, "-i", bgm_path]
    # 电平配比：配乐原始 RMS 约 0.19，旁白约 0.058。
    # 配乐压到 0.10 倍 → 约 0.019；旁白提到 2.6 倍 → 约 0.15，
    # 这样旁白比配乐高约 18dB，人声清晰但配乐仍可感知。
    filter_parts: list[str] = ["[1:a]volume=0.10[bgm]"]
    mix_labels: list[str] = ["[bgm]"]

    vo_count = 0
    for i, (key, _) in enumerate(narration):
        p = os.path.join(vo_dir, f"{key}.mp3")
        if not os.path.exists(p):
            continue
        inputs += ["-i", p]
        idx = len(inputs) // 2 - 1  # ffmpeg 输入序号
        delay_ms = int(starts[i] * 1000) + 250
        label = f"vo{vo_count}"
        filter_parts.append(
            f"[{idx}:a]aresample=44100,loudnorm=I=-16:TP=-1.5:LRA=11,"
            f"volume=2.2,adelay={delay_ms}|{delay_ms}[{label}]"
        )
        mix_labels.append(f"[{label}]")
        vo_count += 1

    # 所有输入显式相加后用 amix 汇聚，最后限幅防削波
    filter_parts.append(
        f"{''.join(mix_labels)}amix=inputs={len(mix_labels)}:duration=first:dropout_transition=0,"
        "alimiter=limit=0.95[aout]"
    )
    filter_complex = ";".join(filter_parts)

    cmd2 = ["ffmpeg", "-y"] + inputs + [
        "-filter_complex", filter_complex,
        "-map", "0:v:0", "-map", "[aout]",
        "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
        "-shortest", "-movflags", "+faststart",
        out_path,
    ]
    print("mixing audio...")
    res = subprocess.run(cmd2, capture_output=True, text=True)
    if res.returncode != 0:
        print(res.stderr[-3000:])
        raise SystemExit(f"mix failed: {res.returncode}")

    try:
        os.remove(silent)
    except OSError:
        pass

    print(f"video: {out_path} ({os.path.getsize(out_path) / 1024 / 1024:.1f} MB)")


if __name__ == "__main__":
    main()
