# AskDroid (Windows)

A Windows port of the [AskDroid](https://github.com/lsj5031/AskDroid) notch HUD: press a global hotkey, a light HUD drops from the top-center of your screen, you ask a question (with images), and the answer streams in token by token. Finished answers are archived as Markdown, images alongside.

> Built for the [`droid` CLI](https://docs.factory.ai/). Like the original, AskDroid speaks the CLI's JSON-RPC protocol: `droid exec --input-format stream-jsonrpc --output-format stream-jsonrpc` — `droid.initialize_session` → `droid.add_user_message` → session notifications → `agent_turn_completed`. Permission prompts are auto-declined, so a run never blocks on a dialog.

## Build

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (any newer SDK works too).

```
dotnet build -c Release
```

## Run / publish

```
dotnet run -c Release
```

Or publish a single-file exe (~350 KB, framework-dependent):

```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## Use

- **Ctrl+Alt+D** (default hotkey) toggles the HUD from anywhere. Left-clicking the tray icon does the same.
- Type a question in the composer. **Ctrl+Enter** asks.
- **Ctrl+V** pastes an image (when the clipboard holds one); you can also drag-drop image files. Click × to remove. Attached images are sent to Droid as base64 and saved next to the archived answer as `droid-<date-time>-1.png`.
- The answer streams in while the status bar shows live activity (Thinking…, Reading files…, Running a command…), elapsed time, and token usage (`N in · N out`).
- **Esc** mid-run collapses the HUD into a small "… · Ns" pill at the top of the screen — click it (or press the hotkey) to reopen, and the run keeps going.
- **Esc** when idle hides the HUD. The tray icon's right-click menu has Toggle HUD / Settings / Quit.
- When a turn finishes: **Copy** the answer, **Open file** for the archived Markdown.

## Settings

Open with the ⚙ in the HUD status bar (or the tray menu). Blank means "Droid's own default":

- **Global hotkey** — click the field, then press any combo that includes Ctrl / Alt / Shift / Win. Conflicts with apps that already own the combo are reported.
- **Droid path** — blank searches `PATH` and `~\.local\bin` for `droid.exe` / `droid.cmd`.
- **Working directory** — where runs execute (blank = `%APPDATA%\AskDroid\workspace`, a sandbox). Droid's autonomy is scoped to it.
- **Model** — a model id like `gpt-5.2` or `custom:my-model`.
- **Reasoning effort** — Droid default / low / medium / high.
- **Autonomy** — off (read-only) / low / medium / high. Default **high** like the original: Droid can edit files and run commands, scoped to the working directory. Any permission prompt is auto-declined.
- **Archive folder** — blank means `%APPDATA%\AskDroid\answers`.
- **Shield from screen captures** — while a run streams, the window is excluded from captures (`WDA_EXCLUDEFROMCAPTURE`; falls back gracefully on Windows older than 10 2004).
- **Always on top** — keeps the HUD above other windows.
- **Launch at login** — per-user registry `Run` key; a login launch starts hidden until the first hotkey press.

Settings persist to `%APPDATA%\AskDroid\settings.json`. Finished answers are saved as `droid-<date-time>.md` (a `-2`, `-3` suffix on same-second collisions) with prompt, answer, model, duration, and any images alongside.

## Verifying the protocol

`scripts/probe-protocol.ps1` runs the same JSON-RPC exchange the engine performs, against your real `droid` CLI:

```
pwsh -NoProfile -File scripts/probe-protocol.ps1                       # handshake only
pwsh -NoProfile -File scripts/probe-protocol.ps1 -Prompt "say OK"      # full turn
pwsh -NoProfile -File scripts/probe-protocol.ps1 -WithImage            # full turn + attached PNG
```

## Layout

```
App.xaml(.cs)        startup (incl. hidden-at-login), mutex, tray, hotkey, HUD wiring
Views/HudWindow      composer, image attach, streaming answer, status, pill mode
Views/PillWindow     collapsed status pill
Views/SettingsWindow hotkey capture, model/reasoning/autonomy, paths, toggles
Services/DroidEngine stream-jsonrpc engine (init → message → notifications → done)
Services/AttachedImage clipboard/file image → base64 + media type
Services/            settings, archive, binary discovery, hotkey, tray, app icon, shield
Properties/          launch-at-login registry helper
scripts/             protocol probe
```
