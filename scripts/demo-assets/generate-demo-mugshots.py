#!/usr/bin/env python3
"""Regenerates the synthetic demo mugshots in Modules.Records.UI/Demo/Mugshots (needs Pillow).

Each is a flat silhouette with the person's initials and a DEMO band: placeholders, never photographs.
Run from the repository root: python3 scripts/demo-assets/generate-demo-mugshots.py
"""
from PIL import Image, ImageDraw, ImageFont

FONT = "Modules.Records.UI/Fonts/Arimo/Arimo-Bold.ttf"
OUT = "Modules.Records.UI/Demo/Mugshots"
W, H = 300, 400
# file name, initials, background, silhouette, head shift (a second angle of the same person)
PEOPLE = [
    ("carter-front", "MC", (176, 196, 222), (84, 98, 124), 0),
    ("carter-side", "MC", (176, 196, 222), (84, 98, 124), 28),
    ("reyes", "AR", (205, 190, 170), (110, 92, 74), 0),
    ("doyle", "KD", (190, 208, 190), (80, 104, 82), 0),
    ("simmons", "TS", (214, 190, 196), (120, 84, 96), 0),
    ("foster", "JF", (200, 196, 222), (96, 88, 128), 0),
]

def make(name, initials, bg, fg, shift):
    img = Image.new("RGB", (W, H), bg)
    d = ImageDraw.Draw(img)
    cx = W // 2 + shift
    d.ellipse((cx - 58, 70, cx + 58, 196), fill=fg)           # head
    d.ellipse((cx - 130, 214, cx + 130, 520), fill=fg)         # shoulders
    f = ImageFont.truetype(FONT, 64)
    d.text((cx, 135), initials, font=f, fill=bg, anchor="mm")
    d.rectangle((0, H - 56, W, H), fill=(40, 40, 48))
    d.text((W // 2, H - 28), "DEMO - NOT A PHOTO", font=ImageFont.truetype(FONT, 22), fill=(255, 255, 255), anchor="mm")
    img.save(f"{OUT}/{name}.png", optimize=True)

for p in PEOPLE:
    make(*p)
