# Run against the .NET Configuration service to add the local Modbus replay as one device.
param([uri]$Registry = 'http://127.0.0.1:5300',[ValidateRange(1,65535)][int]$Port=15020)
$ErrorActionPreference='Stop'
$interfaceId = "diag-loopback-$Port"
$deviceId = "diag-skid-$Port"
$names = 'Demand','FilterDifferential','Flow','BearingVibration','HousingTemperature','Running'
$units = '%','kPa','L/min','mm/s RMS','degC','state'
$metrics = for ($i=0; $i -lt $names.Count; $i++) {
    $scale = if ($i -eq 5) { 1 } else { 0.01 }
    @{ name=$names[$i]; register='holding'; address=$i; dataType='int16'; scale=$scale; unit=$units[$i] }
}
$body = @{
    newInterface=@{ id=$interfaceId; type='ModbusTcp'; settings=@{host='127.0.0.1';port=$Port} }
    device=@{ id=$deviceId; interfaceId=$interfaceId; enabled=$true; unitId=1; pollIntervalSeconds=1
        description='Diagnostics lab simulated skid replay'; metrics=@($metrics) }
} | ConvertTo-Json -Depth 6
# This create-only endpoint handles both records in one transaction and rejects existing IDs.
Invoke-RestMethod -Uri ([uri]::new($Registry,'/devices/with-interface')) -Method Post -ContentType 'application/json' -Body $body
