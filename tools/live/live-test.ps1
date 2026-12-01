# Live checks of what unit tests can't reach: closing apps that ask a question first, the tray menu, the quit dialog,
# the command line, "Ask me" and starting up in gaming mode. Run after `dotnet build VibeShift.sln -c Release`, with
# Windows PowerShell 5.1 (it compiles a small stand-in app).
#
# Safe to run next to your own VibeShift: every copy started here gets its own data folder (VIBESHIFT_DATA), which
# also gives it its own single-instance lock, and every close toggle in that folder is off, so nothing of yours is
# closed. The only apps opened and closed are Windows' Character Map and AsksToSave.exe, a stand-in built into the
# test folder. Their windows, tray menus and the quit dialog do show on screen for a moment, so it refuses to run
# while a game is running.
param([switch]$ClosingOnly) # only "Apps that ask before closing", the first section
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5) { throw 'Run this with Windows PowerShell 5.1: it compiles the stand-in app with Add-Type' }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$exe = Join-Path $repo 'src\VibeShift\bin\Release\net10.0-windows\VibeShift.exe'
if (-not (Test-Path $exe)) { throw "Build first: $exe is missing" }
# Looked at again before every section: a game can start while this runs (it did on 2026-11-30, a minute into a
# six-minute run), and the windows these checks open must not keep coming up over it. A game running also fails
# the checks that wait for "the game" to start or close.
$oldData = $env:VIBESHIFT_DATA
function Stop-IfGame {
    # With your own data folder, not the test's: game-now.fsx also counts the games on your My games list.
    $testData = $env:VIBESHIFT_DATA
    $env:VIBESHIFT_DATA = $oldData
    try { & dotnet fsi (Join-Path $PSScriptRoot 'game-now.fsx') | Out-Null }
    finally { $env:VIBESHIFT_DATA = $testData }
    if ($LASTEXITCODE -ne 0) { throw 'A game is running: not popping test windows over it. Run this again once it has closed.' }
}
Stop-IfGame
if (Get-Process charmap -ErrorAction SilentlyContinue) { throw 'Character Map is already open: close it first (the test opens and closes it)' }
$charmap = Join-Path $env:WINDIR 'System32\charmap.exe'
# Every built-in row is switched off below. A row added to the catalog and not to this list would be closed for real.
$builtInIds = 'claude-desktop,chatgpt,cursor,windsurf,antigravity,kiro,zed,copilot,m365copilot,ollama,lmstudio,mcp,vscode,visualstudio,docker-wsl,cli-agents,browsers,wallpaper-engine,powertoys,widgets'.Split(',')
$catalogIds = [regex]::Matches((Get-Content (Join-Path $repo 'src\VibeShift.Core\Catalog\Catalog.cs') -Raw), 'new\("([a-z0-9-]+)",') | ForEach-Object { $_.Groups[1].Value }
$unknown = @($catalogIds | Where-Object { $builtInIds -notcontains $_ })
if ($catalogIds.Count -eq 0 -or $unknown.Count -gt 0) { throw "Catalog rows this script doesn't switch off: $($unknown -join ', ') (add them to `$builtInIds)" }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class TrayPoke {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    public static int ForegroundPid() { uint p; GetWindowThreadProcessId(GetForegroundWindow(), out p); return (int)p; }
    public static bool Front(IntPtr h) { return SetForegroundWindow(h); }
    // WinForms NotifyIcon's callback message (WM_USER + 1024) with WM_RBUTTONUP opens THAT process's tray menu:
    // no mouse, no hunting for the icon, and never another copy's menu.
    public static int RightClick(int pid) {
        var hits = new List<IntPtr>();
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            var c = new StringBuilder(256); GetClassName(h, c, 256);
            if (p == pid && c.ToString().StartsWith("WindowsForms10.Window.0.")) hits.Add(h);
            return true;
        }, IntPtr.Zero);
        foreach (var h in hits) PostMessage(h, 0x0400 + 1024, IntPtr.Zero, (IntPtr)0x0205);
        return hits.Count;
    }
}
'@
# What a screen reader would be told: the name of every live region that says it has changed, in order.
Add-Type -ReferencedAssemblies UIAutomationClient, UIAutomationTypes, WindowsBase -TypeDefinition @'
using System; using System.Collections.Concurrent; using System.Windows.Automation;
public static class Heard {
    public static readonly ConcurrentQueue<string> Said = new ConcurrentQueue<string>();
    public static void Listen(AutomationElement window) {
        Automation.AddAutomationEventHandler(AutomationElementIdentifiers.LiveRegionChangedEvent, window, TreeScope.Subtree,
            delegate(object sender, AutomationEventArgs e) { try { Said.Enqueue(((AutomationElement)sender).Current.Name); } catch { } });
    }
    public static void Stop() { Automation.RemoveAllEventHandlers(); }
}
'@
$ae = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]
# An element of the test copy by name: its top-level windows first (fast), then inside them. Never another process.
function Find($procId, $name, $seconds = 10) {
    $mine = New-Object System.Windows.Automation.PropertyCondition($ae::ProcessIdProperty, $procId)
    $named = New-Object System.Windows.Automation.PropertyCondition($ae::NameProperty, $name)
    foreach ($i in 1..($seconds * 10)) {
        foreach ($top in $ae::RootElement.FindAll($scope::Children, $mine)) {
            if ($top.Current.Name -eq $name) { return $top }
            $hit = $top.FindFirst($scope::Descendants, $named)
            if ($hit) { return $hit }
        }
        Start-Sleep -Milliseconds 100
    }
    throw "'$name' not found in process $procId"
}
function Click($el) { $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function TrayMenu($proc, $item) {
    if ([TrayPoke]::RightClick($proc.Id) -eq 0) { throw 'no tray window found' }
    Find $proc.Id $item
}
function Wait-Until($seconds, [scriptblock]$condition) {
    foreach ($i in 1..($seconds * 4)) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 250 }
    $false
}

$dir = Join-Path $env:TEMP ('vibeshift-live-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir | Out-Null
$env:VIBESHIFT_DATA = $dir
$session = Join-Path $dir 'session.json'
$log = Join-Path $dir 'vibeshift.log'
$failed = New-Object System.Collections.Generic.List[string]
function Check($name, $ok) { if ($ok) { "  ok    $name" } else { "  FAIL  $name"; $failed.Add($name) } }
function Logged($text) { (Test-Path $log) -and [bool](Select-String -Path $log -SimpleMatch $text -Quiet) }

function Write-Settings($extra = @{}) {
    $toggles = [ordered]@{}; foreach ($i in $builtInIds) { $toggles[$i] = $false }
    $s = [ordered]@{ SchemaVersion = 2; Theme = 'Dark'; Toggles = $toggles; VibeApps = @(); GameApps = @(); MyGames = @()
                     AutoMode = $false; AskOnGameStart = $false; ReturnWhenGameCloses = $false; Hotkeys = $false; StartWithWindows = $false }
    foreach ($k in $extra.Keys) { $s[$k] = $extra[$k] }
    $s | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'settings.json') -Encoding UTF8
}
function Write-Session($startedUtc, [switch]$Automatic) {
    [ordered]@{ StartedUtc = $startedUtc.ToString('o'); Automatic = [bool]$Automatic
                Closed = @([ordered]@{ EntryId = 'test-charmap'; Name = 'Character Map'; ExePath = $charmap; Aumid = $null })
                ClosedEntryIds = @('test-charmap') } | ConvertTo-Json -Depth 5 | Set-Content $session -Encoding UTF8
}
# Start-Copy @() starts it with its window. (Start-Process refuses an empty -ArgumentList, so it is left out then.)
function Start-Copy([string[]]$arguments = @('--tray')) {
    $start = @{ FilePath = $exe; PassThru = $true }
    if ($arguments.Count -gt 0) { $start.ArgumentList = $arguments }
    $p = Start-Process @start
    $null = $p.Handle
    Start-Sleep 6
    if ($p.HasExited) { throw 'the test copy exited on start' }
    if (Test-Path (Join-Path $dir 'settings.json.bad')) { Stop-Copy $p; throw 'the test settings were rejected, so defaults (with real apps on) applied' }
    $p
}
function Stop-Copy($p) { if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force; $p.WaitForExit(5000) | Out-Null } }
function Close-Charmap { Get-Process charmap -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
function Reset { Remove-Item $session, $log -ErrorAction SilentlyContinue }

# The stand-in for an app VibeShift closes. Its first argument says what it does when asked to close:
#   ask     puts up a "Save changes?" box and stays open          inline  refuses, asking inside its own window
#   freeze  stops answering                                       hide    hides its window (as a tray app does)
#   cloak   hides its window by cloaking it                       cloaked its window is cloaked from the start
#           (PowerToys' Command Palette does both), and it closes when asked
#   two     has two windows and closes both                       (nothing) closes
# Closing by itself (not being ended) leaves AsksToSave.exe.closed behind.
$standIn = Join-Path $dir 'AsksToSave.exe'
Add-Type -OutputAssembly $standIn -OutputType WindowsApplication -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Runtime.InteropServices; using System.Threading; using System.Windows.Forms;
public class QuietForm : Form { protected override bool ShowWithoutActivation { get { return true; } } }
public static class AsksToSave {
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    static int open;
    static void Window(string mode, string title) {
        var f = new QuietForm { Text = title, Width = 380, Height = 140, StartPosition = FormStartPosition.CenterScreen };
        var label = new Label { Text = "VibeShift live test (" + mode + ")", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        f.Controls.Add(label);
        bool asking = false;
        f.FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (mode == "ask") {
                e.Cancel = true;
                if (asking) return;
                asking = true;
                MessageBox.Show(f, "Save changes to Untitled?", "AsksToSave", MessageBoxButtons.YesNoCancel);
                asking = false;
            }
            else if (mode == "inline") { e.Cancel = true; label.Text = "Save changes? (asked inside the window)"; }
            else if (mode == "freeze") Thread.Sleep(Timeout.Infinite);
            else if (mode == "hide") { e.Cancel = true; f.Hide(); }
            else if (mode == "cloak") { e.Cancel = true; int on = 1; DwmSetWindowAttribute(f.Handle, 13, ref on, 4); }
        };
        f.FormClosed += delegate { if (--open == 0) Application.ExitThread(); };
        open++;
        f.Show();
        if (mode == "cloaked") { int on = 1; DwmSetWindowAttribute(f.Handle, 13, ref on, 4); }
    }
    [STAThread] public static void Main(string[] args) {
        string mode = args.Length > 0 ? args[0] : "plain";
        Application.EnableVisualStyles();
        Window(mode, "AsksToSave");
        if (mode == "two") Window(mode, "AsksToSave (second window)");
        Application.Run();
        System.IO.File.WriteAllText(System.Reflection.Assembly.GetExecutingAssembly().Location + ".closed", mode);
    }
}
'@
function Close-StandIns { Get-Process AsksToSave -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $standIn } | Stop-Process -Force -ErrorAction SilentlyContinue }
function StandIns { @(Get-Process AsksToSave -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $standIn }) }
# Starts a copy with the stand-in as an app to close, opens the stand-in in $mode and waits for $switch (a script
# block that starts a switch to gaming mode) to finish. The stand-in starts after the copy: a copy started from a
# terminal inside a job spares what was in that job before it.
function Switch-With($mode, $extra = @{}, [scriptblock]$switch = { & $exe --gaming }, $done = 'Gaming mode (manual)') {
    Reset; Write-Settings (@{ CustomApps = @($standIn); ForceCloseSeconds = 3 } + $extra)
    $script:vs = Start-Copy
    $app = Start-Process $standIn -ArgumentList $mode -PassThru; $null = $app.Handle
    Start-Sleep 1
    & $switch
    if (-not (Wait-Until 45 { Logged $done })) { throw "the switch with the stand-in in '$mode' mode never finished" }
    $app
}
$leftOpen = 'Left open (asked a question): [AsksToSave]'

$vs = $null
try {
    'Apps that ask before closing'
    Stop-IfGame
    $app = Switch-With 'ask'
    Check 'an app showing "Save changes?" is left open, and logged' (-not $app.HasExited -and (Logged $leftOpen))
    Check '...and the log says a box was on top of its window' ((Logged 'Still open after being asked to close: AsksToSave, showing ') -and (Logged '; on top of it: #32770'))
    $left = @((Get-Content $session -Raw | ConvertFrom-Json).LeftOpen)
    Check '...and the session says which row' ($left.Count -eq 1 -and $left[0] -like 'custom:*askstosave.exe')
    & $exe # a second start shows the running copy's window
    $said = $false
    try { $said = [bool](Find $vs.Id 'Still open: AsksToSave. It asked a question instead of closing.' 15) -and [bool](Find $vs.Id 'asked a question' 5) } catch { }
    Check '...and Home says so, under the button and on the app''s row' $said
    & $exe --coding
    $back = Wait-Until 20 { -not (Test-Path $session) }
    Start-Sleep 3 # an app reopened through Explorer starts a moment later
    Check '...and switching back does not open a second one' ($back -and (StandIns).Count -eq 1)
    Stop-Copy $vs; Close-StandIns
    $app = Switch-With 'inline'
    Check 'an app asking inside its own window is left open' (-not $app.HasExited -and (Logged $leftOpen))
    Check '...and the log says nothing was on top of its window' (Logged '; on top of it: nothing')
    Stop-Copy $vs; Close-StandIns
    $app = Switch-With 'freeze'
    Check 'a frozen app is force-closed' ($app.WaitForExit(3000) -and -not (Logged 'Left open'))
    Stop-Copy $vs; Close-StandIns
    $app = Switch-With 'hide'
    Check 'an app that hides its window is force-closed' ($app.WaitForExit(3000) -and -not (Logged 'Left open'))
    Stop-Copy $vs; Close-StandIns
    $app = Switch-With 'cloak'
    Check 'an app that cloaks its window is force-closed' ($app.WaitForExit(3000) -and -not (Logged 'Left open'))
    Stop-Copy $vs; Close-StandIns
    $app = Switch-With 'cloaked'
    Check 'an app whose window was cloaked all along is still asked, and closes by itself' ($app.WaitForExit(3000) -and (Test-Path "$standIn.closed") -and -not (Logged 'Left open'))
    Stop-Copy $vs; Close-StandIns
    $app = Switch-With 'two'
    Check 'an app with two windows and no question closes completely' ($app.WaitForExit(3000) -and -not (Logged 'Left open'))
    Stop-Copy $vs; Close-StandIns
    $app = Switch-With 'ask' @{ KeepAppsThatAsk = $false }
    Check 'with the setting off, an app that asks is force-closed' ($app.WaitForExit(3000) -and -not (Logged 'Left open'))
    Stop-Copy $vs; Close-StandIns
    Stop-IfGame
    # Game apps: the stand-in is opened for gaming, and closed again on the way back only when that is switched on.
    $gameApp = 'custom:' + $standIn.ToLowerInvariant()
    foreach ($closeAfter in $true, $false) {
        Reset; Remove-Item "$standIn.closed" -ErrorAction SilentlyContinue
        Write-Settings @{ CustomApps = @($standIn); GameApps = @($gameApp); CloseGameAppsAfter = $closeAfter; ForceCloseSeconds = 3 }
        $vs = Start-Copy
        & $exe --gaming
        if (-not (Wait-Until 45 { Logged 'Gaming mode (manual)' })) { throw 'the switch with a game app never finished' }
        $opened = Wait-Until 20 { (StandIns).Count -eq 1 }
        & $exe --coding
        $back = Wait-Until 30 { -not (Test-Path $session) }
        if ($closeAfter) {
            Check 'a game app VibeShift opened is closed again on the way back, when that is switched on' ($opened -and $back -and (Wait-Until 10 { (StandIns).Count -eq 0 }) -and (Test-Path "$standIn.closed") -and (Logged 'Game apps: closed [AsksToSave]'))
        } else {
            Start-Sleep 2
            Check '...and left open when it is not' ($opened -and $back -and (StandIns).Count -eq 1 -and -not (Logged 'Game apps: closed'))
        }
        Stop-Copy $vs; Close-StandIns
    }
    # Auto mode: Character Map is the "game", in front if Windows allows it. Nobody answers the question, and it must
    # not end up in front of the game. Windows lets a background app come forward once the PC has been idle for a
    # few minutes, which is when this run exercises VibeShift putting the game back: the note says which happened.
    $app = Switch-With 'ask' @{ AutoMode = $true; MyGames = @($charmap) } {
        $game = Start-Process $charmap -PassThru; Start-Sleep 2; [void][TrayPoke]::Front($game.MainWindowHandle)
    } 'Gaming mode (auto)'
    Check 'Auto mode asks too: the app is left open' (-not $app.HasExited -and (Logged $leftOpen))
    $played = @((Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json).GamesPlayed.PSObject.Properties.Name)
    Check '...and the game it saw is remembered as played, for the Play button' ($played.Count -eq 1 -and $played[0] -like 'exe:*charmap.exe')
    $front = [TrayPoke]::ForegroundPid()
    Check '...and its question is not in front of the game' ($front -ne $app.Id)
    if (Logged 'An app came to the front with a question') {
        Check '...it came to the front, and the game was put back' ($front -eq (Get-Process charmap).Id)
    } else { '  note  the question never came to the front (the PC was in use), so putting the game back was not exercised' }
    # Reset: the copy was in gaming mode, and the next one must start in vibe coding mode.
    Stop-Copy $vs; Close-StandIns; Close-Charmap; Reset
    if ($ClosingOnly) {
        if ($failed.Count -gt 0) { throw "$($failed.Count) live check(s) failed: $($failed -join '; ')" }
        'The closing checks passed. The other sections were not run.'
        return
    }

    'Closing the window'
    Stop-IfGame
    Reset; Write-Settings
    $vs = Start-Copy @()
    $top = $ae::RootElement.FindFirst($scope::Children, (New-Object System.Windows.Automation.PropertyCondition($ae::ProcessIdProperty, $vs.Id)))
    $top.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    $told = { (Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json).ToldAboutTray -eq $true }
    Check 'closing the window keeps VibeShift running, and the first time is remembered as said' ((Wait-Until 10 $told) -and -not $vs.HasExited)
    Stop-Copy $vs

    'What a screen reader hears'
    Stop-IfGame
    # The listener takes the window and nothing below it: nothing inside has been looked at when the switch starts,
    # which is how a screen reader that has only just been turned on finds it.
    Reset; Write-Settings @{ CustomApps = @($standIn); ForceCloseSeconds = 3 }
    $vs = Start-Copy @()
    $app = Start-Process $standIn -PassThru; $null = $app.Handle
    Start-Sleep 1
    [Heard]::Listen($ae::RootElement.FindFirst($scope::Children, (New-Object System.Windows.Automation.PropertyCondition($ae::ProcessIdProperty, $vs.Id))))
    $said = { @([Heard]::Said.ToArray()) }
    & $exe --gaming
    Check 'a switch to gaming mode is said aloud: the step it is on, then how it ended' ((Wait-Until 45 { (& $said) -like 'Gaming mode. Freed *' }) -and ((& $said) -contains 'Closing 1 app...'))
    & $exe --coding
    Check '...and so is the switch back, with what it opened' (Wait-Until 45 { (& $said) -contains 'Vibe coding mode. Opened AsksToSave.' })
    # One app closed and opened again from the tray's AI apps menu, which is the Vibe page's switch for it. That menu
    # also lists your own AI apps: nothing in it is ever clicked but the menu item with the stand-in's name.
    $menuItem = {
        param($name)
        $named = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition($ae::NameProperty, $name)),
            (New-Object System.Windows.Automation.PropertyCondition($ae::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)))
        $mine = New-Object System.Windows.Automation.PropertyCondition($ae::ProcessIdProperty, $vs.Id)
        foreach ($i in 1..100) {
            foreach ($top in $ae::RootElement.FindAll($scope::Children, $mine)) { $hit = $top.FindFirst($scope::Descendants, $named); if ($hit) { return $hit } }
            Start-Sleep -Milliseconds 100
        }
        throw "no menu item '$name' in the test copy's menus"
    }
    if (Wait-Until 15 { (StandIns).Count -eq 1 }) {
        foreach ($heardNext in 'Closed AsksToSave.', 'Opened AsksToSave.') {
            $menu = TrayMenu $vs 'AI apps'
            $expand = $null
            if ($menu.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expand)) { $expand.Expand() } else { Click $menu }
            Click (& $menuItem 'AsksToSave')
            Check "one app switched from the tray is said aloud too: $heardNext" (Wait-Until 30 { (& $said) -contains $heardNext })
            Start-Sleep 2
        }
    } else { '  note  the stand-in was not running again after the switch back, so switching one app was not exercised' }
    "  note  heard: $((& $said) -join ' | ')"
    [Heard]::Stop()
    Start-Sleep 3 # the stand-in, reopened through Explorer, starts a moment later
    Stop-Copy $vs; Close-StandIns

    'Was it a game?'
    Stop-IfGame
    # Noticing the full-screen program takes one that holds real graphics memory, which no stand-in here does. What is
    # checked: the question on Home, and what its two answers do.
    $hades = 'D:\Games\Hades\Hades.exe'; $celeste = 'D:\Games\Celeste\Celeste.exe'
    Reset; Write-Settings @{ GameGuesses = @($hades, $celeste) }
    $vs = Start-Copy @()
    $saved = { Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json }
    $sees = { param($name) try { [bool](Find $vs.Id $name 10) } catch { $false } }
    Check 'Home asks about a program that looked like a game' (& $sees 'Was Hades a game?')
    Click (Find $vs.Id 'Hades is a game: add it to My games')
    Check 'Yes puts it on My games, and the next one is asked about' ((Wait-Until 10 { @((& $saved).MyGames) -contains $hades -and @((& $saved).GameGuesses).Count -eq 1 }) -and (& $sees 'Was Celeste a game?'))
    Click (Find $vs.Id 'Celeste is not a game')
    Check 'No puts it under Not games, and nothing is left to ask' (Wait-Until 10 { @((& $saved).NotGames) -contains $celeste -and @((& $saved).GameGuesses).Count -eq 0 })
    Stop-Copy $vs

    'A game Auto mode is leaving alone'
    Stop-IfGame
    # Auto mode switches for Character Map (the "game"), the switch back is made by hand while it still runs, and Home
    # must say why nothing is closing now. When the game closes, the line goes.
    Reset; Write-Settings @{ AutoMode = $true; MyGames = @($charmap) }
    $vs = Start-Copy @()
    Start-Process $charmap
    if (-not (Wait-Until 40 { Logged 'Gaming mode (auto)' })) { throw 'Auto mode never switched for Character Map' }
    & $exe --coding
    $line = 'charmap is running. Auto mode is leaving it alone until it closes.'
    $there = { try { [bool](Find $vs.Id $line 1) } catch { $false } }
    Check 'Home says the game is being left alone' ((Wait-Until 30 { Logged 'Auto mode: leaving charmap alone' }) -and (Wait-Until 15 $there))
    Close-Charmap
    Check '...and stops saying so once it has closed' (Wait-Until 20 { -not (& $there) })
    Stop-Copy $vs; Close-Charmap; Reset

    'Copy details for a bug report'
    Stop-IfGame
    # The link writes the clipboard. What was on it is put back afterwards; if that is something this script can't put
    # back (a picture, files), or the clipboard can't be read at all (Windows blocks it while the PC is locked), the
    # link is not clicked.
    Add-Type -AssemblyName System.Windows.Forms
    $before = $null; $clipboard = 'text'
    try {
        # Plain text can be put back as it was. Anything richer (formatted text, cells, a picture, files) can't.
        $data = [System.Windows.Forms.Clipboard]::GetDataObject()
        $formats = @(); if ($data) { $formats = @($data.GetFormats()) }
        if (@($formats | Where-Object { 'Text', 'UnicodeText', 'System.String', 'OEMText', 'Locale' -notcontains $_ }).Count -gt 0) { $clipboard = 'other' }
        else { $before = Get-Clipboard -Raw }
    } catch { $clipboard = 'unreadable' }
    if ($clipboard -eq 'other') { '  note  the clipboard holds something other than plain text, which could not be put back: the link was not clicked' }
    elseif ($clipboard -eq 'unreadable') { '  note  the clipboard could not be read (Windows blocks it while the PC is locked): the link was not clicked' }
    else {
        # A switch there and back first, so the log has a path in it (the stand-in's, under the user folder).
        Reset; Write-Settings @{ CustomApps = @($standIn); AutoMode = $true; ForceCloseSeconds = 3 }
        $vs = Start-Copy @()
        $app = Start-Process $standIn -PassThru; $null = $app.Handle
        Start-Sleep 1
        & $exe --gaming
        if (-not (Wait-Until 45 { Logged 'Gaming mode (manual)' })) { throw 'the switch before copying never finished' }
        & $exe --coding
        if (-not (Wait-Until 45 { Logged 'Vibe coding mode' })) { throw 'the switch back before copying never finished' }
        try {
            (Find $vs.Id 'Settings').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Click (Find $vs.Id 'Copy details for a bug report')
            $copied = Wait-Until 5 { try { (Get-Clipboard -Raw) -like 'VibeShift *' } catch { $false } }
            $text = [string](Get-Clipboard -Raw)
        } finally {
            if ([string]::IsNullOrEmpty($before)) { try { [System.Windows.Forms.Clipboard]::Clear() } catch { } } else { Set-Clipboard -Value $before }
        }
        Check 'the link copies the build, the Windows version, the mode, the settings and the log' ($copied -and $text -match '(?m)^Windows \d' -and $text -match '(?m)^In vibe coding mode\r?$' -and $text -match '(?m)^On: Auto mode' -and $text -match 'VibeShift \S+ started' -and $text -match 'Gaming mode \(manual\)')
        Check '...with the user folder taken out of the paths' ($text -match '%USERPROFILE%' -and $text -notmatch [regex]::Escape($env:USERPROFILE) -and $text -notmatch ('\\' + [regex]::Escape($env:USERNAME) + '\\'))
        $said = $false; try { $said = [bool](Find $vs.Id 'Copied. Paste it into your report' 5) } catch { }
        Check '...and says it has' $said
        Start-Sleep 3 # the stand-in, reopened through Explorer, starts a moment later
        Stop-Copy $vs; Close-StandIns; Reset
    }

    'Graphics memory freed'
    Stop-IfGame
    # A stand-in that really holds graphics memory: a WPF window with enough screen-sized pictures stacked in it to add
    # up to about 700 MB. It sits far off the screen, so nothing is seen of it. VibeShift closes it for gaming, and what
    # it held must be in the session, in the log and on Home's FREED tile. On a PC whose graphics driver doesn't count
    # memory by program (or with no graphics card: a build machine), the stand-in holds none and this part is left out.
    $hog = Join-Path $dir 'GpuHolder.exe'
    Add-Type -OutputAssembly $hog -OutputType WindowsApplication -ReferencedAssemblies PresentationFramework, PresentationCore, WindowsBase, System.Xaml -TypeDefinition @'
using System; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging;
public static class GpuHolder {
    [STAThread] public static void Main() {
        int w = (int)SystemParameters.PrimaryScreenWidth, h = (int)SystemParameters.PrimaryScreenHeight;
        var grid = new Grid();
        int layers = (int)((700L << 20) / ((long)w * h * 4)) + 1;
        for (int i = 0; i < layers; i++)
            grid.Children.Add(new Image { Source = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null), Stretch = Stretch.Fill, Opacity = 0.02 });
        var win = new Window { Title = "GpuHolder", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false,
                               Left = -3 * w, Top = -3 * h, Width = w, Height = h, Background = Brushes.Black, Content = grid };
        new Application().Run(win);
    }
}
'@
    Reset; Write-Settings @{ CustomApps = @($hog); ForceCloseSeconds = 3 }
    $vs = Start-Copy @()
    $holder = Start-Process $hog -PassThru; $null = $holder.Handle
    $held = { try { ((Get-Counter "\GPU Process Memory(pid_$($holder.Id)_*)\Dedicated Usage" -ErrorAction Stop).CounterSamples | Measure-Object CookedValue -Sum).Sum } catch { 0 } }
    if (-not (Wait-Until 20 { (& $held) -gt 300MB })) {
        "  note  the stand-in holds no graphics memory to speak of here ($([math]::Round((& $held) / 1MB)) MB): the freed-memory line was not exercised"
        Stop-Process -Id $holder.Id -Force -ErrorAction SilentlyContinue
    } else {
        $heldMB = [math]::Round((& $held) / 1MB)
        Start-Sleep 4 # a refresh, so Home's CAN FREE has seen it
        & $exe --gaming
        if (-not (Wait-Until 45 { Logged 'Gaming mode (manual)' })) { throw 'the switch with the graphics-memory stand-in never finished' }
        $s = Get-Content $session -Raw | ConvertFrom-Json
        Check "an app holding $heldMB MB of graphics memory: what it held is written down when it is closed" ($holder.WaitForExit(5000) -and $s.KilledGpuBytes -gt 300MB -and [math]::Abs($s.KilledGpuBytes / 1MB - $heldMB) -lt 200)
        $top = $ae::RootElement.FindFirst($scope::Children, (New-Object System.Windows.Automation.PropertyCondition($ae::ProcessIdProperty, $vs.Id)))
        $shown = { @($top.FindAll($scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -match '^\+ [\d.]+ (MB|GB) GPU$' }) }
        Check '...and Home''s FREED tile shows it' (Wait-Until 15 { (& $shown).Count -ge 1 })
        "  note  the tile says: $((& $shown) -join ', ')"
        & $exe --coding
        Wait-Until 30 { -not (Test-Path $session) } | Out-Null
        Start-Sleep 3 # the stand-in, reopened through Explorer, starts a moment later
    }
    Stop-Copy $vs
    Get-Process GpuHolder -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $hog } | Stop-Process -Force -ErrorAction SilentlyContinue
    Reset

    'What''s new, after an update'
    Stop-IfGame
    # The link is looked for, never clicked: a click opens the release notes in a browser.
    $version = ((Get-Item $exe).VersionInfo.ProductVersion -split '\+')[0]
    Reset; Write-Settings @{ LastRunVersion = '1.0.0' }
    $vs = Start-Copy @()
    $link = { try { [bool](Find $vs.Id "What's new in $version" 6) } catch { $false } }
    Check "the first start of a newer copy shows ""What's new in $version"" on Home" (& $link)
    Stop-Copy $vs
    $vs = Start-Copy @()
    Start-Sleep 2
    Check '...and the next start does not' (-not (& $link))
    Stop-Copy $vs

    'Quit from the tray'
    Stop-IfGame
    Write-Settings
    $vs = Start-Copy
    Click (TrayMenu $vs 'Quit')
    Check 'vibe coding mode: Quit exits with no dialog' ($vs.WaitForExit(10000))

    Write-Session ([DateTime]::UtcNow)
    $vs = Start-Copy
    Click (TrayMenu $vs 'Quit')
    $dialog = Find $vs.Id 'Quit VibeShift'
    $body = $dialog.FindAll($scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -like "You're in gaming mode*" }
    Check 'gaming mode: the dialog names the closed app' ($body -like '*Character Map is still closed*')
    Click (Find $vs.Id 'Cancel')
    Start-Sleep 2
    Check 'Cancel: still running, session kept' (-not $vs.HasExited -and (Test-Path $session))
    Click (TrayMenu $vs 'Quit')
    Click (Find $vs.Id 'Reopen and quit')
    $exited = $vs.WaitForExit(20000)
    # Started from a terminal that sits in a job (an AI app's), the copy reopens apps through Explorer, which starts
    # them a moment after VibeShift has gone: wait for it.
    Check 'Reopen and quit: Character Map reopened, session cleared, exited' ($exited -and (Wait-Until 10 { Get-Process charmap -ErrorAction SilentlyContinue }) -and -not (Test-Path $session))
    Close-Charmap
    Write-Session ([DateTime]::UtcNow)
    $vs = Start-Copy
    Click (TrayMenu $vs 'Quit')
    Click (Find $vs.Id 'Quit anyway')
    Check 'Quit anyway: exited, session kept, nothing reopened' ($vs.WaitForExit(10000) -and (Test-Path $session) -and -not (Get-Process charmap -ErrorAction SilentlyContinue))
    Check 'both kinds of quit are logged' ((Logged 'Quit in gaming mode: apps left closed') -and [bool](Select-String -Path $log -Pattern '  Quit$' -Quiet))

    'Command line'
    Stop-IfGame
    Reset; Write-Settings
    $vs = Start-Copy
    & $exe --gaming; Check '--gaming switches the running copy to gaming mode' (Wait-Until 20 { Test-Path $session })
    & $exe --gaming; Start-Sleep 4; Check '--gaming again changes nothing' (Test-Path $session)
    & $exe --coding; Check '--coding switches back' (Wait-Until 20 { -not (Test-Path $session) })
    & $exe --toggle; Check '--toggle switches to gaming' (Wait-Until 20 { Test-Path $session })
    # session.json is written as a switch starts. A toggle sent before it ends means "the other mode" as things stood,
    # so it wouldn't undo it: wait for the switch to finish, as someone watching the tray would.
    $switched = { @(Select-String -Path $log -SimpleMatch 'Gaming mode (manual)').Count -ge 2 }
    Check '...and finishes' (Wait-Until 20 $switched); Start-Sleep 1
    & $exe --toggle; Check '--toggle switches back' (Wait-Until 20 { -not (Test-Path $session) })
    Check 'the running copy stayed up and logged the commands' (-not $vs.HasExited -and (Logged 'Command line: --gaming') -and (Logged 'Command line: --toggle'))
    Stop-Copy $vs
    Reset
    $vs = Start-Process $exe -ArgumentList '--gaming' -PassThru; $null = $vs.Handle
    Check 'a fresh start with --gaming ends up in gaming mode' (Wait-Until 30 { Test-Path $session })
    Check '...and stays running, in the tray' (-not $vs.HasExited -and $vs.MainWindowHandle -eq 0)
    Stop-Copy $vs

    'Tray: Play another game'
    Stop-IfGame
    # Two "games" on My games, both the stand-in under different names. The Play button's own game is the first; the
    # tray offers the other one under "Play another game", among the games played most recently. That list also holds
    # the real games installed on this PC, so the stand-in is written down as the one played last, and nothing is ever
    # clicked there but the item with its name.
    $first = Join-Path $dir 'FirstGame.exe'; $other = Join-Path $dir 'OtherGame.exe'
    Copy-Item $standIn $first; Copy-Item $standIn $other
    Reset; Write-Settings @{ MyGames = @($first, $other); PlayGame = 'exe:' + $first.ToLowerInvariant()
                             GamesPlayed = @{ ('exe:' + $other.ToLowerInvariant()) = [DateTime]::UtcNow.ToString('o') } }
    $vs = Start-Copy
    $menu = TrayMenu $vs 'Play another game'
    $expand = $null
    if ($menu.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expand)) { $expand.Expand() } else { Click $menu }
    Click (Find $vs.Id 'OtherGame')
    $running = { @(Get-Process OtherGame -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $other }).Count -eq 1 }
    Check 'the tray starts another game than the Play button''s: gaming mode first, then that game' ((Wait-Until 30 { Logged 'Play: launched OtherGame' }) -and (Test-Path $session) -and (Wait-Until 10 $running) -and -not (Get-Process FirstGame -ErrorAction SilentlyContinue))
    Stop-Copy $vs
    Get-Process OtherGame, FirstGame -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
    Reset

    'Tray: When a game starts'
    Stop-IfGame
    Reset; Write-Settings
    $vs = Start-Copy
    $menu = TrayMenu $vs 'When a game starts'
    $expand = $null
    if ($menu.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expand)) { $expand.Expand() } else { Click $menu }
    Click (Find $vs.Id 'Ask me')
    $saved = { Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json }
    Check 'choosing Ask me saves it' (Wait-Until 5 { (& $saved).AskOnGameStart -eq $true -and (& $saved).AutoMode -eq $false })
    Stop-Copy $vs

    'Tray: Pause for 1 hour'
    Stop-IfGame
    Reset; Write-Settings @{ AutoMode = $true }
    $vs = Start-Copy
    $saved = { Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json }
    # The submenu's item whose name starts a given way (the one to resume has the time in it).
    $startsWith = {
        param($prefix)
        $mine = New-Object System.Windows.Automation.PropertyCondition($ae::ProcessIdProperty, $vs.Id)
        foreach ($i in 1..100) {
            foreach ($top in $ae::RootElement.FindAll($scope::Children, $mine)) {
                foreach ($el in $top.FindAll($scope::Descendants, (New-Object System.Windows.Automation.PropertyCondition($ae::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)))) {
                    if ($el.Current.Name -like "$prefix*") { return $el }
                }
            }
            Start-Sleep -Milliseconds 100
        }
        throw "no menu item starting with '$prefix' in the test copy's menus"
    }
    $open = {
        $menu = TrayMenu $vs 'When a game starts'
        $expand = $null
        if ($menu.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expand)) { $expand.Expand() } else { Click $menu }
    }
    & $open; Click (& $startsWith 'Pause for 1 hour')
    $until = { $u = (& $saved).AutoPausedUntilUtc; if ($u) { ([DateTime]$u).ToUniversalTime() } }
    Check 'the tray pauses Auto mode for an hour' (Wait-Until 5 { $u = & $until; $u -and [math]::Abs(($u - [DateTime]::UtcNow).TotalMinutes - 60) -lt 2 })
    Start-Sleep 1
    & $open; Click (& $startsWith 'Resume now')
    Check '...and resumes it' (Wait-Until 5 { -not (& $saved).AutoPausedUntilUtc })
    Check '...both in the log' ((Logged 'When a game starts: paused until') -and (Logged 'When a game starts: no longer paused'))
    # Paused again, then "Automatic" (the choice already ticked) is clicked: turning it on again is the end of a pause.
    Start-Sleep 1
    & $open; Click (& $startsWith 'Pause for 1 hour')
    $paused = Wait-Until 5 { [bool](& $saved).AutoPausedUntilUtc }
    Start-Sleep 1
    & $open; Click (& $startsWith 'Automatic')
    Check '...and choosing Automatic again ends a pause too' ($paused -and (Wait-Until 5 { -not (& $saved).AutoPausedUntilUtc }) -and (& $saved).AutoMode -eq $true)
    Stop-Copy $vs

    'Pause for 1 hour, in the window'
    Stop-IfGame
    # With the window open its bindings are live. Choosing the choice already made ends a pause, so a control that
    # wrote its own value back (on a page change, on a refresh) would end one without anyone asking: look for that.
    Reset; Write-Settings @{ AutoMode = $true; AutoPausedUntilUtc = [DateTime]::UtcNow.AddMinutes(50).ToString('o') }
    $vs = Start-Copy @()
    $until = { (Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json).AutoPausedUntilUtc }
    $sees = { param($name) try { [bool](Find $vs.Id $name 5) } catch { $false } }
    $page = { param($name) (Find $vs.Id $name).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 2 }
    Check 'Home shows a pause, with the way out of it' ((& $sees 'Resume: end the pause now') -and [bool](& $until))
    foreach ($name in 'Settings', 'Apps', 'Vibe', 'Settings', 'Home') { & $page $name }
    Start-Sleep 8 # a few polls and refreshes
    Check '...and it stays on through every page and a few refreshes' ([bool](& $until) -and -not (Logged 'no longer paused') -and -not (Logged 'the pause is over'))
    & $page 'Settings'
    Click (Find $vs.Id 'Resume: end the pause now')
    Check 'Resume in Settings ends it, and Pause for 1 hour is offered again' ((Wait-Until 5 { -not (& $until) }) -and (Logged 'no longer paused') -and (& $sees 'Pause for 1 hour'))
    Click (Find $vs.Id 'Pause for 1 hour')
    Check '...which sets it again' (Wait-Until 5 { [bool](& $until) })
    Stop-Copy $vs

    'Ask me'
    Stop-IfGame
    Reset; Write-Settings @{ AskOnGameStart = $true; MyGames = @($charmap) }
    $vs = Start-Copy
    Start-Process $charmap
    Check 'a game starting is announced once' (Wait-Until 20 { Logged 'Ask me: charmap started' })
    Start-Sleep 15
    Check '...and nothing switches by itself' (-not (Test-Path $session) -and @(Select-String -Path $log -SimpleMatch 'Ask me:').Count -eq 1)
    Close-Charmap
    Stop-Copy $vs

    'Starting up in gaming mode'
    Stop-IfGame
    Reset; Write-Settings @{ ReturnWhenGameCloses = $true }
    Write-Session ([DateTime]::UtcNow.AddMinutes(-1))
    $vs = Start-Copy
    Start-Sleep 20
    Check 'a session from this sign-in waits for a game (stays in gaming mode)' ((Test-Path $session) -and (Logged 'Started in gaming mode') -and -not (Logged 'from before the last sign-out'))
    Stop-Copy $vs
    Reset; Write-Session ([DateTime]::new(2000, 1, 1, 0, 0, 0, [DateTimeKind]::Utc))
    $vs = Start-Copy
    Check 'a session from before the last sign-out switches back by itself' (Wait-Until 45 { -not (Test-Path $session) })
    Check '...reopening what it closed, and saying why' ((Wait-Until 10 { Get-Process charmap -ErrorAction SilentlyContinue }) -and (Logged 'from before the last sign-out'))
    Stop-Copy $vs
    Close-Charmap
    Reset; Write-Session ([DateTime]::new(2000, 1, 1, 0, 0, 0, [DateTimeKind]::Utc))
    $vs = Start-Copy @('--gaming')
    Start-Sleep 20
    Check '...but started with --gaming, it stays in gaming mode and waits for a game, without the 2-hour reminder' ((Test-Path $session) -and (Logged 'now waiting for a game, as asked') -and -not (Logged 'Reminded') -and -not (Get-Process charmap -ErrorAction SilentlyContinue))
    Stop-Copy $vs
    # A session Auto mode started switches back whatever "Switch back when my game closes" says, also after --gaming.
    Reset; Write-Settings @{ MyGames = @($charmap) }
    Write-Session ([DateTime]::new(2000, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)) -Automatic
    $vs = Start-Copy @('--gaming')
    Start-Process $charmap
    Check 'an Auto mode session, with the setting off: --gaming waits for the game' ((Wait-Until 20 { Logged 'Game running: charmap' }) -and (Test-Path $session))
    Close-Charmap
    Check '...and still switches back once it closes, reopening what it closed' ((Wait-Until 40 { -not (Test-Path $session) }) -and (Wait-Until 10 { Get-Process charmap -ErrorAction SilentlyContinue }))
    Stop-Copy $vs
    Close-Charmap
}
finally {
    Stop-Copy $vs
    Start-Sleep 2 # a Character Map that Explorer is still starting for a copy that has just gone
    Close-Charmap
    Close-StandIns
    # The other stand-ins by their folder: one of them holds 700 MB of graphics memory in a window nobody can see.
    Get-Process GpuHolder, FirstGame, OtherGame -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
    if ($failed.Count -gt 0 -and (Test-Path $log)) { ''; 'log of the last test:'; Get-Content $log }
    Start-Sleep 1
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    $env:VIBESHIFT_DATA = $oldData
}
''
if ($failed.Count -gt 0) { throw "$($failed.Count) live check(s) failed: $($failed -join '; ')" }
'All live checks passed.'
