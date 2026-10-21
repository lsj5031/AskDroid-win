# AskDroid (Windows) — UI/UX review and remediation

**Scope:** every window and reachable visual state in the app, in both palettes.
**Date:** 21 October 2026 · **Build:** 0.3.0 (`main` @ `e821ce0` + this change)
**Artifacts:** [contact-sheet.png](contact-sheet.png) (all states on one sheet) · [gallery.md](gallery.md) (all shots) · [audit.md](audit.md) (raw checks) · [layout.json](layout.json) (per-element geometry)

All 13 issues from the first pass are fixed in this change. Every number below was
re-measured from an identical harness run against the updated app.

## How the screenshots were produced

The app is WPF, so every surface can be rendered without a monitor: the harness in
`tools/Screenshots` instantiates the real `HudWindow`, `PillWindow`, `SettingsWindow`
and `SessionHistoryWindow`, drives them into each state through the same render methods
the runtime uses (`RenderTranscript`, `SettleAnswerDocument`, `SetStatus`, `ShowState`, …),
lays them out at their real window sizes, and renders the visual tree with
`RenderTargetBitmap`. Drop shadows are padded, transparent pixels are composited over a
desktop-tone backdrop, and PNGs are written at 96 DPI (plus one 150% frame and one
short-screen frame).

```bash
dotnet run -c Release --project tools/Screenshots
# → artifacts/ui-screens/*.png, gallery.md, audit.md, layout.json, contact-sheet.png
```

Each capture is audited automatically:

| Check | Method |
| --- | --- |
| Text contrast | Rendered foreground composited over the effective background, including inherited opacity; WCAG 2.x relative luminance |
| Hit targets | Rendered bounds of every control (WCAG 2.5.8 suggests 24×24 CSS px) |
| Truncation | `FormattedText` width vs actual box width, per `TextBlock` |
| Clipping / overflow | `LayoutInformation` clip plus frame-bounds comparison, excluding scroll content |
| Performance | Median timings for Markdown settle, transcript rebuild and streamed appends |

54 captures cover 28 states (HUD 15, Pill 4, Settings 4, Session history 5): 26 of them
in both light and dark, plus a 150% frame and a short-screen frame. Tray menus, native
file pickers, `MessageBox` windows and ComboBox popups are OS-owned and remain out of
scope.

> **Method limitation:** this environment has no human eye on a monitor. Findings come
> from measured geometry, computed colour ratios, pixel coverage and the code paths that
> produce each state. The images are included so the visual read can be confirmed.

---

## Before / after

| Measure | Before | After |
| --- | ---: | ---: |
| Enabled-text AA failures (all captures) | 7 | **0** |
| Light error text on the error chip | 4.19:1 | **5.32:1** |
| Error text inside the answer field | 4.48:1 | **5.69:1** |
| Selected-row secondary text | 4.11:1 | **5.32:1** |
| Unavailable-row metadata | 2.00:1 | **7.01:1** (reason line 6.53:1) |
| Controls below 24×24 DIP | 5 kinds (15 DIP check rows, 4 DIP scroll buttons) | **0** |
| Settings → Behaviour toggles (Pi) | y 717–767, hidden below the fold | **y 333–409, visible** |
| Settings → Behaviour toggles (Droid) | hidden | **y 386–462, visible** |
| HUD status width with post-run actions + context | 178 DIP (ellipsized) | **262 DIP (full text)** |
| HUD height on a short work area | 605 DIP, could overflow | **capped, 464 DIP test frame** |
| Streaming append at 21.6 KB (24 chars) | **15.02 ms** | **0.12–0.15 ms** |
| Cached transcript rerender, 30 expanded turns | 174–199 ms | **14.8–15.5 ms** |
| Pill severity | text only | **dot + failure colour** |

---

## Findings and fixes

### 1. Streaming got quadratically slower as answers grew — fixed

`AppendAnswerText` forced `UpdateLayout()` + `ScrollToEnd()` on every delta while the
reader was at the bottom, so cost tracked the whole document.

**Change:** auto-scroll is now coalesced into one dispatcher pass
(`RequestScrollToBottom`, `HudWindow.xaml.cs`); appends only append. `SettleAnswerDocument`
uses the same path. Auto-scroll still happens ~30×/s, but layout runs once per frame
instead of once per delta.

| Appending 24 chars | Before | After |
| --- | ---: | ---: |
| Answer at 7.2 KB | 4.29 ms | 0.05 ms |
| Answer at 14.4 KB | 9.95 ms | 0.08 ms |
| Answer at 21.6 KB | 15.02 ms | 0.15 ms |

### 2. Settings hid the entire Behaviour section — fixed

**Change:** the three toggles moved above Paths (they are high-frequency; path fields are
configure-once), the Model/Reasoning fields share one row, and vertical rhythm was
tightened (section gaps, label gaps, field gaps, title/footer padding). Settings now
sizes to **712 DIP** for Pi (no scrolling) and 760 for Droid with only Paths at the fold.

### 3. Light-theme errors failed AA — fixed

**Change:** `ErrorBrush` light palette `#C9363E` → `#B4232B` (top-level and
`LightPalette`). Dark palette unchanged. Chip and banner both clear 4.5:1 with margin.

### 4. Completion metrics were truncated — fixed

**Change:** context usage moved from the status bar to the header beside the engine label
(freeing ~90 DIP), the status text now wraps to two lines (`MaxHeight=32`) and every
status has a tooltip — not just errors. Status width in the transcript state went from
178 to **262 DIP**; "Done in 6.4s · 812 in · 214 out · Saved" now fits on one line.

### 5. Selected session metadata was 4.11:1 — fixed

**Change:** new `RowSecondaryBrush` (`#4C5A6E` light, `#AFB3B5` dark) for the secondary
lines of session rows. On the selection tint that is **5.32:1**; on plain white 7.01:1.

### 6. Unavailable rows hid the reason — fixed

**Change:** removed the 0.48 opacity trigger. Unavailable titles are explicitly dimmed via
a data trigger, metadata keeps full contrast, and each row shows
**"Workspace no longer available"** in the error colour (6.53:1). The list item exposes
this through `AvailabilityLine` (covered by a new unit test).

### 7. Footer workspace path was unreadably ellipsized — fixed

**Change:** the footer now shows the leaf folder ("Continue in askdroid-workspace") with
the full path in the tooltip. No truncation remains.

### 8. The HUD could exceed a short screen — fixed

**Change:** the window height is clamped to the monitor work area (constructor and
`PositionForOpen`, both in DIPs via `GetDpiForWindow`). The answer region is a star row,
so it shrinks first. A new `hud-short-screen` capture (464 DIP work area) shows status,
Copy/Open file and the composer fully inside the frame; the audit reports no element
outside the frame.

### 9. Large Markdown settles blocked the completion frame — mitigated

**Change:** the inline parser has a fast path for prose without `*` or `` ` ``, and
settles above 16 KB are deferred to `DispatcherPriority.Background` with a version guard,
so Copy/Open file and the status paint before the document swap.

The parse itself is still ~51 ms at 50 KB (WPF `FlowDocument` construction cannot move
off the UI thread), so a very long answer still pays one deferred hitch. Small and medium
answers (≤16 KB) settle synchronously at 0.7–7 ms.

### 10. Transcript rebuilds cost ~250 ms with expanded turns — fixed

**Change:** `RenderTranscript` now caches one header/details pair per turn and only builds
new turns. Expanding or collapsing a turn toggles its details panel instead of rebuilding
the list; details are still built lazily on first expansion.

| Probe | Before | After |
| --- | ---: | ---: |
| 30 expanded turns, full rebuild | 174–199 ms | 14.8–15.5 ms (cached) |
| Expand/collapse click | rebuilt everything | ~0 (toggle only) |

The first build of 30 already-expanded turns remains ~178 ms; that cost is now spread
across 30 individual expansions (~6 ms each).

### 11. Hit targets and scrollbar — fixed

**Change:** `CheckStyle` gets `MinHeight=24` plus padding (rows were 15 DIP; now 24).
Scrollbars widened 8 → 12 DIP with hover and drag states on the thumb. The audit now
reports **no control below 24×24**.

### 12. The pill encoded status only in words — fixed

**Change:** the pill gained a 7 DIP dot: green while running, neutral when done, amber when
interrupted, red on failure; failure text also uses `ErrorBrush`. Pixel checks confirm
`#2E7D4F`, `#5B6B82`, `#F59E0B`, `#B4232B` (and `#FF817A` in dark).

### 13. Polish — fixed

- Idle placeholder shortened from a full sentence to "Answers appear here."
- Copy button and session title now have tooltips.
- Session metadata raised from 10 to 11 DIP (summary, workspace, activity, reason).
- Empty history state offers **"Search other workspaces"**, which enables the scope
  checkbox and reloads.

---

## Performance after the changes

Measured on this machine, median of five runs. Full table in `audit.md`.

| Probe | Result |
| --- | ---: |
| Markdown parse — 1 KB / 10 KB / 50 KB | 0.7–1.2 / 6.7–10 / 46–61 ms |
| Transcript rebuild — 10 past turns (+layout) | 5.5–6.2 ms |
| Transcript rebuild — 30 past turns (+layout) | 9.5–15.3 ms |
| Transcript rebuild — 30 expanded, first build | 178–183 ms |
| Transcript rebuild — 30 expanded, cached | 14.8–15.5 ms |
| Streaming append ×300 (7.2 → 21.6 KB) | 14.6 → 45.4 ms total |
| 300 appends with the reader scrolled away (control) | 28.9 ms |

## What still has limits

- **Very long answers** (>16 KB) still spend ~50 ms constructing the formatted document,
  deferred until after the completion frame. Eliminating it would require an incremental
  document builder.
- **First expansion** of a turn builds its answer document (~6 ms each); the one-time cost
  for 30 pre-expanded turns is ~178 ms.
- **30-turn collapsed rebuild** on each turn completion is ~11 ms — acceptable, but it is
  still O(turns) per completion.
- **Not captured:** tray context menu, native file pickers, `MessageBox`, ComboBox popups,
  and hover/pressed/focus visuals (style-defined, not photographed).
- **No vision pass:** colour and geometry are measured, not judged; use `gallery.md` to
  confirm the visual read.

## What was good and remains good

- Body text 14.23:1 light / 13.67:1 dark; secondary text 5.06:1 / 7.37:1.
- Both palettes are structurally identical — no layout shift between themes.
- No hard-clipped glyphs; every remaining ellipsis is intentional and tooltipped.
- No element paints outside its window in any capture.
- Complete state coverage: streaming, queued, failed, interrupted, not-saved, resumed,
  session-break, plus loading/empty/error/retry in history.
- Reduced motion respected in entrance, pulse, nudge and pill animation.

## Verification

- `dotnet build -c Release` — 0 warnings, 0 errors.
- `dotnet test AskDroid.Tests -c Release` — **176/176 pass** (2 tests added for the plain-text
  fast path and the unavailable-session reason).
- Harness re-run: 54 captures, all non-empty; `audit.md` shows 0 contrast failures, 0 tiny
  targets, 0 elements outside the frame.
