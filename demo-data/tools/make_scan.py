"""Render source/M04_scan_source.txt into a realistic 'scanned' PDF (skew, noise, blur).

Lines starting with [手寫] are drawn as a red handwritten-style note.
Usage: python tools/make_scan.py
"""
import random
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "source" / "M04_scan_source.txt"
OUT = ROOT / "meetings" / "M04_2026-03-26_finance-erp_scanned.pdf"
FONTS = Path("C:/Windows/Fonts")
W, H, MARGIN = 1240, 1754, 100  # A4 @ 150 dpi


def wrap(draw, text, font, width):
    lines, cur = [], ""
    for ch in text:
        if draw.textlength(cur + ch, font=font) > width:
            lines.append(cur)
            cur = "  " + ch if cur.startswith(("1", "2", "3", "4")) else ch
        else:
            cur += ch
    lines.append(cur)
    return lines


def main() -> None:
    random.seed(7)
    body = ImageFont.truetype(str(FONTS / "msjh.ttc"), 25)
    bold = ImageFont.truetype(str(FONTS / "msjhbd.ttc"), 27)
    title = ImageFont.truetype(str(FONTS / "msjhbd.ttc"), 36)
    hand = ImageFont.truetype(str(FONTS / "kaiu.ttf"), 40)

    page = Image.new("RGB", (W, H), (252, 251, 247))
    d = ImageDraw.Draw(page)
    src_lines = SRC.read_text(encoding="utf-8").splitlines()
    y = MARGIN
    handwritten = []
    for i, line in enumerate(src_lines):
        if line.startswith("[手寫]"):
            handwritten.append(line.removeprefix("[手寫]"))
            continue
        if not line.strip():
            y += 18
            continue
        if i == 0:
            tw = d.textlength(line, font=title)
            d.text(((W - tw) / 2, y), line, font=title, fill=(20, 20, 20))
            y += 70
            d.line([(MARGIN, y - 15), (W - MARGIN, y - 15)], fill=(40, 40, 40), width=2)
            continue
        font = bold if line[:2] in ("一、", "二、", "三、", "四、") else body
        for part in wrap(d, line, font, W - 2 * MARGIN):
            d.text((MARGIN, y), part, font=font, fill=(25, 25, 25))
            y += 40

    for note in handwritten:
        layer = Image.new("RGBA", (900, 90), (0, 0, 0, 0))
        ImageDraw.Draw(layer).text((5, 10), note, font=hand, fill=(200, 30, 30, 235))
        layer = layer.rotate(4, expand=True, resample=Image.BICUBIC)
        page.paste(layer, (W - MARGIN - 760, y + 40), layer)
        y += 120

    page = page.rotate(1.2, resample=Image.BICUBIC, fillcolor=(228, 228, 222))
    noise = Image.effect_noise((W, H), 40).convert("RGB")
    page = Image.blend(page, noise, 0.07)
    page = page.filter(ImageFilter.GaussianBlur(0.7))
    d = ImageDraw.Draw(page)
    for _ in range(25):  # scanner dust
        x, yy = random.randint(0, W), random.randint(0, H)
        r = random.randint(1, 3)
        d.ellipse([x, yy, x + r, yy + r], fill=(90, 90, 90))
    page.save(OUT, "PDF", resolution=150)
    page.save(ROOT / "source" / "M04_scan_preview.jpg", "JPEG", quality=80)
    print(f"wrote {OUT.name}")


if __name__ == "__main__":
    main()
