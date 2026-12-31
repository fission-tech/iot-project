# Exercises actual MCP over stdio with a scripted local model.
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$previous=$env:IOT_DATA_CONNECTION
try {
    $db=(& docker compose -f "$repo/compose.yaml" -f "$repo/compose.lab.yaml" config --format json | ConvertFrom-Json).services.timescaledb
    if($LASTEXITCODE) {throw 'Cannot read local Compose settings.'}
    function Quote-AssistantValue([string]$Value) { return "'" + $Value.Replace("'","''") + "'" }
    $env:IOT_DATA_CONNECTION="Host=127.0.0.1;Port=$($db.ports[0].published);Database=$(Quote-AssistantValue $db.environment.POSTGRES_DB);Username=grafana_reader;Password=$(Quote-AssistantValue $db.environment.GRAFANA_DB_PASSWORD);Timeout=3"
    & dotnet build "$repo/src/Diagnostics.Lab" -o "$repo/logs/m3-checks" -p:UseAppHost=false --nologo -v quiet
    if($LASTEXITCODE) {throw 'Assistant test build failed.'}
    Push-Location $repo
    try { & node tests/deployment/assistant-tools.test.cjs; if($LASTEXITCODE){throw 'Assistant tool checks failed.'}
        & node tests/deployment/calculation-live.test.cjs queries; if($LASTEXITCODE){throw 'Calculation checks failed.'}
        $env:IOT_QUESTION_FILE='./period-questions.json'
        try { & node tests/deployment/calculation-live.test.cjs queries; if($LASTEXITCODE){throw 'Period review checks failed.'} } finally { $env:IOT_QUESTION_FILE=$null } }
    finally {Pop-Location}
} finally { $env:IOT_DATA_CONNECTION=$previous }
