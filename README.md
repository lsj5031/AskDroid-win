# AskDroid for Windows

AskDroid is a small Windows companion for the Pi and Droid command-line tools.
Press a keyboard shortcut, type a question, and continue a persistent conversation
in a lightweight window at the top of your screen.

**On a Mac?** Use [AskDroid](https://github.com/lsj5031/AskDroid), the native macOS app for the same idea.

Answers stream while they are generated. Prior turns remain in a collapsible
transcript, context usage appears in the footer, and one living Markdown file is
rewritten as the conversation grows. While an engine works, you can steer Pi's
current turn or queue a follow-up for either engine. Images remain attached through
queued and retried turns.

![The AskDroid window showing a question and a streamed answer that renders a Markdown table](docs/screenshots/hud-answer.png)

The optional capture shield asks Windows to omit the HUD from ordinary screenshots
and screen sharing while an answer is running. The shield is removed when the turn
settles, so completed answers can be captured normally.

## What you need

Before starting AskDroid, install and sign in to at least one supported CLI:

1. Install the [Pi CLI](https://pi.dev/docs/latest) (the default) or the
   [Droid CLI](https://docs.factory.ai/droid-exec/overview).
2. Open PowerShell and confirm that the selected CLI works. For Droid:

   ```powershell
   droid exec "Reply with the word OK."
   ```

3. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or a
   newer .NET SDK.

AskDroid is intended for Windows 10 version 2004 or newer.

## Install and start

AskDroid currently runs from a published executable. From PowerShell:

```powershell
cd path\to\AskDroid
dotnet publish -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -o dist
Start-Process .\dist\AskDroid.exe
```

The app starts in the notification area. A normal launch also drops the HUD in
from the top of the screen so you can ask a question right away; press the
hotkey to bring it back after hiding it. Login launches (and the `/hidden` flag
described below) stay hidden until the hotkey is pressed.

If you are working from the source code and only want to run it during development,
use:

```powershell
dotnet run -c Release
```

## Ask a question

1. Press `Ctrl+Alt+D`. This is the default global hotkey.
2. Type your question.
3. Press `Ctrl+Enter` or click **Ask**.
4. Read the answer as it appears.

![The window after a normal launch, with an empty composer and the Ready status](docs/screenshots/hud-idle.png)

The status bar shows what AskDroid is doing, the elapsed time, and token usage when
that information is available. Ask another question after a turn finishes to keep
the same engine context. Use **New** to clear the transcript and engine context.

While a turn is running, the composer remains available:

- With Pi, **Steer** injects the message into the live turn and **Queue** waits for
  the next turn.
- With Droid, **Queue** sends the message automatically after the current turn.

When the answer is finished, use **Copy** to copy it to the clipboard or **Open
file** to open the saved Markdown file.

Press `Esc` while a question is running to hide the full window. The question
continues in the background, and a small status pill remains at the top of the
screen. Click the pill or press the hotkey to reopen the answer.

To stop a question before it finishes, click **Cancel** in the status bar. This
interrupts only the current turn. The engine process and conversation remain open
for the next question.

Press `Esc` while AskDroid is idle to hide the window. You can also use the
AskDroid icon in the notification area. Right-click it for **Toggle HUD**,
**Settings**, or **Quit**.

## Continue a past session

Click the history button in the HUD to browse saved Pi or Droid sessions. The list
starts with sessions from the selected engine and current working directory; enable
**Include other workspaces** to search the rest of that engine's local history.

![Session history listing past Pi sessions for the current workspace](docs/screenshots/history.png)

Select a session and click **Continue**, or double-click it. AskDroid loads the
engine's saved context and restores earlier questions and answers in the transcript.
The latest turn opens automatically; click an earlier question to expand it. Each
turn's **Activity** section shows saved thinking, tool calls, and tool results when
available. Historical image attachments are indicated in the question text.
Sessions whose files or working directories are missing remain visible but cannot be
opened.

![A resumed session in the window, with the earlier question and answer restored](docs/screenshots/hud-resumed.png)

## Attach an image

AskDroid supports one image per question.

- Copy an image or take a screenshot, then press `Ctrl+V` in the AskDroid window.
- Drag a `.png`, `.jpg`, `.jpeg`, `.gif`, or `.webp` file into the window.
- Click the **X** on the image preview to remove the attachment.

The image is sent to the selected engine with the question. When the answer is archived, a
copy of the image is saved next to the Markdown file.

## Change settings

Open **Settings** from the notification-area menu or the settings button in the
AskDroid window. Changes are saved automatically when you click **Save**.

![The Settings window with hotkey, engine, behaviour and path fields](docs/screenshots/hud-settings.png)

### Global hotkey

Click the hotkey field and press a key combination containing `Ctrl`, `Alt`,
`Shift`, or `Win`. AskDroid reports a conflict if another application already
uses the combination.

### Engine and paths

Choose **Pi** or **Droid**. Pi is the default. Leave the matching path blank to
search `PATH`, `%APPDATA%\npm`, local mise shims, and
`%USERPROFILE%\.local\bin`; otherwise set the full `.exe`, `.cmd`, or `.bat` path.

### Working directory

This is the folder where the selected engine runs. Leaving it blank uses:

```text
%APPDATA%\AskDroid\workspace
```

Using a dedicated folder is recommended. AskDroid passes this folder to the CLI as
the working directory.

### Model and reasoning

Leave these blank to use the selected engine's defaults. Pi supports `Off`,
`Minimal`, `Low`, `Medium`, `High`, `X-High`, and `Max`; Droid supports `Low`,
`Medium`, and `High`.

### Autonomy

Autonomy is Droid-only and controls whether it may make changes or run commands. **Off
(read-only)** is the safest choice for simply asking questions. Higher levels
allow more actions, but they remain scoped to the selected working directory.
Permission requests are declined automatically, so AskDroid will not stop and wait
for a permission dialog.

### Archive folder

Completed answers are saved by default in:

```text
%APPDATA%\AskDroid\answers
```

Set another folder if you want to keep the archive elsewhere. A conversation uses
one title-derived file such as `pi-explain-request-correlation.md`; every completed
turn rewrites it atomically. Images are numbered across the conversation, for
example `pi-explain-request-correlation-2.png`.

### Attach an image

Use the **Attach** button beside the prompt to choose a PNG, JPEG, GIF, BMP, or
WebP file. You can also paste an image with **Ctrl+V** while the prompt is focused,
or drag an image file onto the HUD. An image preview appears before you ask the
question; use the × button to remove it.

### Other options

- **Shield from screen captures** excludes the HUD and running-status pill from
  ordinary screenshots and screen sharing while an answer is running, when Windows
  supports capture exclusion. The shield is removed after the turn settles.
- **Always on top** keeps the AskDroid window above other windows.
- **Launch at login** starts AskDroid in the notification area when you sign in.

Settings are stored in:

```text
%APPDATA%\AskDroid\settings.json
```

## Troubleshooting

### Nothing happens when I press the hotkey

- Confirm that AskDroid is running in the notification area.
- Try the notification-area icon.
- Open Settings and choose a different hotkey if another application owns
  `Ctrl+Alt+D`.

### AskDroid cannot find the selected engine

Run `Get-Command pi` or `Get-Command droid` in PowerShell. If PowerShell cannot
find it, add the CLI directory to `PATH` or set the full path in AskDroid Settings.

### The answer does not start

Run the selected CLI in PowerShell to verify that it is signed in. For Droid:

```powershell
droid exec "Reply with the word OK."
```

If that command fails, fix the `droid` CLI setup before using AskDroid.

### Where can I find errors?

AskDroid stores a crash log at:

```text
%APPDATA%\AskDroid\crash.log
```

When reporting a problem, include the steps that caused it and the contents of
this file if it exists. Do not include credentials or access tokens.

## Test the protocol

The repository includes a PowerShell probe that checks the same protocol used by
AskDroid. Run it from the repository folder:

```powershell
pwsh -NoProfile -File .\scripts\probe-protocol.ps1
pwsh -NoProfile -File .\scripts\probe-protocol.ps1 `
  -Prompt "Reply with exactly the word OK."
pwsh -NoProfile -File .\scripts\probe-protocol.ps1 `
  -Prompt "What single color fills the attached image? Answer with one word." `
  -WithImage
```

The first command checks the connection without making a model call. The other
commands make model calls and require a working, signed-in `droid` CLI.

For the complete manual test checklist, see [TESTING.md](TESTING.md).

## License and source

AskDroid is based on the original [AskDroid project](https://github.com/lsj5031/AskDroid).
See the repository history and project files for implementation details.
