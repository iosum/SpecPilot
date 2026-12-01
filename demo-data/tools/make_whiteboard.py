"""Draw a 'photo of a whiteboard' for the 3/12 workshop (W01) with marker-style text.

Usage: python tools/make_whiteboard.py
"""
import math
import random
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "meetings" / "W01_2026-03-12_whiteboard.jpg"
FONT = "C:/Windows/Fonts/kaiu.ttf"
W, H = 1800, 1200
BLACK, BLUE, RED = (35, 38, 48), (30, 70, 170), (195, 35, 35)


def jitter_line(d, p1, p2, color, width=6):
    (x1, y1), (x2, y2) = p1, p2
    steps = max(2, int(math.dist(p1, p2) / 40))
    pts = [(x1 + (x2 - x1) * i / steps + random.uniform(-2, 2),
            y1 + (y2 - y1) * i / steps + random.uniform(-2, 2)) for i in range(steps + 1)]
    d.line(pts, fill=color, width=width, joint="curve")


def arrow(d, p1, p2, color):
    jitter_line(d, p1, p2, color)
    ang = math.atan2(p2[1] - p1[1], p2[0] - p1[0])
    for s in (-1, 1):
        a = ang + math.pi - s * 0.45
        jitter_line(d, p2, (p2[0] + 28 * math.cos(a), p2[1] + 28 * math.sin(a)), color)


def box(d, x, y, w, h, label, font, color=BLACK):
    for p1, p2 in [((x, y), (x + w, y)), ((x + w, y), (x + w, y + h)),
                   ((x + w, y + h), (x, y + h)), ((x, y + h), (x, y))]:
        jitter_line(d, p1, p2, color)
    tw = d.textlength(label, font=font)
    d.text((x + (w - tw) / 2, y + h / 2 - 30), label, font=font, fill=color)


def main() -> None:
    random.seed(3)
    big = ImageFont.truetype(FONT, 58)
    mid = ImageFont.truetype(FONT, 50)
    small = ImageFont.truetype(FONT, 44)

    img = Image.new("RGB", (W, H), (238, 240, 236))
    glare = Image.new("L", (W, H), 0)
    ImageDraw.Draw(glare).ellipse([900, -200, 1900, 600], fill=70)
    img.paste((255, 255, 255), mask=glare.filter(ImageFilter.GaussianBlur(160)))
    d = ImageDraw.Draw(img)

    d.text((110, 70), "請購簽核流程 3/12", font=big, fill=BLUE)
    jitter_line(d, (110, 150), (640, 150), BLUE, 5)

    xs, y, bw, bh = [90, 500, 910, 1370], 300, 300, 120
    for x, label in zip(xs, ["請購人", "課長", "部門主管", "採購下單"]):
        box(d, x, y, bw, bh, label, mid)
    for a, b in zip(xs, xs[1:]):
        arrow(d, (a + bw + 10, y + bh / 2), (b - 10, y + bh / 2), BLACK)

    d.text((640, 450), "兩層就好！", font=mid, fill=BLUE)
    d.ellipse([610, 435, 920, 530], outline=BLUE, width=5)

    arrow(d, (1060, y + bh + 10), (1060, 650), RED)
    d.text((1090, 520), "> 50萬（含稅）", font=small, fill=RED)
    box(d, 910, 660, 330, 110, "財務（加會）", mid, RED)

    d.text((90, 860), "退件 → 回申請人修改 → 重送從第一關", font=small, fill=RED)
    for i, note in enumerate(["• 附件：報價單至少3家", "• 簽核清單 匯出 Excel！", "• 供應商：ERP 每晚同步"]):
        d.text((1150 - 20 * i, 850 + 75 * i), note, font=small, fill=BLACK)

    img = img.transform((W, H), Image.AFFINE, (1, 0.035, -20, -0.02, 1, 30),
                        resample=Image.BICUBIC, fillcolor=(120, 118, 110))
    img = img.rotate(-1.8, resample=Image.BICUBIC, fillcolor=(120, 118, 110))
    noise = Image.effect_noise((W, H), 30).convert("RGB")
    img = Image.blend(img, noise, 0.05).filter(ImageFilter.GaussianBlur(1.0))
    img.save(OUT, "JPEG", quality=78)
    print(f"wrote {OUT.name}")


if __name__ == "__main__":
    main()
