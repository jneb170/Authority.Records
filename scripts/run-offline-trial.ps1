<#
.SYNOPSIS
    Runs the offline unlock trial on a Windows computer, for a real passkey test with no deploy (roadmap 3.10, PR 4).

.DESCRIPTION
    Builds the app from this folder and runs it in this window at http://localhost:8080/app/offline-trial, with the trial switched on and
    made-up demo records only. Close the window, or press Ctrl+C, to stop it. What to do then: Documents/offline-trial-steps.md.

    Everything it makes is in %LOCALAPPDATA%\AuthorityRecordsOfflineTrial (and the usual build folders of this checkout). It needs the
    .NET 10 SDK and Node.js 22 or later, and says how to install what is missing. No PostgreSQL: the records are in SQLite files, as in
    the tests, which is enough for a trial that keeps no record. Everything else about running the app is scripts/run-local-demo.sh.

    In plain ASCII, and for Windows PowerShell 5.1, the one every Windows 11 has.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\run-offline-trial.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\run-offline-trial.ps1 -NoBuild

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\run-offline-trial.ps1 -Remove
#>
[CmdletBinding()]
param(
    # Start what the last run built.
    [switch] $NoBuild,
    # Delete everything an earlier run made, and stop there.
    [switch] $Remove,
    [int] $Port = 8080,
    # For admin@demo.authorityrecords.dev, on this computer only: as scripts/run-local-demo.sh.
    [string] $AdminPassword = "Orchard-Signal-Basalt-3"
)

$ErrorActionPreference = "Stop"
$onWindows = $env:OS -eq "Windows_NT"
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([Environment]::GetFolderPath("LocalApplicationData")) "AuthorityRecordsOfflineTrial"
$published = Join-Path $work "app"
$data = Join-Path $work "data"
$page = "http://localhost:$Port/app/offline-trial"

function Stop-WithMessage([string] $message) {
    Write-Host ""
    Write-Host $message -ForegroundColor Yellow
    exit 1
}

function Invoke-Step([string] $what, [scriptblock] $command) {
    Write-Host $what
    & $command
    if ($LASTEXITCODE -ne 0) { Stop-WithMessage "That did not work. Copy the text above and send it back." }
}

if ($Remove) {
    try { if (Test-Path $work) { Remove-Item -Recurse -Force $work } }
    catch { Stop-WithMessage "Something still uses $work. Close the window that runs the app, and run this again." }
    Write-Host "Removed $work."
    exit 0
}

# Somebody else's app would answer at that address, or the last run is still open.
$listener = New-Object System.Net.Sockets.TcpClient
$taken = $false
try { $listener.Connect("127.0.0.1", $Port); $taken = $true } catch { } finally { $listener.Dispose() }
if ($taken) { Stop-WithMessage "Something already runs at port $Port. Close the other window of this trial, or add: -Port 8090" }

# What global.json accepts: its own version or a later one of the same .NET. A preview has a suffix, and does not count.
$sdk = [version] ((Get-Content -Raw (Join-Path $root "global.json") | ConvertFrom-Json).sdk.version)
$installed = @()
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    $installed = @(dotnet --list-sdks | ForEach-Object { if ($_ -match "^(\d+\.\d+\.\d+) ") { [version] $Matches[1] } })
}
if (-not ($installed | Where-Object { $_.Major -eq $sdk.Major -and $_.Minor -eq $sdk.Minor -and $_ -ge $sdk })) {
    Stop-WithMessage "The .NET 10 SDK is missing, or is older than $sdk. Run this, then open a new window and start again:`n  winget install Microsoft.DotNet.SDK.10"
}

if (-not $NoBuild) {
    # npm.cmd, because Windows refuses npm's own PowerShell script by default.
    $npm = "npm"
    if ($onWindows) { $npm = "npm.cmd" }
    if (-not (Get-Command node -ErrorAction SilentlyContinue) -or [int]((node --version).TrimStart("v").Split(".")[0]) -lt 22) {
        Stop-WithMessage "Node.js 22 or later is missing. Run this, then open a new window and start again:`n  winget install OpenJS.NodeJS.LTS"
    }
    Push-Location (Join-Path $root "web")
    try {
        Invoke-Step "1 of 3: getting the screens' packages (a few minutes the first time)..." { & $npm ci --no-audit --no-fund }
        Invoke-Step "2 of 3: building the screens..." { & $npm run build --silent }
    }
    finally { Pop-Location }
    # The app keeps its own files here; a file of an older build would stay in the app for good.
    if (Test-Path $published) { Remove-Item -Recurse -Force $published }
    Invoke-Step "3 of 3: building the app (a few minutes the first time)..." {
        dotnet publish (Join-Path $root "Modules.Records.UI") -c Release -o $published -nologo -v quiet -clp:ErrorsOnly
    }
}
if (-not (Test-Path (Join-Path $published "Modules.Records.UI.dll"))) { Stop-WithMessage "Nothing is built yet. Start again without -NoBuild." }

foreach ($folder in "keys", "mugshots", "attachments", "court-orders") {
    New-Item -ItemType Directory -Force (Join-Path $data $folder) | Out-Null
}

# As scripts/run-local-demo.sh, with SQLite files for PostgreSQL. They hold for this window only.
$settings = @{
    ASPNETCORE_ENVIRONMENT                  = "Production"
    ASPNETCORE_URLS                         = "http://localhost:$Port"
    DefaultDatabaseProvider                 = "Sqlite"
    ConnectionStrings__SqliteAppConnection  = "Data Source=" + (Join-Path $data "records.db")
    ConnectionStrings__SqliteAuthConnection = "Data Source=" + (Join-Path $data "accounts.db")
    DataProtection__KeysPath                = Join-Path $data "keys"
    Mugshots__StoragePath                   = Join-Path $data "mugshots"
    Attachments__StoragePath                = Join-Path $data "attachments"
    CourtOrders__JournalPath                = Join-Path $data "court-orders"
    Demo__AdminPassword                     = $AdminPassword
    Demo__History__Enabled                  = "false"
    Logging__LogLevel__Default              = "Error"
    "Logging__LogLevel__Microsoft.AspNetCore"          = "Error"
    "Logging__LogLevel__Microsoft.EntityFrameworkCore" = "Error"
    # Plain http, which the app allows only for a request to this computer itself.
    Authentication__AllowInsecureCookies    = "true"
    Offline__Trial                          = "true"
}
foreach ($name in $settings.Keys) { Set-Item -Path "Env:$name" -Value $settings[$name] }

Write-Host ""
Write-Host "Starting. The first start fills the made-up records and takes a few minutes."
Write-Host "Then open: $page" -ForegroundColor Green
Write-Host "Sign in as admin@demo.authorityrecords.dev with the password $AdminPassword"
Write-Host "To stop the app, close this window or press Ctrl+C."
Write-Host ""

Push-Location $published
try {
    # Says when it is ready, from beside the app, which has this window.
    $ready = Start-Job -ArgumentList $Port -ScriptBlock {
        param($port)
        while ($true) {
            try { Invoke-WebRequest -UseBasicParsing "http://localhost:$port/app/offline/trial.json" -TimeoutSec 5 | Out-Null; return } catch { Start-Sleep 2 }
        }
    }
    $app = Start-Process dotnet -ArgumentList "Modules.Records.UI.dll" -NoNewWindow -PassThru
    # Read once here, or Windows PowerShell can't tell the exit code later.
    $app.Handle | Out-Null
    while (-not $app.HasExited) {
        if ($ready -and $ready.State -eq "Completed") {
            Write-Host "Ready: $page" -ForegroundColor Green
            Remove-Job $ready
            $ready = $null
        }
        Start-Sleep -Milliseconds 500
    }
    if ($app.ExitCode -ne 0) { Stop-WithMessage "The app stopped by itself. Copy the text above and send it back." }
}
finally {
    if ($ready) { Remove-Job -Force $ready }
    if ($app -and -not $app.HasExited) { Stop-Process -Id $app.Id }
    Pop-Location
}
