# AskDroid for Windows

AskDroid is a small Windows companion for the `droid` command-line tool. Press a
keyboard shortcut, type a question, and get the answer in a lightweight window at
the top of your screen.

Answers can stream while they are being generated, and completed answers are saved
as Markdown files and rendered in the answer panel. While Droid works, the Activity
panel can show thinking text and tool output. You can also attach an image by
pasting it, using **Attach**, or dragging an image file into the window.

## What you need

Before starting AskDroid, install and sign in to the `droid` CLI:

1. Install the `droid` CLI by following the [Factory documentation](https://docs.factory.ai/).
2. Open PowerShell and confirm that it works:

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

The status bar shows what AskDroid is doing, the elapsed time, and token usage when
that information is available.

When the answer is finished, use **Copy** to copy it to the clipboard or **Open
file** to open the saved Markdown file.

Press `Esc` while a question is running to hide the full window. The question
continues in the background, and a small status pill remains at the top of the
screen. Click the pill or press the hotkey to reopen the answer.

To stop a question before it finishes, click **Cancel** in the status bar. This
aborts the turn and ends the underlying `droid` process; the status reads
`Cancelled` and the (partial) answer is not archived.

Press `Esc` while AskDroid is idle to hide the window. You can also use the
AskDroid icon in the notification area. Right-click it for **Toggle HUD**,
**Settings**, or **Quit**.

## Attach an image

AskDroid supports one image per question.

- Copy an image or take a screenshot, then press `Ctrl+V` in the AskDroid window.
- Drag a `.png`, `.jpg`, `.jpeg`, `.gif`, or `.webp` file into the window.
- Click the **X** on the image preview to remove the attachment.

The image is sent to `droid` with the question. When the answer is archived, a
copy of the image is saved next to the Markdown file.

## Change settings

Open **Settings** from the notification-area menu or the settings button in the
AskDroid window. Changes are saved automatically when you click **Save**.

### Global hotkey

Click the hotkey field and press a key combination containing `Ctrl`, `Alt`,
`Shift`, or `Win`. AskDroid reports a conflict if another application already
uses the combination.

### Droid path

Leave this blank to let AskDroid find `droid` on your `PATH` or in
`%USERPROFILE%\.local\bin`. Set a full path if the CLI is installed somewhere
else.

### Working directory

This is the folder where `droid` runs. Leaving it blank uses:

```text
%APPDATA%\AskDroid\workspace
```

Using a dedicated folder is recommended. AskDroid passes this folder to `droid`
as the working directory.

### Model and reasoning

Leave these blank to use the defaults from `droid`. You can enter a model such as
`gpt-5.2` or `custom:my-model`, and choose the reasoning effort supported by your
configuration.

### Autonomy

Autonomy controls whether `droid` may make changes or run commands. **Off
(read-only)** is the safest choice for simply asking questions. Higher levels
allow more actions, but they remain scoped to the selected working directory.
Permission requests are declined automatically, so AskDroid will not stop and wait
for a permission dialog.

### Archive folder

Completed answers are saved by default in:

```text
%APPDATA%\AskDroid\answers
```

Set another folder if you want to keep the archive elsewhere. Each answer is saved
as a file named like `droid-2026-09-01_14-30-15.md`. Attached images use matching
names with an additional number, such as `droid-2026-09-01_14-30-15-1.png`.

### Attach an image

Use the **Attach** button beside the prompt to choose a PNG, JPEG, GIF, BMP, or
WebP file. You can also paste an image with **Ctrl+V** while the prompt is focused,
or drag an image file onto the HUD. An image preview appears before you ask the
question; use the × button to remove it.

### Other options

- **Shield from screen captures** hides AskDroid while an answer is running when
  Windows supports capture exclusion.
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

### AskDroid cannot find `droid`

Run `Get-Command droid` in PowerShell. If it cannot find the command, add the
directory containing `droid.exe` or `droid.cmd` to your `PATH`, or set the full
path in AskDroid Settings.

### The answer does not start

Run this command in PowerShell to verify that the CLI is signed in:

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
