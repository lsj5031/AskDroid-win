#requires -Version 5.1
<#
.SYNOPSIS
    Captures README screenshots from the real AskDroid window.

.DESCRIPTION
    Starts the AskDroid build, finds its own top-level windows by process id
    (never by title), gives each one a fixed size with SetWindowPos, waits until
    consecutive captures are identical (so a half-painted frame is never saved),
    and captures it with PrintWindow. A shot that PrintWindow cannot render is
    skipped and reported; the script never grabs the desktop, so another window
    can never end up in a picture.

    The HUD is driven through UI Automation: set the composer text, press Ask,
    wait for the Copy button, then open Session history and Settings.

    The demo session writes its answers to a disposable folder: the ArchiveFolder
    setting, which AnswerArchive.Save and AnswerArchive.WriteConversation use when
    it is not empty, so %APPDATA%\AskDroid\answers is never written or cleaned.
    Your settings.json and hud-placement.json are saved and put back, because the
    app has no switch for its data root.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\screenshots.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\screenshots.ps1 -Only hud-idle,settings
#>
[CmdletBinding()]
param(
    [string]$App = 'D:\AskDroid\AskDroid.exe',
    [string]$OutDir = '',
    [string]$DemoWorkingDirectory = 'D:\AskDroid-demo',
    # A short table keeps the answer inside the window's maximum height, and the
    # prompt is short enough that the window title is not cut off.
    [string]$Prompt = 'Steer vs Queue, in a table',
    [string]$SecondPrompt = 'Explain what a context window is in one sentence.',
    [int]$HudWidthDip = 680,
    [string]$Engine = 'pi',
    # The droid CLI accepts only low/medium/high for --auto, so the capture
    # leaves Autonomy blank (engine default) instead of the UI's "off" option.
    [string]$Autonomy = '',
    [string[]]$Only,
    [switch]$KeepRunning
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot '..\docs\screenshots' }
if ($Only) { $Only = @($Only | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() }) }

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$uiaClient = [System.Windows.Automation.AutomationElement].Assembly.Location
$uiaTypes = [System.Windows.Automation.AutomationIdentifier].Assembly.Location

$native = @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

public static class AskDroidShots
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes;
        public ushort biBitCount; public uint biCompression; public uint biSizeImage;
        public int biXPelsPerMeter; public int biYPelsPerMeter; public uint biClrUsed; public uint biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFO info, uint usage);

    public const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    public static void MakeDpiAware() { SetProcessDPIAware(); }

    /// <summary>Every visible top-level window of one process, found by process id.</summary>
    public static IntPtr[] ProcessWindows(int pid)
    {
        var found = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((h, l) =>
        {
            uint owner;
            GetWindowThreadProcessId(h, out owner);
            if (owner == (uint)pid && IsWindowVisible(h)) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found.ToArray();
    }

    public static double ScaleFor(IntPtr hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    public static int[] GetBounds(IntPtr hwnd)
    {
        RECT r; GetWindowRect(hwnd, out r);
        return new[] { r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top };
    }

    /// <summary>Captures the whole window, compositing transparency over the backdrop.</summary>
    public static Bitmap CapturePrintWindow(IntPtr hwnd, Color backdrop, out double transparentShare)
    {
        transparentShare = 1.0;
        int[] b = GetBounds(hwnd);
        int w = b[2], h = b[3];
        if (w <= 0 || h <= 0) return null;

        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr bmp = CreateCompatibleBitmap(screen, w, h);
        IntPtr old = SelectObject(mem, bmp);
        bool ok = PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */);

        var info = new BITMAPINFO();
        info.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
        info.bmiHeader.biWidth = w;
        info.bmiHeader.biHeight = -h;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        var raw = new byte[w * h * 4];
        int lines = ok ? GetDIBits(mem, bmp, 0, (uint)h, raw, ref info, 0) : 0;

        SelectObject(mem, old);
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(IntPtr.Zero, screen);

        if (lines == 0) return null;

        long clear = 0;
        var outBmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = outBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var dst = new byte[w * h * 4];
            for (int i = 0; i < raw.Length; i += 4)
            {
                int a = raw[i + 3];
                if (a == 0) clear++;
                dst[i + 0] = (byte)((raw[i + 0] * a + backdrop.B * (255 - a)) / 255);
                dst[i + 1] = (byte)((raw[i + 1] * a + backdrop.G * (255 - a)) / 255);
                dst[i + 2] = (byte)((raw[i + 2] * a + backdrop.R * (255 - a)) / 255);
                dst[i + 3] = 255;
            }
            transparentShare = (double)clear / (w * h);
            Marshal.Copy(dst, 0, data.Scan0, dst.Length);
        }
        finally { outBmp.UnlockBits(data); }
        return outBmp;
    }

    /// <summary>Stable 64-bit signature of the pixels, so two frames can be compared cheaply.</summary>
    public static long Signature(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var buffer = new byte[data.Stride * bitmap.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            ulong hash = 1469598103934665603UL;
            for (int i = 0; i < buffer.Length; i++)
            {
                hash ^= buffer[i];
                hash *= 1099511628211UL;
            }
            return unchecked((long)hash);
        }
        finally { bitmap.UnlockBits(data); }
    }

    /// <summary>Counts distinct colours, to reject a blank or single-colour frame.</summary>
    public static int DistinctColors(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var buffer = new byte[data.Stride * bitmap.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            var seen = new System.Collections.Generic.HashSet<int>();
            for (int i = 0; i < buffer.Length; i += 4)
            {
                int rgb = buffer[i] | (buffer[i + 1] << 8) | (buffer[i + 2] << 16);
                if (seen.Add(rgb) && seen.Count > 4000) return seen.Count;
            }
            return seen.Count;
        }
        finally { bitmap.UnlockBits(data); }
    }

    /// <summary>
    /// Invokes an element without blocking the caller. Opening Settings or Session
    /// history runs a modal dialog on the UI thread, so a synchronous invoke would
    /// not return until that dialog closes.
    /// </summary>
    public static void InvokeAsync(AutomationElement element)
    {
        var thread = new Thread(() =>
        {
            try
            {
                var pattern = (InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern);
                pattern.Invoke();
            }
            catch { /* the shot is checked afterwards either way */ }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
'@

Add-Type -TypeDefinition $native -ReferencedAssemblies @(
    $uiaClient, $uiaTypes, 'System.Drawing.dll', 'System.Windows.Forms.dll'
) -Language CSharp

[void][AskDroidShots]::MakeDpiAware()

# ---------------------------------------------------------------------------
# paths and state that must survive the run
# ---------------------------------------------------------------------------

$appData = Join-Path $env:APPDATA 'AskDroid'
$settingsPath = Join-Path $appData 'settings.json'
$placementPath = Join-Path $appData 'hud-placement.json'
$realAnswersDir = Join-Path $appData 'answers'

# The demo session's own answer folder. The capture sets ArchiveFolder to it, and
# AnswerArchive.Save / AnswerArchive.WriteConversation use that setting instead
# of the real answers folder whenever it is not empty, so the demo never writes
# in %APPDATA%. It sits in the demo working directory (so the Settings shot shows
# a neutral path) and the run removes the folder whole.
$demoAnswersDir = Join-Path $DemoWorkingDirectory 'answers'
$backupDir = Join-Path $env:TEMP ('askdroid-shots-' + [guid]::NewGuid().ToString('N').Substring(0, 8))

function Test-SamePath([string]$left, [string]$right)
{
    return [string]::Equals(
        [System.IO.Path]::GetFullPath($left).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($right).TrimEnd('\'),
        [System.StringComparison]::OrdinalIgnoreCase)
}

if (Test-SamePath $demoAnswersDir $realAnswersDir)
{
    throw "The demo answer folder must not be the real one: $demoAnswersDir"
}

New-Item -ItemType Directory -Path $backupDir, $OutDir, $DemoWorkingDirectory -Force | Out-Null

# Empty the demo folder an earlier run may have left, so an old answer cannot
# turn up in a new shot.
if (Test-Path $demoAnswersDir) { Remove-Item $demoAnswersDir -Recurse -Force }
New-Item -ItemType Directory -Path $demoAnswersDir -Force | Out-Null

foreach ($file in @($settingsPath, $placementPath))
{
    if (Test-Path $file) { Copy-Item $file (Join-Path $backupDir (Split-Path $file -Leaf)) -Force }
}

# Only ever read this list, to prove afterwards that the real folder did not change.
$realAnswersBefore = @()
if (Test-Path $realAnswersDir)
{
    $realAnswersBefore = @(Get-ChildItem $realAnswersDir -File | ForEach-Object { $_.FullName })
}

$backdrop = [System.Drawing.ColorTranslator]::FromHtml('#ECEFF3')
$script:askdroidProcess = $null
$script:saved = New-Object System.Collections.Generic.List[string]
$script:skipped = New-Object System.Collections.Generic.List[string]
$script:strayWrites = 0

function Save-Shot([IntPtr]$hwnd, [string]$name)
{
    $bitmap = $null
    $transparent = 0.0
    $bitmap = [AskDroidShots]::CapturePrintWindow($hwnd, $backdrop, [ref]$transparent)

    # A window-only capture or nothing: never a screen grab, because the desktop
    # can hold other windows at that moment.
    $problem = $null
    if ($null -eq $bitmap) { $problem = 'PrintWindow returned nothing' }
    elseif ($transparent -gt 0.6) { $problem = ('{0:P0} of its pixels came back transparent' -f $transparent) }
    if ($null -ne $problem)
    {
        if ($null -ne $bitmap) { $bitmap.Dispose() }
        $script:skipped.Add("$name ($problem)")
        Write-Host ("skipped {0}: {1}. The file in the output folder was left as it was." -f $name, $problem)
        return
    }

    try
    {
        $distinct = [AskDroidShots]::DistinctColors($bitmap)
        if ($distinct -lt 24) { throw "Frame '$name' has only $distinct colours; the window is blank." }

        $path = Join-Path $OutDir "$name.png"
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $script:saved.Add($name)
        Write-Host ("saved {0} ({1}x{2}, {3} colours)" -f $name, $bitmap.Width, $bitmap.Height, $distinct)
    }
    finally { $bitmap.Dispose() }
}

# Capture until two consecutive frames are identical, so a half-painted frame is
# never saved. Returns the HWND that was captured (the size may have changed).
function Wait-AndSave([IntPtr]$hwnd, [string]$name, [int]$timeoutMs = 15000)
{
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    $previous = $null
    $stable = 0
    $transparent = 0.0
    $frame = $null

    while ((Get-Date) -lt $deadline)
    {
        Start-Sleep -Milliseconds 220
        $frame = [AskDroidShots]::CapturePrintWindow($hwnd, $backdrop, [ref]$transparent)
        if ($null -eq $frame) { continue }
        $signature = [AskDroidShots]::Signature($frame)
        $frame.Dispose()

        if ($previous -eq $signature) { $stable++ } else { $stable = 0 }
        $previous = $signature
        if ($stable -ge 2) { break }
    }

    Save-Shot $hwnd $name
}

# ---------------------------------------------------------------------------
# UI Automation helpers (all lookups by process id)
# ---------------------------------------------------------------------------

# Every visible top-level window of the running process, found by process id at
# the Win32 level. UI Automation places a modal dialog owned by the HUD inside
# the HUD's own tree, so its window element cannot be trusted for handles.
function Find-AppWindows()
{
    return [AskDroidShots]::ProcessWindows($script:askdroidProcess.Id)
}

function Find-ById([System.Windows.Automation.AutomationElement]$root, [string]$id)
{
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

# Waits for a window of this process that contains the given element id and
# returns its handle. The window is identified by its content, never by its title.
function Wait-WindowHandle([string]$probeId, [int]$timeoutMs = 20000, [IntPtr]$Exclude = [IntPtr]::Zero)
{
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    while ((Get-Date) -lt $deadline)
    {
        foreach ($handle in (Find-AppWindows))
        {
            if ($Exclude -ne [IntPtr]::Zero -and [IntPtr]$handle -eq $Exclude) { continue }
            try { $element = [System.Windows.Automation.AutomationElement]::FromHandle($handle) }
            catch { continue }
            if ($null -eq $element) { continue }
            if ($null -ne (Find-ById $element $probeId)) { return [IntPtr]$handle }
        }
        Start-Sleep -Milliseconds 150
    }
    throw "No AskDroid window with element '$probeId' appeared within $timeoutMs ms."
}

function Set-ElementText([System.Windows.Automation.AutomationElement]$element, [string]$text)
{
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($text)
}

function Press-Button([System.Windows.Automation.AutomationElement]$element)
{
    [AskDroidShots]::InvokeAsync($element)
}

function Close-Window([System.Windows.Automation.AutomationElement]$window, [string]$probeId)
{
    $close = Find-ById $window $probeId
    if ($null -ne $close) { Press-Button $close }
    Start-Sleep -Milliseconds 800
}

function Set-WindowGeometry([IntPtr]$hwnd, [int]$widthPx, [int]$heightPx)
{
    [void][AskDroidShots]::SetWindowPos($hwnd, [IntPtr]::Zero, 80, 60, $widthPx, $heightPx,
        ([AskDroidShots]::SWP_NOZORDER -bor [AskDroidShots]::SWP_NOACTIVATE))
}

function Test-Wanted([string]$name)
{
    return (-not $Only) -or ($Only -contains $name)
}

# ---------------------------------------------------------------------------
# run
# ---------------------------------------------------------------------------

try
{
    $running = Get-Process -Name 'AskDroid' -ErrorAction SilentlyContinue
    if ($running) { throw "AskDroid is already running (PID $($running[0].Id)); close it first." }
    if (-not (Test-Path $App)) { throw "App not found: $App" }

    # Capture settings: neutral values, no personal paths, no capture shield
    # (the shield would make the window invisible to PrintWindow).
    $captureSettings = [ordered]@{
        Hotkey                 = 'Ctrl+Alt+D'
        Engine                 = $Engine
        DroidPath              = ''
        PiPath                 = ''
        Model                  = ''
        Reasoning              = ''
        Autonomy               = $Autonomy
        WorkingDirectory       = $DemoWorkingDirectory
        ArchiveFolder          = $demoAnswersDir
        Shield                 = $false
        Topmost                = $false
        SelectedEngine         = $(if ($Engine -eq 'droid') { 1 } else { 0 })
        ResolvedWorkingDirectory = $DemoWorkingDirectory
    }
    $captureSettings | ConvertTo-Json -Depth 4 | Set-Content -Path $settingsPath -Encoding UTF8

    $script:askdroidProcess = Start-Process -FilePath $App -PassThru
    $hudHwnd = Wait-WindowHandle 'Composer' 30000
    $hud = [System.Windows.Automation.AutomationElement]::FromHandle($hudHwnd)

    $scale = [double]([AskDroidShots]::ScaleFor($hudHwnd))
    $widthPx = [int]($HudWidthDip * $scale)
    Write-Host ("scale={0} widthPx={1}" -f $scale, $widthPx)
    Write-Host ("demo answers: {0}" -f $demoAnswersDir)

    Set-WindowGeometry $hudHwnd $widthPx ([int](520 * $scale))
    if (Test-Wanted 'hud-idle')
    {
        Wait-AndSave $hudHwnd 'hud-idle'
    }

    if (Test-Wanted 'hud-answer')
    {
        $composer = Find-ById $hud 'Composer'
        Set-ElementText $composer $Prompt
        Start-Sleep -Milliseconds 300
        $ask = Find-ById $hud 'AskButton'
        Press-Button $ask

        # The Copy button appears only after a turn completes.
        $deadline = (Get-Date).AddSeconds(300)
        $done = $false
        while ((Get-Date) -lt $deadline)
        {
            Start-Sleep -Milliseconds 500
            $copy = Find-ById $hud 'CopyButton'
            $turnError = Find-ById $hud 'TurnErrorTextBlock'
            if ($null -ne $turnError -and -not $turnError.Current.IsOffscreen)
            {
                $turnErrorText = Find-ById $hud 'TurnErrorTextBlock'
                throw "The turn failed: $($turnErrorText.Current.Name)"
            }
            if ($null -ne $copy -and -not $copy.Current.IsOffscreen) { $done = $true; break }
        }
        if (-not $done) { throw 'No answer arrived within 300 s.' }

        # Move the focus off the composer so the capture has no blinking caret.
        try { (Find-ById $hud 'CopyButton').SetFocus() } catch { }
        Start-Sleep -Milliseconds 250

        # Show the answer from its first line, not from the bottom of the scroll.
        $viewer = Find-ById $hud 'TranscriptScrollViewer'
        if ($null -ne $viewer)
        {
            try
            {
                $pattern = $viewer.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
                $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0)
            }
            catch { }
            Start-Sleep -Milliseconds 400
        }

        # Focus stays on Copy, not on the transcript, so no dashed frame is drawn.
        try { (Find-ById $hud 'CopyButton').SetFocus() } catch { }
        Start-Sleep -Milliseconds 300

        Set-WindowGeometry $hudHwnd $widthPx ([int](760 * $scale))
        Wait-AndSave $hudHwnd 'hud-answer'
    }

    if (Test-Wanted 'history')
    {
        # A second neutral session keeps the list readable without inventing data.
        Press-Button (Find-ById $hud 'NewButton')
        Start-Sleep -Milliseconds 500
        Set-ElementText (Find-ById $hud 'Composer') $SecondPrompt
        Start-Sleep -Milliseconds 300
        Press-Button (Find-ById $hud 'AskButton')

        $deadline = (Get-Date).AddSeconds(300)
        $secondDone = $false
        while ((Get-Date) -lt $deadline)
        {
            Start-Sleep -Milliseconds 500
            $copy = Find-ById $hud 'CopyButton'
            if ($null -ne $copy -and -not $copy.Current.IsOffscreen) { $secondDone = $true; break }
        }
        if (-not $secondDone) { throw 'The second turn did not finish within 300 s.' }

        Press-Button (Find-ById $hud 'HistoryButton')
        $hwnd = Wait-WindowHandle 'SessionsList' 20000 $hudHwnd
        if ($hwnd -eq $hudHwnd) { throw 'The history window resolved to the HUD.' }
        $history = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)

        # Wait for at least one row, so the list is not captured mid-load.
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline)
        {
            $list = Find-ById $history 'SessionsList'
            $rows = $list.FindAll([System.Windows.Automation.TreeScope]::Children,
                [System.Windows.Automation.Condition]::TrueCondition)
            if ($rows.Count -gt 0) { break }
            Start-Sleep -Milliseconds 250
        }

        Set-WindowGeometry $hwnd ([int](620 * $scale)) ([int](560 * $scale))
        Wait-AndSave $hwnd 'history'

        if (Test-Wanted 'resumed')
        {
            # Continue the newest session so the HUD restores its transcript.
            $list = Find-ById $history 'SessionsList'
            $rows = $list.FindAll([System.Windows.Automation.TreeScope]::Children,
                [System.Windows.Automation.Condition]::TrueCondition)
            if ($rows.Count -eq 0) { throw 'No session to resume.' }
            $selection = $rows[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            $selection.Select()
            Start-Sleep -Milliseconds 300
            Press-Button (Find-ById $history 'ContinueButton')

            # The dialog closes once the session is loaded; the newest turn is
            # restored as the current one, so wait for the dialog to disappear
            # and for the transcript text to arrive.
            $deadline = (Get-Date).AddSeconds(90)
            $restored = $false
            while ((Get-Date) -lt $deadline)
            {
                Start-Sleep -Milliseconds 500
                $open = ([AskDroidShots]::ProcessWindows($script:askdroidProcess.Id) | Where-Object { $_ -eq $hwnd })
                if (-not $open) { $restored = $true; break }
            }
            if (-not $restored) { throw 'The session history window did not close after Continue.' }
            Start-Sleep -Milliseconds 1500

            try { (Find-ById $hud 'NewButton').SetFocus() } catch { }
            Start-Sleep -Milliseconds 250
            Set-WindowGeometry $hudHwnd $widthPx ([int](760 * $scale))
            Wait-AndSave $hudHwnd 'hud-resumed'
        }
        else
        {
            Close-Window $history 'CloseButton'
        }
    }

    if (Test-Wanted 'hud-settings')
    {
        Press-Button (Find-ById $hud 'GearButton')
        $hwnd = Wait-WindowHandle 'HotkeyBox' 20000 $hudHwnd
        if ($hwnd -eq $hudHwnd) { throw 'The settings window resolved to the HUD.' }
        $settings = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
        Set-WindowGeometry $hwnd ([int](540 * $scale)) ([int](760 * $scale))
        Wait-AndSave $hwnd 'hud-settings'
        Close-Window $settings 'CloseButton'
    }
}
finally
{
    if ($script:askdroidProcess -and -not $script:askdroidProcess.HasExited -and -not $KeepRunning)
    {
        [void]$script:askdroidProcess.CloseMainWindow()
        if (-not $script:askdroidProcess.WaitForExit(5000)) { Stop-Process -Id $script:askdroidProcess.Id -Force -ErrorAction SilentlyContinue }
    }

    # Restore the user's own settings and window position.
    foreach ($file in @($settingsPath, $placementPath))
    {
        $savedCopy = Join-Path $backupDir (Split-Path $file -Leaf)
        if (Test-Path $savedCopy) { Copy-Item $savedCopy $file -Force }
        elseif (Test-Path $file) { Remove-Item $file -Force }
    }

    # The demo's answer folder is one this run owns, so it goes away whole.
    $demoFiles = 0
    if (Test-Path $demoAnswersDir)
    {
        $demoFiles = @(Get-ChildItem $demoAnswersDir -File).Count
    }
    Remove-Item $demoAnswersDir -Recurse -Force -ErrorAction SilentlyContinue

    # The real answers folder is only read, never cleaned. Say so if anything
    # appeared there, so a stray write cannot pass unnoticed.
    if (Test-Path $realAnswersDir)
    {
        $appeared = @(Get-ChildItem $realAnswersDir -File |
            Where-Object { $realAnswersBefore -notcontains $_.FullName } |
            ForEach-Object { $_.Name })
        $script:strayWrites = $appeared.Count
        if ($appeared.Count -gt 0)
        {
            Write-Host ''
            Write-Host ("WARNING: the real answers folder gained {0} file(s) during the run:" -f $appeared.Count)
            foreach ($name in $appeared) { Write-Host ("  " + $name) }
            Write-Host 'They were left in place; the capture must not write there.'
        }
    }

    Remove-Item $backupDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host ("captured: " + ($script:saved -join ', '))
Write-Host ("output:   " + (Resolve-Path $OutDir))
Write-Host ("demo answer files removed with {0}: {1}" -f $demoAnswersDir, $demoFiles)
if ($script:strayWrites -eq 0)
{
    Write-Host ("real answers folder untouched: {0}" -f $realAnswersDir)
}
if ($script:skipped.Count -gt 0)
{
    Write-Host ''
    Write-Host ("skipped:  " + ($script:skipped -join '; ') + " (no window-only capture was possible; no desktop grab was used)")
    exit 1
}
