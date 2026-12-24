# Reads the fictional equipment PDFs into the document_sections table for the assistant's document search. Repeating replaces them.
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$compose=@('compose','-f',"$repo/compose.yaml",'-f',"$repo/compose.lab.yaml")
$previous=$env:IOT_DOCUMENTS_DATABASE
try {
    $config=& docker @compose config --format json | ConvertFrom-Json
    if($LASTEXITCODE) { throw 'Cannot read local Compose configuration.' }
    $db=$config.services.timescaledb
    function Quote-DatabaseValue([string]$Value) { return "'" + $Value.Replace("'","''") + "'" }
    $env:IOT_DOCUMENTS_DATABASE="Host=127.0.0.1;Port=$($db.ports[0].published);Database=$(Quote-DatabaseValue $db.environment.POSTGRES_DB);Username=$(Quote-DatabaseValue $db.environment.POSTGRES_USER);Password=$(Quote-DatabaseValue $db.environment.POSTGRES_PASSWORD)"
    & dotnet run --project "$repo/src/IoT.Documents" -- import "$repo/docs/equipment"
    if($LASTEXITCODE) { throw 'Document import failed.' }
} finally { $env:IOT_DOCUMENTS_DATABASE=$previous }
