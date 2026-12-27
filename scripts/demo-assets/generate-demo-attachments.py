#!/usr/bin/env python3
"""Regenerates the synthetic demo attachments in Modules.Records.UI/Demo/Attachments (needs Pillow).

Roadmap 1.8 PR 8b (DemoAttachments): two flat drawings standing in for scene photographs and a one-page consent form,
each stamped "DEMO - NOT A REAL DOCUMENT". Drawings and made-up text, never a photograph or a real form.

The PDF is written by hand, so it holds only what is listed here: one page, its text in Helvetica (a standard font, not
embedded), no JavaScript, actions, forms, links, embedded files, object streams or encryption (roadmap 1.8, D9 and A8), and
no creation date, so the same script makes the same bytes.

Run from the repository root: python3 scripts/demo-assets/generate-demo-attachments.py
"""
from PIL import Image, ImageDraw, ImageFont

FONT = "Modules.Records.UI/Fonts/Arimo/Arimo-Bold.ttf"
OUT = "Modules.Records.UI/Demo/Attachments"
STAMP = "DEMO - NOT A REAL DOCUMENT"
W, H = 960, 720


def band(d):
    d.rectangle((0, H - 64, W, H), fill=(40, 40, 48))
    d.text((W // 2, H - 32), STAMP, font=ImageFont.truetype(FONT, 30), fill=(255, 255, 255), anchor="mm")
    d.text((W - 16, 16), "Drawing, not a photograph", font=ImageFont.truetype(FONT, 18), fill=(40, 40, 48), anchor="ra")


def rear_door():
    """The burglary's forced rear service door: a steel door in its frame, pry marks beside the latch, a scale and marker."""
    img = Image.new("RGB", (W, H), (196, 188, 172))                       # block wall
    d = ImageDraw.Draw(img)
    for y in range(0, H - 64, 48):                                       # mortar lines
        d.line((0, y, W, y), fill=(176, 168, 152), width=3)
        for x in range((y // 48) % 2 * 60, W, 120):
            d.line((x, y, x, y + 48), fill=(176, 168, 152), width=3)
    d.rectangle((300, 70, 660, 656), fill=(92, 98, 106))                 # frame
    d.rectangle((320, 88, 640, 656), fill=(138, 146, 156))               # door
    d.rectangle((590, 360, 612, 420), fill=(70, 72, 78))                 # latch plate
    d.ellipse((560, 375, 590, 405), fill=(60, 62, 68))                   # handle
    for i, (x, y) in enumerate([(640, 340), (642, 382), (639, 430)]):    # pry marks on the frame's edge
        d.line((x, y, x + 18, y + 10, x + 6, y + 22, x + 22, y + 30), fill=(232, 226, 214), width=4)
    d.rectangle((680, 470, 700, 640), fill=(250, 250, 240), outline=(30, 30, 30), width=2)   # evidence scale
    for y in range(480, 640, 16):
        d.line((680, y, 692, y), fill=(30, 30, 30), width=2)
    d.rectangle((720, 560, 790, 620), fill=(250, 204, 21), outline=(30, 30, 30), width=2)    # marker 1
    d.text((755, 590), "1", font=ImageFont.truetype(FONT, 40), fill=(30, 30, 30), anchor="mm")
    band(d)
    img.save(f"{OUT}/scene-rear-door.png", optimize=True)


def restroom_wall():
    """The park restroom's painted wall: abstract black and silver strokes (no legible tag), a scale and marker."""
    img = Image.new("RGB", (W, H), (214, 200, 178))                       # painted block wall
    d = ImageDraw.Draw(img)
    for y in range(0, H - 64, 54):
        d.line((0, y, W, y), fill=(196, 182, 160), width=3)
    strokes = [
        ((140, 300), (220, 180), (300, 320), (380, 190), (450, 330)),
        ((480, 200), (560, 340), (620, 210), (700, 330), (780, 220)),
        ((180, 420), (320, 380), (460, 440), (600, 390), (760, 450)),
    ]
    for i, pts in enumerate(strokes):
        d.line(pts, fill=(28, 28, 30) if i != 1 else (170, 174, 182), width=22, joint="curve")
    d.rectangle((820, 470, 840, 640), fill=(250, 250, 240), outline=(30, 30, 30), width=2)   # evidence scale
    for y in range(480, 640, 16):
        d.line((820, y, 832, y), fill=(30, 30, 30), width=2)
    d.rectangle((860, 560, 930, 620), fill=(250, 204, 21), outline=(30, 30, 30), width=2)    # marker 1
    d.text((895, 590), "1", font=ImageFont.truetype(FONT, 40), fill=(30, 30, 30), anchor="mm")
    band(d)
    img.save(f"{OUT}/scene-restroom-wall.png", optimize=True)


def pdf_text(s):
    return s.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")


def consent_form():
    """A consent to search a mobile phone, for the harassment complainant's messages: one page, every name made up."""
    lines = [
        ("F2", 18, 72, 730, "Demo Police Department"),
        ("F2", 14, 72, 706, "Consent to Search: Mobile Device"),
        ("F1", 11, 72, 670, "Case: harassment report 26-004466 (Marlow Court Apartments)"),
        ("F1", 11, 72, 650, "Device: the complainant's mobile phone, as described by the complainant"),
        ("F1", 11, 72, 610, "I give my consent, freely and without threats or promises, for officers of the"),
        ("F1", 11, 72, 594, "Demo Police Department to examine my mobile phone and copy the text messages,"),
        ("F1", 11, 72, 578, "call log entries and screenshots that relate to the messages I reported."),
        ("F1", 11, 72, 550, "I understand that I may refuse to consent, and that I may stop the search at any time."),
        ("F1", 11, 72, 510, "Signed: (complainant - demo placeholder)          Date: (demo)"),
        ("F1", 11, 72, 486, "Witnessed: Ofc. M. Chen #231, reporting officer (demo)"),
    ]
    stream = []
    for font, size, x, y, text in lines:
        stream.append(f"BT /{font} {size} Tf {x} {y} Td ({pdf_text(text)}) Tj ET")
    # The stamp: a box below the text and the words across the middle, in grey.
    stream.append("0.75 g 72 420 468 40 re f 0 g")
    stream.append(f"BT /F2 20 Tf 120 433 Td ({STAMP}) Tj ET")
    stream.append(f"0.85 g BT /F2 30 Tf 0.7071 0.7071 -0.7071 0.7071 170 60 Tm ({STAMP}) Tj ET 0 g")
    content = "\n".join(stream).encode("ascii")

    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>",
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
        b"<< /Length %d >>\nstream\n" % len(content) + content + b"\nendstream",
    ]
    out = bytearray(b"%PDF-1.4\n")
    offsets = []
    for number, body in enumerate(objects, start=1):
        offsets.append(len(out))
        out += b"%d 0 obj\n" % number + body + b"\nendobj\n"
    xref = len(out)
    out += b"xref\n0 %d\n0000000000 65535 f \n" % (len(objects) + 1)
    for offset in offsets:
        out += b"%010d 00000 n \n" % offset
    out += b"trailer\n<< /Size %d /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n" % (len(objects) + 1, xref)
    with open(f"{OUT}/consent-to-search-phone.pdf", "wb") as f:
        f.write(out)


rear_door()
restroom_wall()
consent_form()
