# Creates and removes an isolated test schema and a test database. Never changes the lab's own readings.
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$previousAdmin=$env:TELEMETRY_TEST_ADMIN
$previousReader=$env:TELEMETRY_TEST_READER
try {
    $config=& docker compose -f "$repo/compose.yaml" -f "$repo/compose.lab.yaml" config --format json | ConvertFrom-Json
    if($LASTEXITCODE) { throw 'Cannot read local Compose settings.' }
    $db=$config.services.timescaledb
    function Quote-TelemetryValue([string]$Value) { return "'" + $Value.Replace("'","''") + "'" }
    $base="Host=127.0.0.1;Port=$($db.ports[0].published);Database=$(Quote-TelemetryValue $db.environment.POSTGRES_DB)"
    $env:TELEMETRY_TEST_ADMIN="$base;Username=$(Quote-TelemetryValue $db.environment.POSTGRES_USER);Password=$(Quote-TelemetryValue $db.environment.POSTGRES_PASSWORD)"
    $env:TELEMETRY_TEST_READER="$base;Username=grafana_reader;Password=$(Quote-TelemetryValue $db.environment.GRAFANA_DB_PASSWORD)"
    & dotnet build "$repo/tests/IoT.Checks" -o "$repo/logs/m2-checks" -p:UseAppHost=false --nologo -v quiet
    if($LASTEXITCODE) { throw 'Test build failed.' }
    & dotnet "$repo/logs/m2-checks/IoT.Checks.dll" --telemetry-only
    if($LASTEXITCODE) { throw 'Telemetry checks failed.' }
    & dotnet build "$repo/tests/Diagnostics.Checks" -o "$repo/logs/h2-checks" -p:UseAppHost=false --nologo -v quiet
    if($LASTEXITCODE) { throw 'Test build failed.' }
    & dotnet "$repo/logs/h2-checks/Diagnostics.Checks.dll" --history
    if($LASTEXITCODE) { throw 'History checks failed.' }
} finally {
    $env:TELEMETRY_TEST_ADMIN=$previousAdmin
    $env:TELEMETRY_TEST_READER=$previousReader
}
