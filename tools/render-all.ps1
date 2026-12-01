# Renders every page of the app in every theme and both modes, offscreen, and fails if one doesn't render or a
# binding on it finds nothing. A XAML mistake (a missing resource, a template that can't be built, a typo in a
# binding) only shows when the page is built, and the unit tests never build one.
# Nothing appears on screen: --screenshot draws to a PNG and exits. Run after `dotnet build VibeShift.sln -c Release`.
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\src\VibeShift\bin\Release\net10.0-windows\VibeShift.exe'),
    [string]$Out = (Join-Path ([IO.Path]::GetTempPath()) 'vibeshift-renders')
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Exe)) { throw "Build first: $Exe is missing" }
New-Item -ItemType Directory $Out -Force | Out-Null
$failed = @()
$drawn = 0
foreach ($theme in 'dark', 'light', 'contrast') {
    foreach ($page in 'home', 'vibe', 'apps', 'settings', 'quit') {
        # 'asked' is gaming mode with one app left open because it asked a question: Home and Apps show it.
        # 'guess' is vibe coding mode with every line Home can show there ("Was X a game?", a game left alone, a
        # pause, What's new); Settings shows the pause too.
        foreach ($demo in 'coding', 'gaming', 'asked', 'guess') {
            if ($page -eq 'quit' -and $demo -ne 'gaming') { continue } # the dialog only exists in gaming mode
            if ($demo -eq 'asked' -and $page -notin 'home', 'apps') { continue }
            if ($demo -eq 'guess' -and $page -notin 'home', 'settings') { continue }
            $png = Join-Path $Out "$theme-$page-$demo.png"
            Remove-Item $png -ErrorAction SilentlyContinue
            $p = Start-Process $Exe -ArgumentList '--screenshot', "`"$png`"", '--theme', $theme, '--page', $page, '--demo', $demo -PassThru
            $null = $p.Handle # without it, ExitCode stays empty once the process has gone
            if (-not $p.WaitForExit(60000)) { $p.Kill(); $failed += "$theme $page $demo (no answer after a minute)"; continue }
            if ($p.ExitCode -eq 3 -and (Test-Path "$png.errors.txt")) {
                # drawn, but a binding found nothing: the render lists which
                $failed += "$theme $page $demo (" + ((Get-Content "$png.errors.txt" | Select-Object -First 3) -join ' | ') + ")"
            }
            elseif ($p.ExitCode -ne 0 -or -not (Test-Path $png) -or (Get-Item $png).Length -lt 5000) { $failed += "$theme $page $demo (exit code $($p.ExitCode))" }
            else { $drawn++ }
        }
    }
}
if ($failed.Count -gt 0) { throw "These pages did not render: $($failed -join '; ')" }
# What this catches: a page that can't be built, and a binding that finds nothing (a renamed property, a typo).
"All $drawn pages rendered into $Out"
