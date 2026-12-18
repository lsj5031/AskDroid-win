# AskDroid for Windows

A small Windows companion for the [Pi](https://pi.dev/docs/latest) and
[Droid](https://docs.factory.ai/droid-exec/overview) command-line tools. Press a
keyboard shortcut, type a question, and read the answer as it streams into a
lightweight window at the top of your screen. AskDroid keeps your conversation
and engine context between turns, and saves the answers as Markdown files on your
PC.

**Demo — 29 seconds, silent** (real screenshots from the AskDroid window):

![AskDroid for Windows promo: hotkey, streamed answer, session history, settings](docs/media/askdroid-win-promo.gif)

[MP4](docs/media/askdroid-win-promo.mp4) · [WebM](docs/media/askdroid-win-promo.webm) ·
[Poster](docs/media/askdroid-win-promo-poster.png) · 1920 × 1080, 30 fps.

**On a Mac?** Use [AskDroid](https://github.com/lsj5031/AskDroid), the native
macOS app for the same idea.

[Project site](https://lsj5031.github.io/AskDroid-win/) ·
[Releases](https://github.com/lsj5031/AskDroid-win/releases) ·
[Issues](https://github.com/lsj5031/AskDroid-win/issues)

## What it does

AskDroid is a focused window in front of the CLI you already use. It does not
bundle a model or an account.

- **One hotkey, from any app.** Press `Ctrl+Alt+D` and the HUD drops in at the top
  of the screen, focused and ready. Change the key in Settings, or use the tray
  icon.
- **Answers stream while they are generated.** Markdown, tables and code render in
  place. The status bar shows elapsed time, token usage and context usage when the
  engine reports it.
- **Persistent conversation.** Keep asking in the same engine context. Earlier
  turns collapse into a transcript. Use **New** to clear the transcript and start
  a fresh context.
- **Steer and queue.** While Pi is working, **Steer** adds a message to the live
  turn. **Queue** sends the message as the next turn for Pi or Droid. **Cancel**
  stops the current turn and keeps the session open.
- **Saved sessions.** Browse past Pi or Droid sessions for the current workspace
  (or include other workspaces) and continue one with its earlier turns and
  activity restored.
- **A living Markdown file.** Completed answers rewrite one title-named file in
  your archive folder. **Copy** copies the answer; **Open file** opens the archive.
- **Images.** Attach one image per question: paste a screenshot with `Ctrl+V`,
  click **Attach**, or drag an image file onto the window.
- **Capture shield.** Optionally hide the HUD and status pill from ordinary
  screenshots and screen sharing while an answer is running.
- **Pill mode.** Press `Esc` during a turn to hide the window. The answer keeps
  running, and a small status pill stays at the top; click it or press the hotkey
  to reopen.

## Download and install

Get the latest release from the
[Releases page](https://github.com/lsj5031/AskDroid-win/releases/latest):

**[Download AskDroid-win-x64.exe](https://github.com/lsj5031/AskDroid-win/releases/latest/download/AskDroid-win-x64.exe)**

You need:

1. **Windows 10 version 2004 or newer** (Windows 11 also works). Newer Windows is
   needed for the optional capture shield; older builds skip it.
2. **.NET 10 Desktop Runtime (x64).** The release executable is a
   framework-dependent, single-file build. Install the runtime from
   [Microsoft](https://dotnet.microsoft.com/download/dotnet/10.0).
3. **Pi or Droid CLI, installed and signed in.** Pi is the default. Confirm the
   CLI works in PowerShell before you start AskDroid, for example:

   ```powershell
   droid exec "Reply with the word OK."
   ```

Run `AskDroid-win-x64.exe`. The app starts in the notification area and drops the
HUD in at the top of the screen. Right-click the tray icon for **Toggle HUD**,
**Settings** or **Quit**.

## Ask a question

1. Press `Ctrl+Alt+D`. This is the default global hotkey.
2. Type your question.
3. Press `Ctrl+Enter` or click **Ask**.
4. Read the answer as it appears.

![The AskDroid window after launch, with an empty composer and Ready status](docs/screenshots/hud-idle.png)

When the answer is done, click **Copy** or **Open file**. Click **New** to start a
new conversation. Click the history button to continue a past session.

![A finished answer with a Markdown table, status bar and action buttons](docs/screenshots/hud-answer.png)

### Continue a past session

Click the history button in the HUD to list saved Pi or Droid sessions for the
current working folder. Enable **Include other workspaces** to search the rest of
that engine's local history. Select a session and click **Continue** (or
double-click it) to restore its earlier turns and activity.

![Past Pi sessions for the current workspace](docs/screenshots/history.png)

![A resumed session with the earlier question and answer restored](docs/screenshots/hud-resumed.png)

### Attach an image

AskDroid supports one image per question.

- Copy an image or take a screenshot, then press `Ctrl+V` in the AskDroid window.
- Drag a `.png`, `.jpg`, `.jpeg`, `.gif`, `.bmp` or `.webp` file onto the window.
- Click the **X** on the preview to remove it.

The image is sent to the selected engine with the question. When the answer is
archived, a copy is saved next to the Markdown file.

## Settings

Open **Settings** from the notification-area menu or the settings button in the
HUD. Changes are saved when you click **Save**.

![The Settings window with hotkey, engine, behaviour and path fields](docs/screenshots/hud-settings.png)

- **Global hotkey.** Click the field and press a combination that contains `Ctrl`,
  `Alt`, `Shift` or `Win`. AskDroid warns you if another app already uses it.
- **Engine.** Choose **Pi** (default) or **Droid**.
- **Paths.** Leave a CLI path blank to search `PATH`, `%APPDATA%\npm`, local mise
  shims and `%USERPROFILE%\.local\bin`. Or set the full `.exe`, `.cmd` or `.bat`
  path.
- **Working directory.** The folder where the selected engine runs. Blank uses
  `%APPDATA%\AskDroid\workspace`. A dedicated empty folder is recommended.
- **Model and reasoning.** Blank uses the engine defaults. Pi supports `Off`,
  `Minimal`, `Low`, `Medium`, `High`, `X-High` and `Max`; Droid supports `Low`,
  `Medium` and `High`.
- **Droid autonomy.** Droid only. Controls whether Droid may change files or run
  commands inside the selected working folder. The default is **High**; **Off
  (read-only)** is the safest choice for plain questions. Permission prompts are
  declined automatically, so AskDroid never waits on a dialog.
- **Archive folder.** Completed answers go to `%APPDATA%\AskDroid\answers` by
  default. A conversation uses one title-derived `.md` file that is rewritten
  atomically after each turn. Images are numbered next to it, such as
  `pi-explain-request-correlation-2.png`.
- **Shield from screen captures.** Ask Windows to leave the HUD and running pill
  out of ordinary screenshots and screen sharing while a turn is running. The
  shield is removed when the turn ends.
- **Always on top.** Keeps the AskDroid window above other windows.
- **Launch at login.** Starts AskDroid in the notification area when you sign in.
  It stays hidden until you press the hotkey.

Settings are stored in `%APPDATA%\AskDroid\settings.json`.

## Privacy

- **No AskDroid server or account.** AskDroid is a local desktop window around the
  CLI you choose. It has no analytics and no telemetry, and it does not call a
  network service of its own.
- **Your question goes to your CLI.** AskDroid passes the question and any
  attached image to the local Pi or Droid process. That CLI sends the request to
  the model provider you configured in it.
- **Files stay on your PC.** Settings, archived answers and copied images are
  stored under `%APPDATA%\AskDroid`, or in the archive folder you set.
- **Capture shield.** The optional shield uses a Windows display-affinity call to
  exclude the HUD while an answer runs. It is not a security boundary; it hides
  the window from ordinary capture tools on supported Windows versions.

## Known limits

- **One image per question.** The macOS AskDroid accepts several; the Windows
  protocol layer is ready for a list.
- **A working CLI is required.** AskDroid does not install or sign in to Pi or
  Droid. A missing CLI, an expired sign-in or a blocked permission produces an
  error in the window.
- **Droid autonomy defaults to High.** Runs are scoped to the selected working
  directory, but the default lets Droid act there. Choose **Off (read-only)** for
  plain questions.
- **Windows only.** On macOS, use [AskDroid](https://github.com/lsj5031/AskDroid).
- **Streaming is batched.** Text updates render at most about 30 times per second,
  and very long answers still share one text block.
- **No installer or auto-updater.** The release is a single executable that needs
  the .NET 10 Desktop Runtime.

## Troubleshooting

- **The hotkey does nothing.** Check that AskDroid is running in the notification
  area, try the tray icon, or choose another hotkey in Settings if another app
  owns `Ctrl+Alt+D`.
- **AskDroid cannot find the CLI.** Run `Get-Command pi` or `Get-Command droid` in
  PowerShell. Add the directory to `PATH` or set the full path in Settings.
- **The answer does not start.** Run the CLI by hand to confirm it is signed in,
  for example `droid exec "Reply with the word OK."`.
- **Errors.** AskDroid writes a crash log to `%APPDATA%\AskDroid\crash.log`. Some
  WPF crashes bypass the log; if the app vanishes with no entry, check Event
  Viewer → Windows Logs → Application for an `Application Error` or `.NET Runtime`
  entry. Do not include credentials or access tokens in a report.

## Feedback

Use [Issues](https://github.com/lsj5031/AskDroid-win/issues) for bugs and feature
ideas. Include the steps that caused the problem, your Windows version, the
selected engine, and `%APPDATA%\AskDroid\crash.log` if it exists.

## Build from source

The app targets `net10.0-windows` (WPF). With the .NET 10 SDK:

```powershell
dotnet build -c Release
dotnet publish AskDroid.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -o dist
```

`dotnet run -c Release` starts a development build. The tests and manual
checklist are in [TESTING.md](TESTING.md), and the release process is in
[RELEASING.md](RELEASING.md). The promo video is built from the real screenshots
by `python tools/promo/build-promo.py`; the static site is in `site/`.

## License

MIT. See [LICENSE](LICENSE).
