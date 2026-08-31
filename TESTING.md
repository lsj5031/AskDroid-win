# AskDroid (Windows) — Test & Verify Guide

Everything a reviewer needs to confirm the port works: build it, verify the protocol
(it talks to your real `droid` CLI), then walk the UI. Work top to bottom — the
early checks are cheap and isolate failures in later ones.

## 0. Prerequisites

- Windows 10 2004+ (for `WDA_EXCLUDEFROMCAPTURE`; older builds skip the shield gracefully)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`dotnet --version` ≥ 8)
- `droid` CLI installed and signed in: `droid exec "Reply OK"` works in a terminal
- Know which account/credits the test runs bill — the probe and any real question make small model calls

## 1. Build

```powershell
cd T:\playground\AskDroid          # (or wherever your clone lives)
dotnet build -c Release
```

Expected: **0 errors, 0 warnings**. A warning here is a regression — file it, don't ignore it.

## 2. Verify the protocol (no UI)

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
| 3 | Type "What is 2+2? One character." → **Ctrl+Enter** | Status cycles through activity labels (Opening a Droid session… / Sending your question… / Thinking…), elapsed timer ticks, token usage appears (`N in · N out`) |
| 4 | Watch the answer area | Answer streams in token by token — text should *grow mid-word*, not arrive line by line |
| 5 | On completion | **Copy** and **Open file** buttons appear; status reads `Done in Ns · N in · N out · saved` |
| 6 | Click **Copy** | Clipboard holds the full answer |
| 7 | Click **Open file** | The archived Markdown opens; verify `%APPDATA%\AskDroid\answers\droid-<date>.md` contains prompt, answer, a `*model · Ns*` footer |

## 5. Images through the UI

| # | Action | Expected |
|---|--------|----------|
| 1 | Screenshot something (**Win+Shift+S**) → **Ctrl+V** in composer | Thumbnail preview with a × button appears |
| 2 | Ctrl+Enter: "What single color fills this image? One word." | Answer names the color — same proof as probe 2c, but through paste |
| 3 | Open the archived `.md` | References a sibling `droid-<date>-1.png` that exists and matches the pasted image |
| 4 | Drag-drop a `.png`/`.jpg` file onto the HUD | Preview appears; source file is not locked (delete it while the preview shows) |
| 5 | Drag-drop a `.txt` file | Status shows "That file is not a supported image", no crash |
| 6 | Click the × on the preview | Preview clears; asking without text nudges the composer instead of running |

## 6. Pill mode (Esc mid-run)

1. Start a slow question ("Explain quicksort in detail"), press **Esc** while it streams.
2. Expected: HUD hides, a compact pill sits top-center showing `Thinking… · Ns`; **the run keeps going** (pill timer keeps ticking).
3. Click the pill → HUD reopens with the answer streamed so far.
4. After completion with the pill still up, it reads `Done · Ns`.

## 7. Settings (gear in the status bar, or tray right-click)

- **Hotkey capture**: click the field, press e.g. `Ctrl+Alt+K` → Save → new combo works globally. Try a combo another app owns (e.g. `Ctrl+C`-like globals such as `Win+R` won't register) → the app warns instead of going hotkey-dead.
- **Droid path**: set it blank, close droid from PATH, ask → still works (PATH + `~\.local\bin` discovery). Point it at a bogus path → status shows the recovery message "…set the droid path in Settings", no crash.
- **Working directory**: point it at an empty folder, ask "create a file named hello.txt" → the file appears in that folder, not anywhere else.
- **Model / Reasoning / Autonomy**: set autonomy **Off (read-only)** and ask it to create a file → it must not create one (auto-declined permissions). Set model to `gpt-5.2`, run, and check the `.md` footer shows that model.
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
- **Settings persistence**: toggle everything, Save, quit, relaunch → all values round-trip via `%APPDATA%\AskDroid\settings.json`.
- **Reduced motion**: with Windows animation effects off, entrance/pulse animations are skipped — no broken half-states.
- **High-DPI**: at 150%+ scaling the HUD stays top-center and sharp; the tray icon uses the 32px frame (no blur).

## 10. Known limitations (expected, not bugs)

- One image per question (original supports several) — protocol layer is list-ready.
- No thinking/tool-result log pane; activity shows in the status line only.
- Autonomy defaults to **high** like the original — runs are scoped to the sandboxed working directory, but that's a deliberate product decision to be aware of.

## Reporting

For any failure, attach: the step number, `%APPDATA%\AskDroid\crash.log` if non-empty,
`%APPDATA%\AskDroid\settings.json` (it contains no secrets), and the probe output if step 2 failed.
