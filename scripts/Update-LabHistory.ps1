# Fills every hole in the device history up to now. Start-DiagnosticsLab.ps1 runs it at each start. Run it by hand after the PC slept
# while the lab was running. Requires the lab registry and Historian. Repeating it changes no stored reading.
param([string]$Database, [string]$State)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
if(!$State) { $State=Join-Path $repo 'state/assistant/data' }
$compose=@('compose','-f',"$repo/compose.yaml",'-f',"$repo/compose.lab.yaml")
$previous=$env:Lab__HistoryOwner
try {
    $config=& docker @compose config --format json | ConvertFrom-Json
    if($LASTEXITCODE) { throw 'Cannot read local Compose configuration.' }
    $db=$config.services.timescaledb
    if(!$Database) { $Database=$db.environment.POSTGRES_DB }
    function Quote-DatabaseValue([string]$Value) { return "'" + $Value.Replace("'","''") + "'" }
    # Only this step may write to the history. The assistant itself gets the read-only login.
    $env:Lab__HistoryOwner="Host=127.0.0.1;Port=$($db.ports[0].published);Database=$(Quote-DatabaseValue $Database);Username=$(Quote-DatabaseValue $db.environment.POSTGRES_USER);Password=$(Quote-DatabaseValue $db.environment.POSTGRES_PASSWORD)"
    & dotnet run --project "$repo/src/Diagnostics.Lab" -- --Lab:State $State --fill-history
    if($LASTEXITCODE) { throw 'The history could not be completed.' }
} finally { $env:Lab__HistoryOwner=$previous }
