# Windows x64. First launch downloads the pinned CPU runtime and local model to the ignored state folder.
param([ValidateRange(1,96)][int]$ReplayRun)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$runtime = Join-Path $repo 'state/assistant/runtime'
New-Item -ItemType Directory -Force -Path $runtime | Out-Null
try { $existingRuns = Invoke-RestMethod 'http://127.0.0.1:5400/api/runs' -TimeoutSec 2 } catch { $existingRuns = @() }
if ($existingRuns.Count -eq 96 -and $existingRuns[0].asset -like 'SK-*') {
    if ($PSBoundParameters.ContainsKey('ReplayRun')) { throw 'Stop the running diagnostics lab before starting a different Modbus replay.' }
    Write-Host 'Diagnostics lab is running at http://127.0.0.1:5400'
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
try {
    $ready = $false
    try { $ready = (Invoke-RestMethod 'http://127.0.0.1:11439/health' -TimeoutSec 2).status -eq 'ok' } catch {}
    if (!$ready) {
        $archive = Join-Path $runtime 'llama.zip'
        Get-VerifiedFile $archive 'https://github.com/ggml-org/llama.cpp/releases/download/b13413/llama-b13413-bin-win-cpu-x64.zip' '45d96dc05c6401bf543b2434da79616cd6bd4bfc51f573853abae9520df5641c'
        if (!(Test-Path -LiteralPath $server)) { Expand-Archive -LiteralPath $archive -DestinationPath (Split-Path $server) -Force }
        Get-VerifiedFile $weights 'https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf?download=true' '6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e'
        $ownedServer = Start-Process -FilePath $server -WindowStyle Hidden -PassThru -ArgumentList @(
            '-m', ('"' + $weights + '"'), '--alias','lab-model','--host','127.0.0.1','--port','11439',
            '-c','8192','-t','6','--parallel','1'
        ) -RedirectStandardError (Join-Path $runtime 'model.err') -RedirectStandardOutput (Join-Path $runtime 'model.out')
        for ($attempt=0; $attempt -lt 90; $attempt++) {
            if ($ownedServer.HasExited) { throw "Model server exited. See $runtime/model.err" }
            try { $ready = (Invoke-RestMethod 'http://127.0.0.1:11439/health' -TimeoutSec 2).status -eq 'ok' } catch {}
            if ($ready) { break }
            Start-Sleep -Seconds 1
        }
        if (!$ready) { throw 'Timed out loading the local model.' }
    }
    $labArgs = @('--Lab:State', (Join-Path $repo 'state/assistant/data'))
    if ($PSBoundParameters.ContainsKey('ReplayRun')) { $labArgs += @('--Lab:ReplayRun', $ReplayRun.ToString()) }
    Write-Host 'Diagnostics lab opens at http://127.0.0.1:5400'
    & dotnet run --project (Join-Path $repo 'src/Diagnostics.Lab') -- @labArgs
    if ($LASTEXITCODE -ne 0) { throw "Diagnostics lab exited with code $LASTEXITCODE" }
} finally {
    if ($ownedServer -and !$ownedServer.HasExited) { Stop-Process -Id $ownedServer.Id }
}
