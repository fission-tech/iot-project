# Adds the small repeatable dataset, a generated year of history and fictional past incidents. Requires the lab registry and Historian migrations.
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$compose=@('compose','-f',"$repo/compose.yaml",'-f',"$repo/compose.lab.yaml")
$previous=$env:Lab__SeedDatabase
try {
    $config=& docker @compose config --format json | ConvertFrom-Json
    if($LASTEXITCODE) { throw 'Cannot read local Compose configuration.' }
    $db=$config.services.timescaledb
    function Quote-DatabaseValue([string]$Value) { return "'" + $Value.Replace("'","''") + "'" }
    $env:Lab__SeedDatabase="Host=127.0.0.1;Port=$($db.ports[0].published);Database=$(Quote-DatabaseValue $db.environment.POSTGRES_DB);Username=$(Quote-DatabaseValue $db.environment.POSTGRES_USER);Password=$(Quote-DatabaseValue $db.environment.POSTGRES_PASSWORD)"
    & dotnet run --project "$repo/src/Diagnostics.Lab" -- --Lab:State "$repo/state/assistant/data" --seed-local
    if($LASTEXITCODE) { throw 'Seed generation failed.' }
} finally { $env:Lab__SeedDatabase=$previous }
