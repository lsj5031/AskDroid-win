# AskDroid (Windows) — UI/UX review and remediation

**Scope:** every window and reachable visual state in the app, in both palettes.
**Date:** 22 October 2026 · **Build:** 0.3.0 (`main` @ `2c16c08` + review fixes)
**Artifacts:** [contact-sheet.png](contact-sheet.png) (all states on one sheet) · [gallery.md](gallery.md) (all shots) · [audit.md](audit.md) (raw checks) · [layout.json](layout.json) (per-element geometry)

The first-pass UI fixes are summarized below, with remaining limitations called out.
Current performance numbers come from the regenerated `audit.md`; historical baselines
are retained for context, not as a controlled before/after benchmark. Streaming cost
still grows with answer length and is not resolved.

## How the screenshots were produced

The app is WPF, so every surface can be rendered without a monitor: the harness in
`tools/Screenshots` instantiates the real `HudWindow`, `PillWindow`, `SettingsWindow`
and `SessionHistoryWindow`, drives them into each state through the same render methods
the runtime uses (`RenderTranscript`, `SettleAnswerDocument`, `SetStatus`, `ShowState`, …),
lays them out at their real window sizes, and renders the visual tree with
`RenderTargetBitmap`. Drop shadows are padded, transparent pixels are composited over a
desktop-tone backdrop, and PNGs are written at 96 DPI (plus one 150% frame and one
short-screen frame). A plain WPF `Application` loads the shared `AppResources.xaml`;
production startup, global hotkeys, tray icons and single-instance signaling are not run.

```bash
dotnet run -c Release --project tools/Screenshots
# → artifacts/ui-screens/*.png, gallery.md, audit.md, layout.json, contact-sheet.png
```

Each capture is audited automatically:

| Check | Method |
| --- | --- |
| Text contrast | Rendered foreground composited over the effective background, including inherited opacity; WCAG 2.x relative luminance |
| Hit targets | Rendered bounds of every control (WCAG 2.5.8 suggests 24×24 CSS px) |
| Truncation | Untrimmed `TextBlock` measurement at the available wrapping width, checked against visible width and height (including layout clips) |
| Clipping / overflow | `LayoutInformation` clip plus frame-bounds comparison, excluding scroll content |
| Performance | Five-run median for Markdown settle; single transcript probes; streaming batch totals and mean per append including dispatcher work |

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
| Streaming append at 21.6 KB (24 chars) | **15.02 ms** (historical baseline) | **14.11 ms** including dispatcher work; still grows with length |
| Cached transcript rerender, 30 expanded turns | 174–199 ms | **13.90 ms** |
| Pill severity | text only | **dot + failure colour** |

---

## Findings and fixes

### 1. Streaming cost grows with answer length — unresolved

`AppendAnswerText` forced `UpdateLayout()` + `ScrollToEnd()` on every delta while the
reader was at the bottom, so cost tracked the whole document.

**Change:** auto-scroll is now coalesced into one dispatcher pass
(`RequestScrollToBottom`, `HudWindow.xaml.cs`); appends only append. `SettleAnswerDocument`
uses the same path. This removes forced synchronous layout from the append call, but
does not remove deferred layout cost. The harness pumps the dispatcher after every
flush so that work is included in the timing.

| Appending 24 chars | Historical baseline | Current mean including dispatcher work |
| --- | ---: | ---: |
| Answer at 7.2 KB | 4.29 ms | 4.21 ms |
| Answer at 14.4 KB | 9.95 ms | 9.15 ms |
| Answer at 21.6 KB | 15.02 ms | 14.11 ms |

The earlier 0.05/0.08/0.15 ms figures omitted deferred work and must not be used as
evidence of a fix. The previous committed pumped audit measured 11.11/19.01/28.67 ms,
but that harness also ran production startup. The isolated rerun above replaces both
sets of results. Neither supports claiming the growth problem is fixed.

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
Long error statuses in `hud-stress` still exceed two lines; both palettes now correctly
report `StatusTextBlock` as truncated, with the full message available in its tooltip.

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

The parse itself is still ~42 ms at 50 KB (WPF `FlowDocument` construction cannot move
off the UI thread), so a very long answer still pays one deferred hitch. Small and medium
answers (1 KB / 10 KB probes) settle synchronously at 0.62 / 6.46 ms.

### 10. Transcript rebuilds cost ~250 ms with expanded turns — fixed

**Change:** `RenderTranscript` now caches one header/details pair per turn and only builds
new turns. Expanding or collapsing a turn toggles its details panel instead of rebuilding
the list; details are still built lazily on first expansion.

| Probe | Before | After |
| --- | ---: | ---: |
| 30 expanded turns, full rebuild | 174–199 ms | 13.90 ms (cached, including layout) |
| Expand/collapse click | rebuilt everything | toggles cached details; layout cost not measured separately |

The first build of 30 already-expanded turns takes 34.01 ms to construct and 169.50 ms
including layout. Lazy expansion distributes that work; per-click cost was not measured.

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

Measured on this machine. Markdown timings are medians of five runs; transcript
probes are single runs. Streaming totals include dispatcher work, with 300 appends
per batch. Full table in `audit.md`.

| Probe | Result |
| --- | ---: |
| Markdown parse — 1 KB / 10 KB / 50 KB | 0.62 / 6.46 / 41.87 ms |
| Transcript rebuild — 10 past turns (+layout) | 5.15 ms |
| Transcript rebuild — 30 past turns (+layout) | 9.91 ms |
| Transcript rebuild — 30 expanded, first build (+layout) | 169.50 ms |
| Transcript rebuild — 30 expanded, cached (+layout) | 13.90 ms |
| Streaming append ×300 (7.2 / 14.4 / 21.6 KB) | 1263.1 / 2744.2 / 4232.9 ms total |
| 300 appends with the reader scrolled away (control) | 5799.6 ms (19.33 ms each) |

## What still has limits

- **Streaming remains length-dependent:** the measured mean reaches 14.11 ms per
  append in the third batch. The scrolled-away control is also expensive and runs
  against a still-longer answer, so it is not an equal-length auto-scroll comparison.
- **Long status messages** still ellipsize after two lines; the audit now detects this.
- **Very long answers** (>16 KB) still spend ~42 ms at 50 KB constructing the formatted document,
  deferred until after the completion frame. Eliminating it would require an incremental
  document builder.
- **First expansion** of a turn builds its answer document; the one-time cost
  for 30 pre-expanded turns is ~170 ms including layout.
- **30-turn collapsed rebuild** on each turn completion is ~10 ms, but it is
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
- `dotnet test AskDroid.Tests/AskDroid.Tests.csproj -c Release` — **198/198 pass**,
  including regression cases for clipboard fences, WCAG thresholds and wrapped-text clipping.
- Harness re-run: 54 captures, all non-empty; `audit.md` shows 0 contrast failures, 0 tiny
  targets, 0 elements outside the frame, and 8 truncated text elements (including the
  two stress-status labels that the previous audit missed).
