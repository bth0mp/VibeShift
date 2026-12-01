# Checks on a real running copy that show NOTHING on screen, so they are safe to run while a game is running, when
# live-test.ps1 refuses to: no window, no notification, no keystrokes. An isolated copy sits in the tray only (its own
# data folder, every built-in row off, no automatic switching, no hotkeys), its stand-in apps have no window, and
# VIBESHIFT_QUIET makes it write its notifications to the log instead of showing them.
# What it can't cover: anything in the window itself, and what clicking a notification does.
# Run after `dotnet build VibeShift.sln -c Release`, with Windows PowerShell 5.1.
# It cleans up after itself, also on Ctrl+C. If its console is closed mid-run it can't: then end the VibeShift.exe
# with a second tray icon, and any QuietCloser.exe / QuietGameApp.exe, and delete %TEMP%\vibeshift-quiet-*.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5) { throw 'Run this with Windows PowerShell 5.1 (powershell.exe): it compiles its stand-in apps with Add-Type -OutputAssembly' }
$repo = Split-Path (Split-Path $PSScriptRoot)
$exe = Join-Path $repo 'src\VibeShift\bin\Release\net10.0-windows\VibeShift.exe'
if (-not (Test-Path $exe)) { throw "Build first: $exe is missing" }

$dir = Join-Path $env:TEMP ('vibeshift-quiet-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir | Out-Null
$log = Join-Path $dir 'vibeshift.log'
$session = Join-Path $dir 'session.json'
$failed = New-Object System.Collections.Generic.List[string]
function Check($name, $ok) { if ($ok) { "  ok    $name" } else { "  FAIL  $name"; $failed.Add($name); $script:showLog = $true } }
# After a section with a failed check, its log, before the next section starts a fresh one.
function Show-Log { if ($script:showLog -and (Test-Path $log)) { '  log of this section:'; Get-Content $log | ForEach-Object { "    $_" } }; $script:showLog = $false }
function Logged($text) { (Test-Path $log) -and [bool](Select-String -Path $log -SimpleMatch $text -Quiet) }
function LoggedLike($pattern) { (Test-Path $log) -and [bool](Select-String -Path $log -Pattern $pattern -CaseSensitive -Quiet) }
function Wait-Until($seconds, [scriptblock]$condition) {
    foreach ($i in 1..($seconds * 4)) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 250 }
    $false
}
# Only what this script started: the stand-ins live in its own folder.
function Mine($name) { @(Get-Process $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" }) }

# Two programs that do nothing and have no window: one for VibeShift to close, one marked Game for it to open.
$closeMe = Join-Path $dir 'QuietCloser.exe'
$openMe = Join-Path $dir 'QuietGameApp.exe'
$nothing = 'public static class Quiet { public static void Main() { System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); } }'
Add-Type -OutputAssembly $closeMe -OutputType WindowsApplication -TypeDefinition $nothing
Add-Type -OutputAssembly $openMe -OutputType WindowsApplication -TypeDefinition $nothing

# Can a program be started through Explorer here? VibeShift opens apps that way whenever it runs elevated or inside a
# job (a terminal's, an AI app's, a CI runner's), so that what it opens isn't tied to them. With no desktop shell (a
# build machine) Explorer starts nothing, and the checks that open or reopen a program can't pass: they are left out,
# and said to be. Everything else (closing, switching, Auto mode's decisions) is checked all the same.
# Asked inside the try below, so that Ctrl+C in the middle of it still cleans up.
function Test-CanOpen {
    Start-Process (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList "`"$openMe`""
    $can = Wait-Until 12 { (Mine 'QuietGameApp').Count -gt 0 }
    Start-Sleep 1
    Mine 'QuietGameApp' | Stop-Process -Force -ErrorAction SilentlyContinue
    if (-not $can) { Write-Host 'note  Explorer starts no program here (no desktop shell?): the checks that open or reopen one are left out' }
    $can
}

$ids = [regex]::Matches((Get-Content (Join-Path $repo 'src\VibeShift.Core\Catalog\Catalog.cs') -Raw), 'new\("([a-z0-9-]+)",') | ForEach-Object { $_.Groups[1].Value }
if ($ids.Count -eq 0) { throw 'No catalog rows found to switch off' }
function Write-Settings($extra = @{}) {
    $toggles = [ordered]@{}; foreach ($i in $ids) { $toggles[$i] = $false }
    $s = [ordered]@{ SchemaVersion = 2; Theme = 'Dark'; Toggles = $toggles; VibeApps = @(); GameApps = @(); MyGames = @()
                     AutoMode = $false; AskOnGameStart = $false; ReturnWhenGameCloses = $false; Hotkeys = $false
                     StartWithWindows = $false; CheckForUpdates = $false; ToldAboutTray = $true }
    foreach ($k in $extra.Keys) { $s[$k] = $extra[$k] }
    $s | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'settings.json') -Encoding UTF8
}
function Start-Copy {
    $p = Start-Process $exe -ArgumentList '--tray' -PassThru
    $null = $p.Handle
    Start-Sleep 7
    if ($p.HasExited) { throw 'the test copy exited on start' }
    if (Test-Path (Join-Path $dir 'settings.json.bad')) { Stop-Process -Id $p.Id -Force; throw 'the test settings were rejected, so defaults (with real apps on) applied' }
    $p
}
function Stop-Copy($p) { if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force; $p.WaitForExit(5000) | Out-Null } }
# Is a real game running right now? Asked of VibeShift's own detection, with your data folder (your My games count).
function Test-RealGame {
    $testData = $env:VIBESHIFT_DATA
    $env:VIBESHIFT_DATA = $oldData
    try { & dotnet fsi (Join-Path $PSScriptRoot 'game-now.fsx') | Out-Null } finally { $env:VIBESHIFT_DATA = $testData }
    $LASTEXITCODE -ne 0
}

$oldData = $env:VIBESHIFT_DATA
$oldQuiet = $env:VIBESHIFT_QUIET
$env:VIBESHIFT_DATA = $dir
$env:VIBESHIFT_QUIET = '1'
$vs = $null
try {
    $canOpen = Test-CanOpen
    'Starting up, already in gaming mode'
    Write-Settings
    [ordered]@{ StartedUtc = [DateTime]::UtcNow.AddMinutes(-1).ToString('o'); Automatic = $false; Closed = @(); ClosedEntryIds = @() } |
        ConvertTo-Json -Depth 5 | Set-Content $session -Encoding UTF8
    $vs = Start-Copy
    Start-Sleep 8
    Check 'it starts, stays in the tray, and says which build it is' (-not $vs.HasExited -and $vs.MainWindowHandle -eq 0 -and (LoggedLike 'VibeShift \S+ started$') -and (Logged 'Started in gaming mode'))
    if (Logged 'Game running:') {
        $played = @((Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json).GamesPlayed.PSObject.Properties.Name)
        "  note  a game is running: it was seen ($((Select-String -Path $log -SimpleMatch 'Game running:' | Select-Object -First 1).Line -replace '^.*Game running: ', '')), noted as played: $($played -join ', ')"
    } else { '  note  no game is running, so seeing one and noting it as played were not exercised' }
    Stop-Copy $vs
    Remove-Item $session, $log -ErrorAction SilentlyContinue

    'Coming back says what you played'
    # A gaming session written by hand: three minutes old (older than this sign-in and the time would be left out,
    # and a build machine has only just started), with one game already noted in it. A second "game" (the windowless
    # stand-in, on My games) runs while the copy is in gaming mode, so it has to be seen and added.
    Write-Settings @{ MyGames = @($openMe) }
    [ordered]@{ StartedUtc = [DateTime]::UtcNow.AddMinutes(-3).ToString('o'); Automatic = $false; Closed = @(); ClosedEntryIds = @(); Played = @('QuietGame') } |
        ConvertTo-Json -Depth 5 | Set-Content $session -Encoding UTF8
    $vs = Start-Copy
    $game = Start-Process $openMe -PassThru; $null = $game.Handle
    $seen = Wait-Until 20 { Logged 'Game running: QuietGameApp' }
    Start-Sleep 4 # one more look, so the name is with the session
    & $exe --coding
    Check 'the welcome back says how long it was and names the game noted before' ((Wait-Until 30 { -not (Test-Path $session) }) -and (Wait-Until 10 { LoggedLike 'Back to vibe coding: [3-5] m in gaming mode, playing QuietGame( and [^.]+)*\. Your apps are ready\.' }))
    # (With two real games of yours running as well, the stand-in can be the fourth name, and three are kept.)
    Check '...and the game seen while it ran' ($seen -and (LoggedLike 'in gaming mode, playing [^.]*\bQuietGameApp\b'))
    Stop-Process -Id $game.Id -Force -ErrorAction SilentlyContinue
    Show-Log
    Stop-Copy $vs
    Remove-Item $session, $log -ErrorAction SilentlyContinue

    'Starting up after an update'
    # Home's "What's new" link is in the window; what can be seen from here is that the newer copy noticed, wrote its
    # own version down, and has nothing to say the next time.
    $version = ((Get-Item $exe).VersionInfo.ProductVersion -split '\+')[0]
    Write-Settings @{ LastRunVersion = '1.0.0' }
    $vs = Start-Copy
    $written = { (Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json).LastRunVersion }
    Check 'a copy newer than the last one that ran here says so, and writes its own version down' ((Wait-Until 10 { Logged "Updated from 1.0.0 to $version" }) -and (& $written) -eq $version)
    Stop-Copy $vs
    Remove-Item $log -ErrorAction SilentlyContinue
    $vs = Start-Copy
    Check '...and started again, it has nothing new to say' ((Logged 'started') -and -not (Logged 'Updated from'))
    Show-Log
    Stop-Copy $vs
    # An older copy put back over a newer one: nothing is new to it, and it leaves the newer one's version written.
    Remove-Item $log -ErrorAction SilentlyContinue
    Write-Settings @{ LastRunVersion = '99.0.0' }
    $vs = Start-Copy
    Check '...and an older copy than the last one says nothing, and leaves that version written down' ((Logged 'started') -and -not (Logged 'Updated from') -and (& $written) -eq '99.0.0')
    Show-Log
    Stop-Copy $vs
    Remove-Item $session, $log -ErrorAction SilentlyContinue

    'Switching to gaming mode'
    $gameApp = 'custom:' + $openMe.ToLowerInvariant()
    Write-Settings @{ CustomApps = @($closeMe, $openMe); GameApps = @($gameApp); CloseGameAppsAfter = $true; ForceCloseSeconds = 3 }
    $vs = Start-Copy
    $app = Start-Process $closeMe -PassThru; $null = $app.Handle   # after the copy: it spares what was in its job before it
    Start-Sleep 4
    & $exe --gaming
    Check 'the command switches the running copy to gaming mode' (Wait-Until 30 { Logged 'Gaming mode (manual)' })
    Check '...closing the app that is switched on' ($app.WaitForExit(5000))
    # VibeShift logs the game app once it has seen it running itself (it looks every half second), then saves the
    # session: wait for each rather than look the instant the process appears.
    $read = { try { Get-Content $session -Raw | ConvertFrom-Json } catch { $null } }
    # (The closed app's graphics memory is written too, but a stand-in holds none, so there is nothing to check it against.)
    if ($canOpen) {
        Check '...opening the game app' ((Wait-Until 15 { (Mine 'QuietGameApp').Count -eq 1 }) -and (Wait-Until 15 { Logged 'Game apps: opened [QuietGameApp]' }))
        $wrote = Wait-Until 5 { @((& $read).OpenedForGame).Count -eq 1 }
        $s = & $read
        Check '...and writing down that it opened it, and the RAM the closed app held' ($wrote -and $s.OpenedForGame[0] -eq $gameApp -and $s.KilledBytes -gt 0)
    } else {
        Check '...and writing down the RAM the closed app held' (Wait-Until 15 { (& $read).KilledBytes -gt 0 })
    }
    Show-Log

    'Switching back'
    # Game apps are closed again on the way back (that is switched on above), unless a game is still running.
    Wait-Until 8 { Logged 'Game running:' } | Out-Null
    $gameOn = Logged 'Game running:'
    & $exe --coding
    if (-not $canOpen) {
        Check 'the command switches back' ((Wait-Until 60 { Logged 'Vibe coding mode: opened' }) -and (Wait-Until 5 { -not (Test-Path $session) }))
    } else {
        Check 'the command switches back, reopening the app it closed' ((Wait-Until 40 { Logged 'Vibe coding mode: opened 1 of 1' }) -and (Wait-Until 15 { (Mine 'QuietCloser').Count -eq 1 }) -and (Wait-Until 5 { -not (Test-Path $session) }))
        if ($gameOn) {
            Check '...leaving the game app open, because a game is still running' ((Logged 'Game apps: left open, a game is still running') -and (Mine 'QuietGameApp').Count -eq 1)
        } else {
            Check '...closing the game app it had opened' ((Logged 'Game apps: closed [QuietGameApp]') -and (Wait-Until 10 { (Mine 'QuietGameApp').Count -eq 0 }))
        }
    }
    Check '...and its notification goes to the log, not the screen' (Wait-Until 5 { Logged 'Notification not shown (VIBESHIFT_QUIET): Back to vibe coding' })
    Show-Log
    Stop-Copy $vs
    Mine 'QuietCloser' | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep 2
    Mine 'QuietGameApp' | Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item $session, $log -ErrorAction SilentlyContinue

    'More commands'
    # --open-all is the Vibe page's Open all. The one closed app this copy knows how to open is the stand-in.
    # NEVER add --close-all (or anything else that does Close all) to a script: it closes every AI app on the Vibe
    # page whatever the Close switches say, your own Claude and ChatGPT included.
    Write-Settings @{ CustomApps = @($closeMe) }
    $vs = Start-Copy
    # The copy has by now written down how to start every AI app of yours that is running, and Open all opens whatever
    # it knows how to start that isn't running. If one of yours has just closed, Open all would bring it back, over the
    # game: look first, and leave the command out rather than risk it.
    $known = @((Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json).LaunchTargets.PSObject.Properties | ForEach-Object { $_.Value.ExePath } | Where-Object { $_ })
    $closed = @($known | Where-Object { $path = $_; -not (Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $path }) })
    if ($closed.Count -gt 0) { "  note  --open-all was not sent: an app of yours has just closed ($($closed -join ', ')), and it would have been reopened" }
    elseif ($canOpen) {
        & $exe --open-all
        Check '--open-all opens the app that is closed, and switches no mode' ((Wait-Until 20 { Logged 'Vibe page: opened [QuietCloser]' }) -and (Wait-Until 10 { (Mine 'QuietCloser').Count -eq 1 }) -and -not (Test-Path $session))
    }
    Show-Log
    Stop-Copy $vs
    Start-Sleep 2
    Mine 'QuietCloser' | Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item $session, $log -ErrorAction SilentlyContinue
    # --play is the Play button: gaming mode first, then the game. The "game" is the other stand-in, on My games and
    # chosen as the Play button's game (so nothing from a real library is started).
    # If the stand-in were not found under this id, Play would start the game played last from a real library. So the
    # id is checked against the code that builds it before anything is sent.
    if (-not (Select-String -Path (Join-Path $repo 'src\VibeShift.Core\Games\GameLibraries.cs') -SimpleMatch '"exe:" + exe.ToLowerInvariant()' -Quiet)) {
        throw 'The id of a My games entry is no longer "exe:" + its path in lower case: fix this check before running it, or --play starts a real game'
    }
    Write-Settings @{ MyGames = @($openMe); PlayGame = 'exe:' + $openMe.ToLowerInvariant() }
    $vs = Start-Copy
    & $exe --play
    Check '--play switches to gaming mode, then starts the game' ((Wait-Until 30 { Logged 'Play: launched QuietGameApp' }) -and (Test-Path $session) -and (Wait-Until 10 { (Mine 'QuietGameApp').Count -eq 1 }))
    Show-Log
    Stop-Copy $vs
    Start-Sleep 2
    Mine 'QuietGameApp' | Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item $session, $log -ErrorAction SilentlyContinue

    'A command on gaming mode left over from before the last sign-out'
    # Such a session switches back by itself about 10 seconds after VibeShift starts: whatever was being played is
    # certainly closed. --play says a game is about to start, so it must stay in gaming mode, and must not reopen
    # everything first and close it again. (With a real game running nothing would switch back anyway.)
    Write-Settings @{ MyGames = @($openMe); PlayGame = 'exe:' + $openMe.ToLowerInvariant(); ReturnWhenGameCloses = $true }
    [ordered]@{ StartedUtc = [DateTime]::new(2000, 1, 1, 0, 0, 0, [DateTimeKind]::Utc).ToString('o'); Automatic = $false; Closed = @(); ClosedEntryIds = @() } |
        ConvertTo-Json -Depth 5 | Set-Content $session -Encoding UTF8
    $vs = Start-Process $exe -ArgumentList '--play' -PassThru; $null = $vs.Handle
    Check 'started with --play, it starts the game and stays in the tray' ((Wait-Until 40 { Logged 'Play: launched QuietGameApp' }) -and -not $vs.HasExited -and $vs.MainWindowHandle -eq 0)
    Start-Sleep 14
    Check '...and stays in gaming mode: no switch back before or after' ((Logged 'from before the last sign-out') -and -not (Logged 'Vibe coding mode') -and (Test-Path $session))
    Show-Log
    Stop-Copy $vs
    Start-Sleep 2
    Mine 'QuietGameApp' | Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item $session, $log -ErrorAction SilentlyContinue

    'Ask me'
    # "When a game starts: Ask me". The question is a notification (in the log here); nothing switches or closes
    # until it is clicked, and it is asked once.
    if (Test-RealGame) { '  note  a game is running, so Ask me was not exercised: it would have asked about that game' }
    else {
        Write-Settings @{ CustomApps = @($closeMe); MyGames = @($openMe); AskOnGameStart = $true; ForceCloseSeconds = 3 }
        $vs = Start-Copy
        $app = Start-Process $closeMe -PassThru; $null = $app.Handle
        $game = Start-Process $openMe -PassThru; $null = $game.Handle
        Check 'Ask me: a game starting is asked about, in a notification' ((Wait-Until 30 { Logged 'Ask me: QuietGameApp started' }) -and (Wait-Until 5 { Logged 'Notification not shown (VIBESHIFT_QUIET): QuietGameApp started: Click here to switch to gaming mode' }))
        Start-Sleep 15
        Check '...once, and nothing switches or closes by itself' (@(Select-String -Path $log -SimpleMatch 'Ask me:').Count -eq 1 -and -not (Test-Path $session) -and -not $app.HasExited)
        Stop-Process -Id $game.Id -Force
        Show-Log
        Stop-Copy $vs
        Mine 'QuietCloser' | Stop-Process -Force -ErrorAction SilentlyContinue
        Remove-Item $session, $log -ErrorAction SilentlyContinue
    }

    'Auto mode leaves alone a game you switched back from'
    if (Test-RealGame) { '  note  a game is running, so this was not exercised: Auto mode would have reacted to that game' }
    else {
        Write-Settings @{ CustomApps = @($closeMe); MyGames = @($openMe); AutoMode = $true; ReturnWhenGameCloses = $true; ForceCloseSeconds = 3 }
        $vs = Start-Copy
        $game = Start-Process $openMe -PassThru; $null = $game.Handle
        if (-not (Wait-Until 40 { Logged 'Gaming mode (auto)' })) { throw 'Auto mode never switched for the stand-in game' }
        & $exe --coding # by hand, with the game still running
        Check 'switching back by hand mid-game: the log says that game is being left alone' ((Wait-Until 30 { Logged 'Vibe coding mode' }) -and (Wait-Until 15 { Logged 'Auto mode: leaving QuietGameApp alone' }))
        Start-Sleep 15
        Check '...and Auto mode does not start again for it' (@(Select-String -Path $log -SimpleMatch 'started, gaming mode in 10 seconds').Count -eq 1 -and -not (Test-Path $session))
        Stop-Process -Id $game.Id -Force
        Show-Log
        Stop-Copy $vs
        Start-Sleep 2
        Remove-Item $session, $log -ErrorAction SilentlyContinue
    }

    'Auto mode, paused'
    # "Pause for 1 hour", here with half a minute left of it. A game that starts during the pause changes nothing, and
    # is left alone when the pause ends too (nobody wants their apps closed mid-game because a timer ran out). A game
    # that starts after it switches as usual.
    if (Test-RealGame) { '  note  a game is running, so the pause was not exercised: Auto mode would have reacted to that game' }
    else {
        Write-Settings @{ CustomApps = @($closeMe); MyGames = @($openMe); AutoMode = $true; ReturnWhenGameCloses = $true; ForceCloseSeconds = 3
                          AutoPausedUntilUtc = [DateTime]::UtcNow.AddSeconds(55).ToString('o') }
        $vs = Start-Copy
        $app = Start-Process $closeMe -PassThru; $null = $app.Handle
        $game = Start-Process $openMe -PassThru; $null = $game.Handle
        $seen = Wait-Until 30 { Logged 'Game running: QuietGameApp' }
        Start-Sleep 12 # longer than the countdown would take to be announced and to run out
        Check 'paused: a game starting is seen, and nothing switches' ($seen -and -not (Logged 'gaming mode in 10 seconds') -and -not (Test-Path $session))
        Check '...the end of the pause is logged, and that game is still left alone' ((Wait-Until 60 { Logged 'When a game starts: the pause is over' }) -and (Wait-Until 15 { Logged 'Auto mode: leaving QuietGameApp alone' }) -and -not (Logged 'started, gaming mode in 10 seconds') -and -not $app.HasExited)
        Stop-Process -Id $game.Id -Force
        Start-Sleep 5
        $game = Start-Process $openMe -PassThru; $null = $game.Handle
        Check '...and a game that starts after the pause switches as usual' ((Wait-Until 20 { Logged 'started, gaming mode in 10 seconds' }) -and (Wait-Until 40 { Logged 'Gaming mode (auto)' }) -and $app.WaitForExit(8000))
        Stop-Process -Id $game.Id -Force
        Wait-Until 40 { -not (Test-Path $session) } | Out-Null
        Show-Log
        Stop-Copy $vs
        Mine 'QuietCloser' | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep 2
        Mine 'QuietCloser' | Stop-Process -Force -ErrorAction SilentlyContinue
        Remove-Item $session, $log -ErrorAction SilentlyContinue

        # A pause that ran out while VibeShift was not running (an update, a restart): the game already open when it
        # starts was started during the pause for all it can tell, and is left alone like any other.
        Write-Settings @{ MyGames = @($openMe); AutoMode = $true; AutoPausedUntilUtc = [DateTime]::UtcNow.AddMinutes(-1).ToString('o') }
        $game = Start-Process $openMe -PassThru; $null = $game.Handle
        $vs = Start-Copy
        Start-Sleep 14
        Check 'a pause that ran out while VibeShift was closed: the game already running is left alone' ((Logged 'When a game starts: the pause is over') -and (Logged 'Game running: QuietGameApp') -and -not (Logged 'started, gaming mode in 10 seconds') -and -not (Test-Path $session))
        Stop-Process -Id $game.Id -Force
        Show-Log
        Stop-Copy $vs
        Remove-Item $session, $log -ErrorAction SilentlyContinue
    }

    'Auto mode, from a game starting to its closing'
    # The "game" is the windowless stand-in, on My games. With a real game running Auto mode would react to that one
    # instead, so this part is left out then.
    if (Test-RealGame) { '  note  a game is running, so Auto mode was not exercised: it would have reacted to that game' }
    else {
        Write-Settings @{ CustomApps = @($closeMe); MyGames = @($openMe); AutoMode = $true; ReturnWhenGameCloses = $true; ForceCloseSeconds = 3 }
        $vs = Start-Copy
        $app = Start-Process $closeMe -PassThru; $null = $app.Handle   # after the copy: it spares what was in its job before it
        Start-Sleep 4
        $game = Start-Process $openMe -PassThru; $null = $game.Handle
        Check 'a game starting is announced, with 10 seconds to say no' (Wait-Until 20 { Logged 'Auto mode: QuietGameApp started, gaming mode in 10 seconds' })
        Check '...then VibeShift switches by itself and closes the app' ((Wait-Until 40 { Logged 'Gaming mode (auto)' }) -and $app.WaitForExit(8000))
        Stop-Process -Id $game.Id -Force
        if ($canOpen) {
            Check '...and switches back once the game has closed, reopening the app' ((Wait-Until 45 { Logged 'Vibe coding mode: opened 1 of 1' }) -and (Wait-Until 15 { (Mine 'QuietCloser').Count -eq 1 }) -and (Wait-Until 5 { -not (Test-Path $session) }))
        } else {
            Check '...and switches back once the game has closed' ((Wait-Until 60 { Logged 'Vibe coding mode: opened' }) -and (Wait-Until 5 { -not (Test-Path $session) }))
        }
        Check '...with both notifications in the log, not on screen' ((Logged 'Notification not shown (VIBESHIFT_QUIET): Gaming mode in 10 seconds') -and (Wait-Until 5 { Logged 'Notification not shown (VIBESHIFT_QUIET): Back to vibe coding' }))
    }
}
finally {
    Stop-Copy $vs
    Mine 'QuietCloser' | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep 2 # a game app that Explorer is still starting for the copy that has just gone
    Mine 'QuietGameApp' | Stop-Process -Force -ErrorAction SilentlyContinue
    Show-Log
    $env:VIBESHIFT_DATA = $oldData
    $env:VIBESHIFT_QUIET = $oldQuiet
    Start-Sleep 1
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
}
''
if ($failed.Count -gt 0) { throw "$($failed.Count) quiet check(s) failed: $($failed -join '; ')" }
'All quiet checks passed.'
