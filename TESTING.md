# AskDroid (Windows) — Test & Verify Guide

Everything a reviewer needs to confirm the port works: build it, verify a protocol,
then walk the UI. Work top to bottom — the
early checks are cheap and isolate failures in later ones.

## 0. Prerequisites

- Windows 10 2004+ (for `WDA_EXCLUDEFROMCAPTURE`; older builds skip the shield gracefully)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`dotnet --version` ≥ 10)
- Pi or Droid CLI installed and signed in (test both for full parity)
- Know which account/credits the test runs bill — the probe and any real question make small model calls

## 1. Build

```powershell
cd T:\playground\AskDroid          # (or wherever your clone lives)
dotnet build -c Release
```

Expected: **0 errors, 0 warnings**. A warning here is a regression — file it, don't ignore it.

## 1b. Automated tests

```powershell
dotnet test AskDroid.Tests/AskDroid.Tests.csproj -c Release
```

Expected: all green. These cover both protocol parsers, persistent `.cmd` process
reuse, living archive persistence, queue/image state, `BinaryDiscovery`, image
limits, cancellation guards, hotkey replacement, attachment versioning, shield
policy, and streamed delta batching. The fake Pi process makes no model calls. They
are a fast first gate; anything they cover does not need re-checking by hand
unless the test itself changes.

The same Release build and test commands run on every push and pull request
through `.github/workflows/ci.yml`.

## 1c. UI screenshot review

The screenshot harness renders every window and state offscreen (light and dark) and
writes PNGs plus an automated audit. It needs no engine, no visible window and no
signed-in CLI:

```powershell
dotnet run -c Release --project tools\Screenshots
```

Output lands in `artifacts\ui-screens\`: `gallery.md` (every shot), `audit.md` (WCAG
contrast, hit-target size, truncation, clipping and rendering timings) and
`layout.json` (per-element geometry). Re-run it after UI changes and compare.

## 1d. Window edge check

The HUD is a frameless, transparent window, so a panel shadow paints into the
transparent margin between the panel and the window bounds. The offscreen harness
pads that margin, so it cannot show a shadow that gets cut off at the window edge.
`tools\EdgeProbe` photographs the real window over a light and a dark backdrop and
prints the luminance falloff outside the panel on all four sides. Every side must
reach the backdrop value before the window edge, and all four must be equal:

```powershell
dotnet run -c Release --project tools\EdgeProbe -- check
```

Captures go to `docs\screenshots\`. The before and after numbers are recorded in
`docs\screenshots\README.md`.

## 2. Verify the Droid protocol (no UI)

`scripts/probe-protocol.ps1` performs the exact JSON-RPC exchange the engine sends
(`initialize_session` → `add_user_message` → notifications → `agent_turn_completed`).

**a) Handshake only — free, no model call:**

```powershell
pwsh -NoProfile -File scripts\probe-protocol.ps1
```

Expected: `initialize_session ok: {"sessionId":…,"settings":{"modelId":…}}` then `handshake ok`.

**b) Full turn — one small model call:**

```powershell
pwsh -NoProfile -File scripts\probe-protocol.ps1 -Prompt "Reply with exactly the word OK."
```

Expected, in order:

- `turn_completed: durationMs=… tokens={"inputTokens":…,"outputTokens":…}`
- `events: … assistant_text_delta=… agent_turn_completed=1 …` (a few `droid_working_state_changed`, `session_token_usage_changed` events)
- `answer: OK` (or a close variant — it's a model)

**c) Image support — the headline parity feature:**

```powershell
pwsh -NoProfile -File scripts\probe-protocol.ps1 -Prompt "What single color fills the attached image? Answer with one word." -WithImage
```

Expected: `answer: Red` — the probe sends a 32×32 red PNG (`scripts\probe-image.png`) as base64.
**If the answer names the color, images genuinely reach the model.** A refusal like
"I don't see an image" means the `images` param shape broke — investigate before anything else.

If (b) or (c) fails, everything below will fail for the same reason; the probe's
`stderr:` output is the first place to look (auth errors show up there).

## 3. Publish and launch

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
Start-Process dist\AskDroid.exe
```

Expected: exe icon shows the AskDroid mark in Explorer/taskbar; a light HUD drops in
from top-center; the tray shows the AskDroid icon (not the generic app icon).

## 4. Core flow (manual, ~5 minutes)

| # | Action | Expected |
|---|--------|----------|
| 1 | Press **Ctrl+Alt+D** from any app | HUD appears, composer focused |
| 2 | Press it again (HUD focused) | HUD hides; repeat to bring back |
| 3 | Select Pi, type "What is 2+2? One character." → **Ctrl+Enter** | Status cycles through Pi activity labels, elapsed timer ticks, token usage appears when available |
| 4 | Watch the answer area | Markdown formatting renders while the answer streams; text should *grow mid-word*, not arrive line by line |
| 5 | On completion | **Copy** and **Open file** buttons appear; status reads `Done in Ns · N in · N out · saved` |
| 6 | Click **Copy** | Clipboard holds the full answer |
| 7 | Click **Open file** | The archive contains engine/model metadata and `## Turn 1` |
| 8 | Ask a follow-up | The prior turn collapses into the transcript; the answer uses prior context; the same Markdown file now contains `## Turn 2` |
| 9 | Start a slow question, then click **Cancel** | Status reads `Interrupted`; ask another question and verify the same engine session remains usable |
| 10 | While Pi streams, type a message and click **Steer** | A steering acknowledgement appears and Pi incorporates the message into the live turn |
| 11 | While either engine streams, click **Queue** | The message appears as queued and auto-sends as the next turn, including an attached image |

## 5. Images through the UI

| # | Action | Expected |
|---|--------|----------|
| 1 | Click **Attach** and choose an image, or screenshot something (**Win+Shift+S**) → **Ctrl+V** in composer | Status briefly reads "Attaching image…" then a thumbnail preview with a × button appears |
| 2 | Ctrl+Enter: "What single color fills this image? One word." | Answer names the color — same proof as probe 2c, but through paste |
| 3 | Open the archived `.md` | References a sibling `droid-<date>-1.png` that exists and matches the pasted image |
| 4 | Drag-drop a `.png`/`.jpg` file onto the HUD | Preview appears; source file is not locked (delete it while the preview shows); the UI never freezes during load |
| 5 | Drag-drop a `.txt` file | Status shows "That file is not a supported image", no crash |
| 6 | Drag-drop an image larger than 12 MB, 8192 px on either side, or 24 megapixels decoded | Status identifies the `12 MB / 24 MP limit`, no freeze or OOM |
| 7 | Click the × on the preview | Preview clears; asking without text nudges the composer instead of running |

## 6. Pill mode (Esc mid-run)

1. Start a slow question ("Explain quicksort in detail"), press **Esc** while it streams.
2. Expected: HUD hides, a compact pill sits top-center showing `Thinking… · Ns`; **the run keeps going** (pill timer keeps ticking).
3. Click the pill → HUD reopens with the answer streamed so far.
4. After completion with the pill still up, it reads `Done · Ns`.

## 7. Settings (gear in the status bar, or tray right-click)

- **Hotkey capture**: click the field, press e.g. `Ctrl+Alt+K` → Save → new combo works globally. Try a combo another app owns (e.g. `Ctrl+C`-like globals such as `Win+R` won't register) → the app warns instead of going hotkey-dead.
- **Engine**: Pi is the default. Switch to Droid → the live session and transcript clear; the next turn starts with Droid.
- **Paths**: blank finds `.exe`/`.cmd`/`.bat` on PATH, npm, mise, and local-bin locations. A bogus override produces the selected-engine recovery message.
- **Working directory**: point it at an empty folder, ask "create a file named hello.txt" → the file appears in that folder, not anywhere else.
- **Model / Reasoning / Autonomy**: Pi exposes the full reasoning set; Droid exposes Low/Medium/High and enables autonomy. Droid read-only must not create files.
- **Archive folder**: point somewhere else → new answers land there.
- **Shield**: enable, start a run, **Win+Shift+S** → the HUD/pill must be absent from the capture. (Shield applies during a run.)
- **Launch at login**: enable, then run `Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run | Select AskDroid` → value is `"<exe path>" /hidden`.

## 8. Launch-at-login behavior

```powershell
Start-Process dist\AskDroid.exe -ArgumentList '/hidden'
```

Expected: **no window appears**; the process is alive (Task Manager), the tray icon is
present, and Ctrl+Alt+D reveals the HUD. This is what a login launch does.

## 9. Robustness / regressions

- **Single instance**: launch a second copy while one runs → "AskDroid is already running." dialog, first instance unaffected.
- **Auth broken** (temporarily `Remove-Item Env:FACTORY_API_KEY` in a shell that then launches the exe): status should report the sign-in hint, not a silent hang.
- **Crash log**: `%APPDATA%\AskDroid\crash.log` stays empty (or absent) across the whole session. Any content is a bug — include the file in the report.
- **FailFast crashes bypass the log**: some WPF internals call `Environment.FailFast`, which terminates the process before any managed exception handler can run. `crash.log` therefore stays empty even though the app crashed — the Nov 2026 spell-checker crash is the example. When AskDroid vanishes with no log entry, open **Event Viewer → Windows Logs → Application** and look for an `Application Error` or `.NET Runtime` entry (faulting module often `WindowsBase.dll`, exception code `0x80131623`), or the matching `AppCrash_AskDroid.exe_*` folder under `C:\ProgramData\Microsoft\Windows\WER\ReportArchive`. An empty `crash.log` alone does not prove a clean run.
- **Settings persistence**: toggle everything, Save, quit, relaunch → all values round-trip via `%APPDATA%\AskDroid\settings.json`.
- **Reduced motion**: with Windows animation effects off, entrance/pulse animations are skipped — no broken half-states.
- **High-DPI**: at 150%+ scaling the HUD stays top-center and sharp; the tray icon uses the 32px frame (no blur).
- **Markdown and activity**: headings, emphasis, lists, inline/code blocks, thinking text, and tool output are rendered or shown in their dedicated surfaces rather than as raw protocol text.

## 10. Known limitations (expected, not bugs)

- One image per question (original supports several) — protocol layer is list-ready.
- Streaming deltas are coalesced and rendered at most about 30 times per second; very long answers still share one `TextBlock`.
- Autonomy defaults to **high** like the original — runs are scoped to the sandboxed working directory, but that's a deliberate product decision to be aware of.

## Reporting

For any failure, attach: the step number, `%APPDATA%\AskDroid\crash.log` if non-empty,
`%APPDATA%\AskDroid\settings.json` (it contains no secrets), and the probe output if step 2 failed.
If the app crashed but `crash.log` is empty, attach the Event Viewer `Application Error` /`.NET Runtime`
entry or the WER `AppCrash_AskDroid.exe_*` report instead — see step 9 for where to find them.
