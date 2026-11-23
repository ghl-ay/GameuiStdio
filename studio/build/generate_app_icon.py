#!/usr/bin/env python3
"""生成应用图标（多尺寸 .ico）。

产物被两处使用：
  - GameUIStudio.Host.csproj 的 <ApplicationIcon>：任务栏按钮、exe 文件图标
  - MainWindow.xaml / StudioWindow.xaml 的 Icon：窗口标题栏
  - TrayIconService：托盘图标（从程序资源里取，不再运行时画图）

配色沿用创作台的品牌色：深绿底 #174A35 + 金色字 #D7B36B。

用法：python studio/build/generate_app_icon.py [输出路径]
"""

import os
import sys
import tempfile

from PIL import Image, ImageDraw, ImageFont

BACKGROUND = (0x17, 0x4A, 0x35, 0xFF)
FOREGROUND = (0xD7, 0xB3, 0x6B, 0xFF)

# 图标里要包含的尺寸。16/20/24 给托盘和高 DPI 任务栏，256 给资源管理器的超大图标视图。
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]

SUPERSAMPLE = 4
BASE = 256


def find_font() -> str:
    candidates = [
        r"C:\Windows\Fonts\segoeuib.ttf",
        r"C:\Windows\Fonts\arialbd.ttf",
        r"C:\Windows\Fonts\msyhbd.ttc",
    ]
    for path in candidates:
        if os.path.exists(path):
            return path
    raise SystemExit("找不到可用的加粗字体")


def render_icon() -> Image.Image:
    """在 BASE 画布上以 4 倍超采样绘制，最后缩回 BASE，边缘才不会毛糙。"""
    scale = BASE * SUPERSAMPLE
    canvas = Image.new("RGBA", (scale, scale), (0, 0, 0, 0))
    draw = ImageDraw.Draw(canvas)

    # 圆盘留一点内边距，避免被 Windows 的图标遮罩切边。
    inset = int(scale * 0.03)
    draw.ellipse([inset, inset, scale - inset, scale - inset], fill=BACKGROUND)

    font = ImageFont.truetype(find_font(), int(scale * 0.64))
    left, top, right, bottom = draw.textbbox((0, 0), "G", font=font)
    # 视觉重心略高于几何中心，字母才不会显得下坠。
    draw.text(
        ((scale - (right - left)) / 2 - left, (scale - (bottom - top)) / 2 - top - scale * 0.02),
        "G",
        font=font,
        fill=FOREGROUND,
    )

    return canvas.resize((BASE, BASE), Image.LANCZOS)


def main() -> None:
    repo_root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    default_output = os.path.join(
        repo_root, "studio", "host", "GameUIStudio.Host", "Assets", "app.ico"
    )
    output = sys.argv[1] if len(sys.argv) > 1 else default_output
    os.makedirs(os.path.dirname(output), exist_ok=True)

    icon = render_icon()
    icon.save(output, format="ICO", sizes=[(s, s) for s in SIZES])

    # 顺便落一份 PNG 方便肉眼检查。放临时目录，避免仓库里多出派生文件。
    preview = os.path.join(tempfile.gettempdir(), "game-ui-studio-app-icon.png")
    icon.resize((256, 256), Image.LANCZOS).save(preview)

    print(f"icon: {output} ({os.path.getsize(output)} bytes)")
    print(f"preview: {preview}")


if __name__ == "__main__":
    main()
