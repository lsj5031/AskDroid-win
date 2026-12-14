# Screenshots

## Product screenshots

These are the pictures the README uses. `tools/screenshots.ps1` takes them from
the real window: it starts the app, finds its windows by process id, sets a fixed
size, waits for two identical frames, and captures with `PrintWindow`.

| File | Shows |
| --- | --- |
| `hud-answer.png` | A question and a finished Pi answer with a Markdown table |
| `hud-idle.png` | A fresh window before the first question |
| `history.png` | Session history for the current workspace |
| `hud-resumed.png` | A resumed session with its earlier turn restored |
| `hud-settings.png` | The Settings window |

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\screenshots.ps1 -Engine pi
```

The script uses `D:\AskDroid-demo` as the working directory so no personal paths
or private conversations appear in the pictures. Answers go to
`D:\AskDroid-demo\answers`, a folder the run owns and removes whole, so
`%APPDATA%\AskDroid\answers` is never written and never cleaned. Your own
`settings.json` and window position are put back when it finishes. Each shot
comes from the window itself: if Windows cannot render a window that way, the
shot is skipped and reported, and nothing is copied from the desktop. The
captures are at 200% display scaling, so text stays sharp when the README
scales the image down.

## Window edge captures

Evidence for the fix to the grey halo around the floating windows (HUD, pill,
Settings, Session history). The halo was the shared `DropShadowEffect` on the
panel: it was larger than the window's transparent margin, so it was cut off at
the window bounds and read as a smudge with a hard outer edge.

## How these were made

`tools/EdgeProbe` hosts the real `HudWindow`, puts a solid backdrop window behind
it, captures the screen with `BitBlt`, saves the PNG, then measures the pixels
outside the panel on all four sides at the middle of each edge. It runs each
state over a light (`#ECEFF3`) and a dark (`#141618`) backdrop.

```powershell
dotnet run -c Release --project tools\EdgeProbe -- before
dotnet run -c Release --project tools\EdgeProbe -- after
```

Numbers below are on this machine at 200% display scaling, so 1 DIP is 2 device
pixels: the panel sits 24 px (12 DIP) inside the window on every side. `delta` is
the luminance difference from the backdrop, in 0-255 units; `0` means the panel
edge has ended.

## Before

| Side | delta at panel edge | falls to 0 at | at the window edge (24 px out) |
| --- | ---: | ---: | ---: |
| Left | -40.1 | never (cut at 24 px) | -8.1 |
| Right | -40.1 | never (cut at 24 px) | -8.1 |
| Top | -16.0 | 24 px | -1.0 |
| Bottom | -29.9 (peak -66.9 one pixel out) | never (cut at 24 px) | -28.1 |

Three problems in one picture: the sides were 2.5x darker than the top, the
bottom was darkest, and every side was still painting when the window ended, so
the halo stopped on a hard line.

## After

One symmetric shadow (`ShadowDepth=0`) that has faded out well inside the
margin, plus a 1 px hairline border.

| Side | delta at panel edge | falls to 0 at | at the window edge (24 px out) |
| --- | ---: | ---: | ---: |
| Left | -14.0 | 9 px | 0.0 |
| Right | -14.0 | 9 px | 0.0 |
| Top | -14.0 | 10 px | 0.0 |
| Bottom | -26.0 (peak; -13.0 one pixel out) | 10 px | 0.0 |

All four sides now reach zero with at least 14 px of clean transparent margin
left over, so nothing touches the window edge. The bottom keeps a single device
pixel of extra darkness from the panel's own antialiased bottom edge.

Over the dark backdrop the shadow is invisible by design (a black shadow on
black), and the measurement shows no halo either: -1.0 at the edge on left,
right and top, settling to 0 within 4 px. Before the fix it was -3.8 to -6.1 and
still going at the window edge. The hairline border carries the edge there.

Full-width (maximized) captures show the same symmetric falloff.

## Files

| File | State |
| --- | --- |
| `edge-before-hud-default.png` | default size, light backdrop, before |
| `edge-before-hud-default-dark.png` | default size, dark backdrop, before |
| `edge-before-hud-maximized.png` | full width, light backdrop, before |
| `edge-before-hud-maximized-dark.png` | full width, dark backdrop, before |
| `edge-after-hud-default.png` | default size, light backdrop, after |
| `edge-after-hud-default-dark.png` | default size, dark backdrop, after |
| `edge-after-hud-maximized.png` | full width, light backdrop, after |
| `edge-after-hud-maximized-dark.png` | full width, dark backdrop, after |

Each PNG includes 24 px of backdrop around the window so the outside of the
window edge is visible as well.
