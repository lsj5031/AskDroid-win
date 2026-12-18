#!/usr/bin/env python3
"""Build the AskDroid for Windows promo video from the real app screenshots.

The screenshots in docs/screenshots/ are captured from the real AskDroid window
by tools/screenshots.ps1. This script composes them into a 1920x1080, 30 fps,
silent tour with captions, gentle motion and a warm graphite/amber theme:

  intro -> hotkey + idle HUD -> streamed answer -> session history -> settings -> outro

It writes docs/media/askdroid-win-promo.{mp4,webm,gif} and the poster PNG.
It makes no model calls and changes no screenshot.

Usage (from the repo root, with ffmpeg and Python with Pillow + numpy):

    python tools/promo/build-promo.py
    python tools/promo/build-promo.py --stills   # also write key frames to out/promo/stills
"""
from __future__ import annotations

import argparse
import shutil
import subprocess
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parent.parent.parent
SHOTS = ROOT / "docs" / "screenshots"
OUT_MEDIA = ROOT / "docs" / "media"
ICON = ROOT / "Assets" / "icon.png"

W, H, FPS = 1920, 1080, 30

INK = (244, 242, 238)
MUTED = (172, 168, 160)
FAINT = (122, 118, 111)
BG_TOP = (30, 32, 37)
BG_BOT = (15, 16, 19)
PANEL = (33, 35, 41)
PANEL_2 = (40, 42, 49)
BORDER = (64, 62, 62)
AMBER = (245, 166, 35)
AMBER_LIGHT = (255, 198, 92)
SHADOW = (0, 0, 0)

FONT_DIRS = (Path("C:/Windows/Fonts"), Path("/usr/share/fonts/truetype/dejavu"), Path("/Library/Fonts"))
FONT_FILES = {
    "bold": ["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"],
    "semibold": ["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"],
    "regular": ["segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"],
    "light": ["segoeuil.ttf", "segoeui.ttf", "DejaVuSans.ttf"],
    "mono": ["consola.ttf", "DejaVuSansMono.ttf"],
    "monob": ["consolab.ttf", "DejaVuSansMono-Bold.ttf", "consola.ttf"],
}
_font_cache: dict[tuple[str, int], ImageFont.FreeTypeFont] = {}


def font(style: str, size: int) -> ImageFont.FreeTypeFont:
    key = (style, size)
    if key not in _font_cache:
        found = None
        for base in FONT_DIRS:
            for name in FONT_FILES[style]:
                path = base / name
                if path.exists():
                    found = ImageFont.truetype(str(path), size)
                    break
            if found:
                break
        if found is None:
            found = ImageFont.load_default()
        _font_cache[key] = found
    return _font_cache[key]


def ease_out(t: float) -> float:
    t = max(0.0, min(1.0, t))
    return 1 - (1 - t) ** 3


def ease_in_out(t: float) -> float:
    t = max(0.0, min(1.0, t))
    return 0.5 - 0.5 * np.cos(np.pi * t)


# --------------------------------------------------------------------------- background


BG_CACHE: dict[str, Image.Image] = {}


def gradient_bg(glow_x: float = 0.82, glow_y: float = 0.12, strength: float = 0.20, key: str = "base") -> Image.Image:
    yy = np.linspace(0.0, 1.0, H, dtype=np.float32)[:, None]
    top = np.array(BG_TOP, dtype=np.float32)
    bottom = np.array(BG_BOT, dtype=np.float32)
    base = top[None, None, :] * (1.0 - yy[:, :, None]) + bottom[None, None, :] * yy[:, :, None]
    xx = np.linspace(0.0, 1.0, W, dtype=np.float32)[None, :]
    gy = np.linspace(0.0, 1.0, H, dtype=np.float32)[:, None]
    amber = np.array(AMBER, dtype=np.float32)
    g1 = np.exp(-(((xx - glow_x) / 0.36) ** 2 + ((gy - glow_y) / 0.46) ** 2))
    g2 = np.exp(-(((xx - 0.04) / 0.30) ** 2 + ((gy - 0.98) / 0.38) ** 2))
    out = base + g1[:, :, None] * amber[None, None, :] * strength + g2[:, :, None] * amber[None, None, :] * (strength * 0.22)
    return Image.fromarray(np.clip(out, 0, 255).astype(np.uint8), "RGB")


def bg(key: str = "base", **kw) -> Image.Image:
    if key not in BG_CACHE:
        BG_CACHE[key] = gradient_bg(key=key, **kw)
    return BG_CACHE[key]


def spaced_text(draw: ImageDraw.ImageDraw, xy: tuple[float, float], text: str, fnt, fill, spacing: float = 3.2) -> float:
    x, y = xy
    for ch in text:
        draw.text((x, y), ch, font=fnt, fill=fill)
        x += draw.textlength(ch, font=fnt) + spacing
    return x - xy[0]


def spaced_width(draw: ImageDraw.ImageDraw, text: str, fnt, spacing: float = 3.2) -> float:
    return sum(draw.textlength(c, font=fnt) + spacing for c in text) - spacing


def wrap_px(draw: ImageDraw.ImageDraw, text: str, fnt, max_width: float) -> list[str]:
    words = text.split(" ")
    lines: list[str] = []
    cur = ""
    for word in words:
        cand = word if not cur else cur + " " + word
        if draw.textlength(cand, font=fnt) <= max_width or not cur:
            cur = cand
        else:
            lines.append(cur)
            cur = word
    if cur:
        lines.append(cur)
    return lines


# --------------------------------------------------------------------------- assets


def rounded_mask(size: tuple[int, int], radius: int) -> Image.Image:
    mask = Image.new("L", size, 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, size[0] - 1, size[1] - 1], radius=radius, fill=255)
    return mask


ICON_CACHE: dict[int, Image.Image] = {}


def icon_tile(size: int) -> Image.Image:
    if size not in ICON_CACHE:
        src = Image.open(ICON).convert("RGBA").resize((size, size), Image.LANCZOS)
        ICON_CACHE[size] = src
    return ICON_CACHE[size]


def paste_icon(img: Image.Image, cx: float, cy: float, size: int) -> None:
    src = icon_tile(size)
    mask = rounded_mask((size, size), int(size * 0.22))
    img.paste(src, (int(cx - size / 2), int(cy - size / 2)), mask)


SHADOW_CACHE: dict[tuple[int, int], Image.Image] = {}


def card_shadow(w: int, h: int, radius: int = 22) -> Image.Image:
    key = (w, h)
    if key not in SHADOW_CACHE:
        pad = 80
        sh = Image.new("RGBA", (w + pad * 2, h + pad * 2), (0, 0, 0, 0))
        d = ImageDraw.Draw(sh)
        d.rounded_rectangle([pad, pad + 14, pad + w, pad + h + 14], radius=radius, fill=(0, 0, 0, 150))
        sh = sh.filter(ImageFilter.GaussianBlur(26))
        SHADOW_CACHE[key] = sh
    return SHADOW_CACHE[key]


SHOT_CACHE: dict[tuple[str, int, int], Image.Image] = {}


def shot_scaled(name: str, width: int, height: int) -> Image.Image:
    key = (name, width, height)
    if key not in SHOT_CACHE:
        src = Image.open(SHOTS / name).convert("RGBA")
        if width <= 0:
            width = round(src.width * height / src.height)
        if height <= 0:
            height = round(src.height * width / src.width)
        SHOT_CACHE[key] = src.resize((width, height), Image.LANCZOS)
    return SHOT_CACHE[key]


def paste_shot(img: Image.Image, name: str, x: float, y: float, width: int, height: int = 0,
               radius: int = 24, shadow: bool = True) -> tuple[int, int]:
    """Paste a real screenshot as a rounded card with a soft shadow. Returns (w, h)."""
    src = shot_scaled(name, width, height)
    w, h = src.size
    ix, iy = int(x), int(y)
    if shadow:
        sh = card_shadow(w, h, radius)
        pad = (sh.width - w) // 2
        img.paste(sh, (ix - pad, iy - pad), sh)
    mask = rounded_mask((w, h), radius)
    img.paste(src, (ix, iy), mask)
    return w, h


def paste_shot_clipped(img: Image.Image, name: str, x: float, y: float, width: int,
                       visible_h: int, src_top: int, radius: int = 24, shadow: bool = True) -> int:
    """Paste a horizontal slice of a screenshot inside a rounded card."""
    src = shot_scaled(name, width, 0)
    w, full_h = src.size
    src_top = max(0, min(src_top, full_h - visible_h))
    crop = src.crop((0, src_top, w, src_top + visible_h))
    ix, iy = int(x), int(y)
    if shadow:
        sh = card_shadow(w, visible_h, radius)
        pad = (sh.width - w) // 2
        img.paste(sh, (ix - pad, iy - pad), sh)
    mask = rounded_mask((w, visible_h), radius)
    img.paste(crop, (ix, iy), mask)
    # thin warm border so the crop edge reads as the window edge
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([ix, iy, ix + w - 1, iy + visible_h - 1], radius=radius, outline=(214, 208, 198), width=1)
    return w


# --------------------------------------------------------------------------- chrome


def draw_header(img: Image.Image, section: str) -> None:
    draw = ImageDraw.Draw(img)
    paste_icon(img, 116, 66, 42)
    draw = ImageDraw.Draw(img)
    draw.text((152, 46), "AskDroid", font=font("bold", 29), fill=INK)
    draw.text((152, 78), "for Windows", font=font("regular", 17), fill=MUTED)
    label = section.upper()
    f = font("bold", 18)
    tw = spaced_width(draw, label, f, 3.6)
    spaced_text(draw, (W - 100 - tw, 54), label, f, AMBER_LIGHT, 3.6)


def chip(draw: ImageDraw.ImageDraw, x: float, y: float, text: str, fnt, fill=INK, dot=AMBER, pad_x: int = 18) -> float:
    """Draw a rounded feature chip with an amber dot. Returns its width."""
    tw = draw.textlength(text, font=fnt)
    w = int(tw + pad_x * 2 + 22)
    draw.rounded_rectangle([x, y, x + w, y + 48], radius=24, fill=PANEL, outline=BORDER, width=1)
    draw.ellipse([x + pad_x, y + 19, x + pad_x + 10, y + 29], fill=dot)
    draw.text((x + pad_x + 22, y + 10), text, font=fnt, fill=fill)
    return w


def keycap(draw: ImageDraw.ImageDraw, x: float, y: float, label: str, active: float = 0.0) -> float:
    f = font("bold", 30)
    tw = draw.textlength(label, font=f)
    w = int(max(64, tw + 40))
    h = 64
    lift = int(3 * active)
    draw.rounded_rectangle([x, y + 5, x + w, y + h + 5], radius=13, fill=(83, 74, 58) if active > 0.2 else (44, 45, 50))
    draw.rounded_rectangle([x, y - lift, x + w, y + h - lift], radius=13,
                           fill=(64, 58, 48) if active > 0.2 else PANEL_2,
                           outline=AMBER if active > 0.2 else BORDER, width=2 if active > 0.2 else 1)
    draw.text((x + (w - tw) / 2, y + 13 - lift), label, font=f, fill=AMBER_LIGHT if active > 0.2 else INK)
    return w


# --------------------------------------------------------------------------- scenes

DUR_INTRO = 3.2
DUR_HOTKEY = 5.0
DUR_ANSWER = 6.2
DUR_HISTORY = 5.2
DUR_SETTINGS = 4.8
DUR_OUTRO = 4.2
FADE = 0.5

SCENES = [
    ("intro", DUR_INTRO),
    ("hotkey", DUR_HOTKEY),
    ("answer", DUR_ANSWER),
    ("history", DUR_HISTORY),
    ("settings", DUR_SETTINGS),
    ("outro", DUR_OUTRO),
]
TOTAL = sum(d for _, d in SCENES)


def intro_scene(t: float, ctx: dict) -> Image.Image:
    img = bg("intro", glow_x=0.5, glow_y=0.34, strength=0.30).copy()
    glow = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    ImageDraw.Draw(glow).ellipse([W / 2 - 360, 120, W / 2 + 360, 700], fill=(245, 166, 35, 42))
    glow = glow.filter(ImageFilter.GaussianBlur(95))
    img = Image.alpha_composite(img.convert("RGBA"), glow).convert("RGB")
    draw = ImageDraw.Draw(img)

    size = int(158 * (0.86 + 0.14 * ease_out(t / 0.9)))
    paste_icon(img, W / 2, 292 - (1 - ease_out(t / 0.9)) * 16, size)
    draw = ImageDraw.Draw(img)
    title = "AskDroid for Windows"
    tf = font("bold", 92)
    tw = draw.textlength(title, font=tf)
    draw.text(((W - tw) / 2, 430), title, font=tf, fill=INK)
    sub = "Press a hotkey. Ask a question. Keep the context."
    sf = font("semibold", 40)
    sw = draw.textlength(sub, font=sf)
    draw.text(((W - sw) / 2, 566), sub, font=sf, fill=(212, 208, 200))
    spaced = "PI   ·   DROID   ·   STREAMING   ·   HISTORY   ·   IMAGES"
    sf2 = font("bold", 23)
    sw2 = spaced_width(draw, spaced, sf2, 4.0)
    spaced_text(draw, ((W - sw2) / 2, 676), spaced, sf2, AMBER_LIGHT, 4.0)
    small = "A small Windows companion for the Pi and Droid command-line tools  ·  MIT license"
    sf3 = font("regular", 23)
    sw3 = draw.textlength(small, font=sf3)
    draw.text(((W - sw3) / 2, 774), small, font=sf3, fill=MUTED)
    return img


def hotkey_scene(t: float, ctx: dict) -> Image.Image:
    img = bg("main", glow_x=0.84, glow_y=0.14, strength=0.20).copy()
    draw_header(img, "01 · Hotkey")
    draw = ImageDraw.Draw(img)

    lx = 100
    spaced_text(draw, (lx, 196), "ONE HOTKEY, ANYWHERE", font("bold", 20), AMBER_LIGHT, 3.6)
    draw.text((lx, 236), "Press", font=font("bold", 54), fill=INK)
    # key caps with a slow pulse on the final key
    kx = lx
    pulse = 0.5 + 0.5 * np.sin(max(0.0, t - 0.4) * 3.0)
    kx += keycap(draw, kx, 318, "Ctrl", pulse) + 12
    draw.text((kx, 330), "+", font=font("bold", 28), fill=MUTED)
    kx += 34
    kx += keycap(draw, kx, 318, "Alt", pulse) + 12
    draw.text((kx, 330), "+", font=font("bold", 28), fill=MUTED)
    kx += 34
    keycap(draw, kx, 318, "D", pulse)

    draw.text((lx, 430), "The HUD drops in.", font=font("bold", 44), fill=INK)
    body = ("Type a question and press Ctrl+Enter. Answers stream into the window "
            "while they are generated.")
    for j, part in enumerate(wrap_px(draw, body, font("regular", 23), 560)):
        draw.text((lx, 500 + j * 34), part, font=font("regular", 23), fill=MUTED)

    bullets = [
        ("Works from any app", "Default Ctrl+Alt+D. Change it in Settings."),
        ("Tray icon", "Right-click for Toggle HUD, Settings or Quit."),
        ("Esc while idle", "Hides the window; the hotkey brings it back."),
    ]
    by = 626
    for i, (head, desc) in enumerate(bullets):
        y = by + i * 96
        draw.ellipse([lx, y + 8, lx + 12, y + 20], fill=AMBER)
        draw.text((lx + 28, y), head, font=font("bold", 24), fill=INK)
        for j, part in enumerate(wrap_px(draw, desc, font("regular", 19), 520)):
            draw.text((lx + 28, y + 34 + j * 25), part, font=font("regular", 19), fill=MUTED)

    # The real idle HUD slides in from the top, like the app does.
    slide = ease_out((t - 0.55) / 1.1)
    y = -420 + (440 + 420) * slide
    paste_shot(img, "hud-idle.png", 742, y, 1070, radius=26)
    draw = ImageDraw.Draw(img)
    if slide > 0.98:
        draw.text((748, 868), "Real window  ·  Pi is the default engine", font=font("regular", 17), fill=FAINT)
    return img


def answer_scene(t: float, ctx: dict) -> Image.Image:
    img = bg("main", glow_x=0.84, glow_y=0.14, strength=0.20).copy()
    draw = ImageDraw.Draw(img)
    draw_header(img, "02 · Answers")

    lx = 100
    spaced_text(draw, (lx, 190), "STREAMED ANSWERS", font("bold", 20), AMBER_LIGHT, 3.6)
    for j, line in enumerate(["Ask anything.", "Read it as it streams."]):
        draw.text((lx, 230 + j * 62), line, font=font("bold", 50), fill=INK)
    body = ("Markdown, tables and code render in the window while the answer grows. "
            "Keep asking in the same engine context, or start fresh with New.")
    for j, part in enumerate(wrap_px(draw, body, font("regular", 22), 560)):
        draw.text((lx, 382 + j * 33), part, font=font("regular", 22), fill=MUTED)

    bullets = [
        ("Steer or Queue", "Steer a live Pi turn, or queue the next message for either engine."),
        ("Cancel a turn", "Stop the current turn; the session stays open."),
        ("Copy or open file", "Copy the answer, or open its saved Markdown file."),
        ("One image per question", "Paste, attach or drag a screenshot into the prompt."),
    ]
    by = 508
    for i, (head, desc) in enumerate(bullets):
        y = by + i * 102
        draw.rounded_rectangle([lx, y + 2, lx + 38, y + 40], radius=10, fill=PANEL, outline=BORDER)
        draw.text((lx + 11, y + 5), str(i + 1), font=font("bold", 19), fill=AMBER_LIGHT)
        draw.text((lx + 54, y), head, font=font("bold", 24), fill=INK)
        for j, part in enumerate(wrap_px(draw, desc, font("regular", 19), 500)):
            draw.text((lx + 54, y + 33 + j * 24), part, font=font("regular", 19), fill=MUTED)

    # Real answer screenshot, gently scrolled inside a rounded card.
    sc = ease_in_out((t - 0.5) / (DUR_ANSWER - 1.0))
    width = 990
    src = shot_scaled("hud-answer.png", width, 0)
    full_h = src.height
    visible_h = 800
    top = int((full_h - visible_h) * sc)
    x = 730
    y = 150 - (1 - ease_out(t / 0.55)) * 40
    paste_shot_clipped(img, "hud-answer.png", x, y, width, visible_h, top, radius=24)
    draw = ImageDraw.Draw(img)
    draw.text((x + 6, y + visible_h + 16), "Real answer: a Markdown table, streamed in Pi  ·  status bar shows time, tokens and saved",
              font=font("regular", 17), fill=FAINT)
    return img


def history_scene(t: float, ctx: dict) -> Image.Image:
    img = bg("main", glow_x=0.84, glow_y=0.14, strength=0.20).copy()
    draw = ImageDraw.Draw(img)
    draw_header(img, "03 · History")

    lx = 100
    spaced_text(draw, (lx, 164), "CONTINUE A PAST SESSION", font("bold", 20), AMBER_LIGHT, 3.6)
    draw.text((lx, 200), "Close the window. Come back to the same conversation.", font=font("bold", 48), fill=INK)
    body = ("Browse saved Pi or Droid sessions for this workspace, or include other workspaces. "
            "Continue restores the earlier turns and their activity.")
    draw.text((lx, 272), body, font=font("regular", 22), fill=MUTED)

    # history screenshot slides in from the left
    hx = 100 - (1 - ease_out((t - 0.15) / 0.9)) * 140
    hy = 356
    hw, hh = paste_shot(img, "history.png", hx, hy, 720, radius=24)
    draw = ImageDraw.Draw(img)
    draw.text((hx + 4, hy + hh + 16), "Past Pi sessions for the current workspace", font=font("regular", 18), fill=MUTED)

    # resumed screenshot slides in from the right
    rx = 900 + (1 - ease_out((t - 0.75) / 0.9)) * 160
    ry = 440
    rw, rh = paste_shot(img, "hud-resumed.png", rx, ry, 900, radius=24)
    draw = ImageDraw.Draw(img)
    draw.text((rx + 4, ry + rh + 16), "Continued session with the earlier answer restored", font=font("regular", 18), fill=MUTED)

    # connector arrow
    if t > 1.4:
        ax = 100 + hw + 28
        ay = hy + 300
        draw.line([ax, ay, rx - 28, ay], fill=AMBER_LIGHT, width=4)
        draw.polygon([(rx - 24, ay), (rx - 42, ay - 12), (rx - 42, ay + 12)], fill=AMBER_LIGHT)
        draw.text((ax + 6, ay - 46), "Continue", font=font("bold", 20), fill=AMBER_LIGHT)
    return img


def settings_scene(t: float, ctx: dict) -> Image.Image:
    img = bg("main", glow_x=0.84, glow_y=0.14, strength=0.20).copy()
    draw = ImageDraw.Draw(img)
    draw_header(img, "04 · Settings")

    lx = 100
    spaced_text(draw, (lx, 196), "SETTINGS", font("bold", 20), AMBER_LIGHT, 3.6)
    draw.text((lx, 236), "Make it yours.", font=font("bold", 54), fill=INK)
    body = "Everything AskDroid needs lives in one small Settings window."
    for j, part in enumerate(wrap_px(draw, body, font("regular", 23), 700)):
        draw.text((lx, 320 + j * 34), part, font=font("regular", 23), fill=MUTED)

    items = [
        ("Engine", "Pi (the default) or Droid."),
        ("Model and reasoning", "Leave blank for the engine defaults."),
        ("Working folder", "Where the CLI runs. Use a dedicated folder."),
        ("Archive folder", "Completed answers rewrite one Markdown file."),
        ("Shield from screen captures", "Hides the HUD while an answer is running."),
        ("Launch at login", "Starts in the tray until the hotkey is pressed."),
    ]
    iy = 420
    for i, (head, desc) in enumerate(items):
        col = i % 2
        row = i // 2
        x = lx + col * 360
        y = iy + row * 146
        draw.rounded_rectangle([x, y + 2, x + 32, y + 34], radius=9, fill=PANEL, outline=AMBER, width=1)
        draw.ellipse([x + 11, y + 13, x + 21, y + 23], fill=AMBER)
        draw.text((x + 46, y - 2), head, font=font("bold", 22), fill=INK)
        for j, part in enumerate(wrap_px(draw, desc, font("regular", 18), 290)):
            draw.text((x + 46, y + 30 + j * 24), part, font=font("regular", 18), fill=MUTED)

    # settings screenshot rises in from below
    sy = 140 + (1 - ease_out((t - 0.25) / 0.9)) * 70
    sw = shot_scaled("hud-settings.png", 0, 840)
    paste_shot(img, "hud-settings.png", 1170, sy, sw.width, 840, radius=24)
    draw = ImageDraw.Draw(img)
    draw.text((1176, sy + 840 + 16), "Real Settings window  ·  stored in %APPDATA%\\AskDroid\\settings.json",
              font=font("regular", 16), fill=FAINT)
    return img


def outro_scene(t: float, ctx: dict) -> Image.Image:
    img = bg("outro", glow_x=0.5, glow_y=0.42, strength=0.28).copy()
    draw = ImageDraw.Draw(img)
    paste_icon(img, W / 2, 176, 108)
    draw = ImageDraw.Draw(img)
    title = "AskDroid for Windows"
    tf = font("bold", 74)
    tw = draw.textlength(title, font=tf)
    draw.text(((W - tw) / 2, 258), title, font=tf, fill=INK)
    tag = "One hotkey away from your Pi or Droid CLI."
    sf = font("semibold", 36)
    sw = draw.textlength(tag, font=sf)
    draw.text(((W - sw) / 2, 376), tag, font=sf, fill=(212, 208, 200))

    # download pill
    label = "Download AskDroid-win-x64.exe from Releases"
    bf = font("bold", 28)
    lw = draw.textlength(label, font=bf)
    pill_w = lw + 110
    px = (W - pill_w) / 2
    py = 486
    draw.rounded_rectangle([px, py, px + pill_w, py + 76], radius=38, fill=AMBER)
    draw.text((px + 44, py + 20), label, font=bf, fill=(28, 22, 12))
    url = "github.com/lsj5031/AskDroid-win/releases/latest"
    uf = font("mono", 26)
    uw = draw.textlength(url, font=uf)
    draw.text(((W - uw) / 2, 590), url, font=uf, fill=AMBER_LIGHT)

    site = "lsj5031.github.io/AskDroid-win"
    sf2 = font("semibold", 30)
    sw2 = draw.textlength(site, font=sf2)
    draw.text(((W - sw2) / 2, 652), site, font=sf2, fill=INK)
    small = "MIT license  ·  Windows 10 2004+  ·  .NET 10 Desktop Runtime  ·  Pi or Droid CLI required"
    sf3 = font("regular", 21)
    sw3 = draw.textlength(small, font=sf3)
    draw.text(((W - sw3) / 2, 728), small, font=sf3, fill=MUTED)
    also = "On a Mac? AskDroid: github.com/lsj5031/AskDroid"
    sf4 = font("regular", 21)
    sw4 = draw.textlength(also, font=sf4)
    draw.text(((W - sw4) / 2, 772), also, font=sf4, fill=FAINT)
    return img


SCENE_FUNCS = {
    "intro": intro_scene,
    "hotkey": hotkey_scene,
    "answer": answer_scene,
    "history": history_scene,
    "settings": settings_scene,
    "outro": outro_scene,
}


def render_frame(t: float, ctx: dict) -> Image.Image:
    starts: list[tuple[str, float, float]] = []
    acc = 0.0
    for name, dur in SCENES:
        starts.append((name, acc, acc + dur))
        acc += dur
    for i, (name, s, e) in enumerate(starts):
        if s <= t < e or (i == len(starts) - 1 and t >= e):
            local = t - s
            img = SCENE_FUNCS[name](local, ctx)
            if i > 0 and local < FADE:
                prev_name, ps, pe = starts[i - 1]
                prev = SCENE_FUNCS[prev_name](pe - ps, ctx)
                img = Image.blend(prev, img, ease_out(local / FADE))
            return img
    return SCENE_FUNCS["intro"](0.0, ctx)


# --------------------------------------------------------------------------- encoding


def render_gif(mp4: Path, gif: Path, width: int = 720, fps: int = 10) -> None:
    vf = (f"fps={fps},scale={width}:-1:flags=lanczos,split[a][b];"
          "[a]palettegen=max_colors=128[p];[b][p]paletteuse=dither=bayer")
    run = subprocess.run(["ffmpeg", "-y", "-v", "error", "-i", str(mp4), "-vf", vf, "-loop", "0", str(gif)])
    if run.returncode != 0:
        raise SystemExit("[promo] gif encode failed")


def encode(out_dir: Path, stills: bool) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    mp4 = out_dir / "askdroid-win-promo.mp4"
    webm = out_dir / "askdroid-win-promo.webm"
    poster = out_dir / "askdroid-win-promo-poster.png"
    gif = out_dir / "askdroid-win-promo.gif"

    ctx: dict = {}
    total_frames = int(round(TOTAL * FPS))
    common_in = ["-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{W}x{H}", "-r", str(FPS), "-i", "-"]
    mp4_proc = subprocess.Popen(
        ["ffmpeg", "-y", "-v", "error", *common_in, "-an", "-c:v", "libx264", "-preset", "slow", "-crf", "20",
         "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(mp4)],
        stdin=subprocess.PIPE,
    )
    webm_proc = subprocess.Popen(
        ["ffmpeg", "-y", "-v", "error", *common_in, "-an", "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", "34",
         "-deadline", "good", "-cpu-used", "2", "-row-mt", "1", "-pix_fmt", "yuv420p", str(webm)],
        stdin=subprocess.PIPE,
    )
    assert mp4_proc.stdin is not None and webm_proc.stdin is not None
    s_hotkey = DUR_INTRO
    s_answer = s_hotkey + DUR_HOTKEY
    s_history = s_answer + DUR_ANSWER
    s_settings = s_history + DUR_HISTORY
    poster_t = s_answer + 3.4
    still_times = {
        "poster": poster_t,
        "intro": 1.8,
        "hotkey": s_hotkey + 4.2,
        "answer": poster_t,
        "history": s_history + 4.4,
        "settings": s_settings + 4.0,
        "outro": TOTAL - 1.6,
    }
    still_dir = ROOT / "out" / "promo" / "stills" if stills else None
    if still_dir:
        still_dir.mkdir(parents=True, exist_ok=True)
    for i in range(total_frames):
        t = i / FPS
        frame = render_frame(t, ctx)
        raw = frame.tobytes()
        mp4_proc.stdin.write(raw)
        webm_proc.stdin.write(raw)
        if still_dir:
            for name, st in still_times.items():
                if abs(t - st) <= 0.5 / FPS:
                    frame.save(still_dir / f"{name}.png")
        if i == int(round(poster_t * FPS)):
            frame.save(poster)
        if i % 90 == 0:
            print(f"[promo] frame {i}/{total_frames}", flush=True)
    mp4_proc.stdin.close()
    webm_proc.stdin.close()
    if mp4_proc.wait() != 0:
        raise SystemExit("[promo] mp4 encode failed")
    if webm_proc.wait() != 0:
        raise SystemExit("[promo] webm encode failed")
    print("[promo] encoding gif", flush=True)
    render_gif(mp4, gif)
    print(f"[promo] wrote {mp4.name} ({mp4.stat().st_size / 1e6:.1f} MB), "
          f"{webm.name} ({webm.stat().st_size / 1e6:.1f} MB), "
          f"{gif.name} ({gif.stat().st_size / 1e6:.1f} MB), {poster.name}", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--out-dir", default=str(OUT_MEDIA))
    parser.add_argument("--stills", action="store_true", help="also write key frames to out/promo/stills")
    args = parser.parse_args()

    if shutil.which("ffmpeg") is None:
        print("[promo] missing ffmpeg on PATH", file=sys.stderr)
        return 1
    for name in ("hud-idle.png", "hud-answer.png", "history.png", "hud-resumed.png", "hud-settings.png"):
        if not (SHOTS / name).exists():
            print(f"[promo] missing screenshot: {name}", file=sys.stderr)
            return 1
    encode(Path(args.out_dir), args.stills)
    print(f"[promo] total duration {TOTAL:.1f}s at {W}x{H}, {FPS} fps", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
