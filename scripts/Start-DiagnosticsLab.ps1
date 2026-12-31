# Windows x64. First launch downloads the pinned CPU runtime and local model to the ignored state folder.
param([ValidateRange(1,96)][int]$ReplayRun, [switch]$LocalTelemetry,
      [ValidateSet('local','groq')][string]$ModelProvider='groq',
      [ValidateRange(1024,65535)][int]$Port=5400)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$runtime = Join-Path $repo 'state/assistant/runtime'
$labUrl = "http://127.0.0.1:$Port"
if ($LocalTelemetry -and $ReplayRun) { throw 'Choose either local telemetry or a replay.' }
try { $existingRuns = Invoke-RestMethod "$labUrl/api/runs" -TimeoutSec 2 } catch { $existingRuns = $null }
if ($null -ne $existingRuns -and $existingRuns.Count -eq 0) { throw "Local telemetry is already running at $labUrl" }
if ($existingRuns.Count -eq 96 -and $existingRuns[0].asset -like 'SK-*') {
    if ($LocalTelemetry -or $PSBoundParameters.ContainsKey('ReplayRun') -or $PSBoundParameters.ContainsKey('ModelProvider')) { throw 'Stop the running diagnostics lab before changing its settings.' }
    Write-Host "Diagnostics lab is running at $labUrl"
    return
}

function Get-VerifiedFile($Path, $Url, $Digest) {
    if (Test-Path -LiteralPath $Path) {
        if ((Get-FileHash -LiteralPath $Path).Hash -eq $Digest) { return }
        throw "Unexpected digest for $Path. Move that file aside before retrying."
    }
    $partial = "$Path.$PID.partial"
    try {
        & curl.exe -fLsS --retry 2 --connect-timeout 20 -o $partial $Url
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $partial).Hash -ne $Digest) { throw "Download verification failed for $Path" }
        Move-Item -LiteralPath $partial -Destination $Path
    } finally {
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
    }
}

$server = Join-Path $runtime 'llama/llama-server.exe'
$weights = Join-Path $runtime 'local.gguf'
$ownedServer = $null
$previousHistorian = $env:Lab__Historian
$previousGroqKey = $env:GROQ_API_KEY
try {
    if ($ModelProvider -eq 'groq') {
        if ([string]::IsNullOrWhiteSpace($env:GROQ_API_KEY)) {
            $env:GROQ_API_KEY = [Environment]::GetEnvironmentVariable('GROQ_API_KEY', 'User')
        }
        if ([string]::IsNullOrWhiteSpace($env:GROQ_API_KEY)) { throw 'Set GROQ_API_KEY in the process or Windows user environment.' }
    }
    if ($LocalTelemetry) {
        $compose = @('compose','-f',"$repo/compose.yaml",'-f',"$repo/compose.lab.yaml")
        & docker @compose up -d --build --wait lab-simulator lab-gateway
        if ($LASTEXITCODE) { throw 'Local telemetry startup failed. Check Docker Desktop and .env.' }
        # The lab is not always running. The assistant opens only once the time in between is complete.
        & (Join-Path $PSScriptRoot 'Update-LabHistory.ps1')
    }
    if ($ModelProvider -eq 'local') {
        New-Item -ItemType Directory -Force -Path $runtime | Out-Null
        $ready = $false
        try { $ready = (Invoke-RestMethod 'http://127.0.0.1:11439/health' -TimeoutSec 2).status -eq 'ok' } catch {}
    }
    if ($ModelProvider -eq 'local' -and !$ready) {
        $archive = Join-Path $runtime 'llama.zip'
        Get-VerifiedFile $archive 'https://github.com/ggml-org/llama.cpp/releases/download/b13413/llama-b13413-bin-win-cpu-x64.zip' '45d96dc05c6401bf543b2434da79616cd6bd4bfc51f573853abae9520df5641c'
        if (!(Test-Path -LiteralPath $server)) { Expand-Archive -LiteralPath $archive -DestinationPath (Split-Path $server) -Force }
        Get-VerifiedFile $weights 'https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf?download=true' '6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e'
        $ownedServer = Start-Process -FilePath $server -WindowStyle Hidden -PassThru -ArgumentList @(
            '-m', ('"' + $weights + '"'), '--alias','lab-model','--host','127.0.0.1','--port','11439',
            '-c','8192','-t','6','--parallel','1'
            '--jinja'
        ) -RedirectStandardError (Join-Path $runtime 'model.err') -RedirectStandardOutput (Join-Path $runtime 'model.out')
        for ($attempt=0; $attempt -lt 90; $attempt++) {
            if ($ownedServer.HasExited) { throw "Model server exited. See $runtime/model.err" }
            try { $ready = (Invoke-RestMethod 'http://127.0.0.1:11439/health' -TimeoutSec 2).status -eq 'ok' } catch {}
            if ($ready) { break }
            Start-Sleep -Seconds 1
        }
        if (!$ready) { throw 'Timed out loading the local model.' }
    }
    $labArgs = @('--Lab:State', (Join-Path $repo 'state/assistant/data'), '--Lab:Url', $labUrl, '--Lab:ModelProvider', $ModelProvider)
    if ($LocalTelemetry) {
        # Reuse the existing SELECT-only login. Never pass the password on the command line.
        $db = (& docker @compose config --format json | ConvertFrom-Json).services.timescaledb
        if (!$db.environment.GRAFANA_DB_PASSWORD) { throw 'Missing local database reader password.' }
        $password = $db.environment.GRAFANA_DB_PASSWORD.Replace("'", "''")
        $name = $db.environment.POSTGRES_DB.Replace("'", "''")
        $env:Lab__Historian = "Host=127.0.0.1;Port=$($db.ports[0].published);Database='$name';Username=grafana_reader;Password='$password';Timeout=3"
        $labArgs += @('--Lab:LocalTelemetry','true')
        $labArgs += @('--Lab:McpServerPath',"$repo/src/IoT.McpServer/bin/Debug/net8.0/IoT.McpServer.dll")
    }
    if ($PSBoundParameters.ContainsKey('ReplayRun')) { $labArgs += @('--Lab:ReplayRun', $ReplayRun.ToString()) }
    Write-Host "Diagnostics lab opens at $labUrl ($ModelProvider)"
    & dotnet run --project (Join-Path $repo 'src/Diagnostics.Lab') -- @labArgs
    if ($LASTEXITCODE -ne 0) { throw "Diagnostics lab exited with code $LASTEXITCODE" }
} finally {
    $env:Lab__Historian = $previousHistorian
    $env:GROQ_API_KEY = $previousGroqKey
    if ($ownedServer -and !$ownedServer.HasExited) { Stop-Process -Id $ownedServer.Id }
}
