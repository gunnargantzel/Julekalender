$ErrorActionPreference = "Stop"
$EnvUrl = "https://gunnar.crm4.dynamics.com"
$Solution = "Julekalender"
$PluginDll = Join-Path $PSScriptRoot "..\backend\plugins\bin\Release\net462\Julekalender.Plugins.dll"
$PluginDll = [IO.Path]::GetFullPath($PluginDll)

$token = az account get-access-token --resource $EnvUrl --query accessToken -o tsv
if (-not $token) { throw "No Dataverse token" }
$headers = @{
  Authorization = "Bearer $token"
  "OData-MaxVersion" = "4.0"
  "OData-Version" = "4.0"
  Accept = "application/json"
  "Content-Type" = "application/json"
  Prefer = "return=representation"
  "MSCRM.SolutionUniqueName" = $Solution
}
$base = "$EnvUrl/api/data/v9.2"

function Label([string]$text) {
  return @{
    "@odata.type" = "Microsoft.Dynamics.CRM.Label"
    LocalizedLabels = @(
      @{
        "@odata.type" = "Microsoft.Dynamics.CRM.LocalizedLabel"
        Label = $text
        LanguageCode = 1033
      }
    )
  }
}

function Get-First($path) {
  $r = Invoke-RestMethod -Uri "$base/$path" -Headers $headers
  if ($r.value -and $r.value.Count -gt 0) { return $r.value[0] }
  return $null
}

# --- Custom API ---
$api = Get-First "customapis?`$filter=uniquename eq 'jul_ExecuteDraw'&`$select=customapiid,uniquename,name"
if ($api) {
  $apiId = $api.customapiid
  Write-Host "Custom API exists $apiId"
} else {
  $body = @{
    uniquename = "jul_ExecuteDraw"
    name = "jul_ExecuteDraw"
    displayname = (Label "Execute Draw")
    description = (Label "Atomic Christmas calendar draw")
    bindingtype = 0
    isfunction = $false
    isprivate = $false
    allowedcustomprocessingsteptype = 0 # Sync only
    executeprivilegename = $null
  } | ConvertTo-Json -Depth 8
  $created = Invoke-RestMethod -Method Post -Uri "$base/customapis" -Headers $headers -Body $body
  $apiId = $created.customapiid
  Write-Host "Created Custom API $apiId"
}

# Request parameters (type 10 = String)
$reqParams = @(
  @{ name = "jul_requestid"; display = "Request Id"; required = $true },
  @{ name = "jul_tokenhash"; display = "Token Hash"; required = $true }
)
foreach ($p in $reqParams) {
  $existing = Get-First "customapirequestparameters?`$filter=uniquename eq '$($p.name)' and _customapiid_value eq $apiId&`$select=customapirequestparameterid"
  if ($existing) {
    Write-Host "Req param exists $($p.name)"
    continue
  }
  $body = @{
    uniquename = $p.name
    name = $p.name
    displayname = (Label $p.display)
    type = 10
    isoptional = -not $p.required
    "customapiid@odata.bind" = "/customapis($apiId)"
  } | ConvertTo-Json -Depth 8
  Invoke-RestMethod -Method Post -Uri "$base/customapirequestparameters" -Headers $headers -Body $body | Out-Null
  Write-Host "Created req param $($p.name)"
}

# Response properties
$respProps = @(
  @{ name = "jul_result"; display = "Result"; type = 10 },
  @{ name = "jul_message"; display = "Message"; type = 10 },
  @{ name = "jul_door"; display = "Door"; type = 10 },
  @{ name = "jul_attemptsremaining"; display = "Attempts Remaining"; type = 7 },
  @{ name = "jul_prizename"; display = "Prize Name"; type = 10 },
  @{ name = "jul_claimcode"; display = "Claim Code"; type = 10 },
  @{ name = "jul_winningid"; display = "Winning Id"; type = 10 }
)
foreach ($p in $respProps) {
  $existing = Get-First "customapiresponseproperties?`$filter=uniquename eq '$($p.name)' and _customapiid_value eq $apiId&`$select=customapiresponsepropertyid"
  if ($existing) {
    Write-Host "Resp prop exists $($p.name)"
    continue
  }
  $body = @{
    uniquename = $p.name
    name = $p.name
    displayname = $p.display
    type = $p.type
    "CustomAPIId@odata.bind" = "/customapis($apiId)"
  } | ConvertTo-Json -Depth 8
  Invoke-RestMethod -Method Post -Uri "$base/customapiresponseproperties" -Headers $headers -Body $body | Out-Null
  Write-Host "Created resp prop $($p.name)"
}

# --- Plugin assembly ---
if (-not (Test-Path $PluginDll)) { throw "Missing plugin DLL: $PluginDll" }
$bytes = [IO.File]::ReadAllBytes($PluginDll)
$content = [Convert]::ToBase64String($bytes)
$asmName = "Julekalender.Plugins"
$existingAsm = Get-First "pluginassemblies?`$filter=name eq '$asmName'&`$select=pluginassemblyid,version,publickeytoken"
if ($existingAsm) {
  $asmId = $existingAsm.pluginassemblyid
  $patch = @{ content = $content } | ConvertTo-Json
  Invoke-RestMethod -Method Patch -Uri "$base/pluginassemblies($asmId)" -Headers $headers -Body $patch | Out-Null
  Write-Host "Updated plugin assembly $asmId"
} else {
  $body = @{
    name = $asmName
    culture = ""
    version = "1.0.0.0"
    publickeytoken = "" # filled from signed assembly if present
    sourcetype = 0 # Database
    isolationmode = 2 # Sandbox
    content = $content
  } | ConvertTo-Json
  $created = Invoke-RestMethod -Method Post -Uri "$base/pluginassemblies" -Headers $headers -Body $body
  $asmId = $created.pluginassemblyid
  Write-Host "Created plugin assembly $asmId"
}

# Plugin type
$typeName = "Julekalender.Plugins.ExecuteDrawPlugin"
$existingType = Get-First "plugintypes?`$filter=typename eq '$typeName'&`$select=plugintypeid"
if ($existingType) {
  $typeId = $existingType.plugintypeid
  Write-Host "Plugin type exists $typeId"
} else {
  $body = @{
    name = $typeName
    typename = $typeName
    friendlyname = "Execute Draw Plugin"
    "pluginassemblyid@odata.bind" = "/pluginassemblies($asmId)"
  } | ConvertTo-Json
  $created = Invoke-RestMethod -Method Post -Uri "$base/plugintypes" -Headers $headers -Body $body
  $typeId = $created.plugintypeid
  Write-Host "Created plugin type $typeId"
}

# SdkMessage for Custom API
$msg = Get-First "sdkmessages?`$filter=name eq 'jul_ExecuteDraw'&`$select=sdkmessageid,name"
if (-not $msg) {
  Start-Sleep 5
  $msg = Get-First "sdkmessages?`$filter=name eq 'jul_ExecuteDraw'&`$select=sdkmessageid,name"
}
if (-not $msg) { throw "SdkMessage jul_ExecuteDraw not found — Custom API may need publish" }
$msgId = $msg.sdkmessageid
Write-Host "SdkMessage $msgId"

$filter = Get-First "sdkmessagefilters?`$filter=_sdkmessageid_value eq $msgId&`$select=sdkmessagefilterid,primaryobjecttypecode"
if (-not $filter) { throw "No sdkmessagefilter for jul_ExecuteDraw" }
$filterId = $filter.sdkmessagefilterid
Write-Host "SdkMessageFilter $filterId"

# Step
$stepName = "Julekalender.Plugins.ExecuteDrawPlugin: jul_ExecuteDraw"
$existingStep = Get-First "sdkmessageprocessingsteps?`$filter=name eq '$stepName'&`$select=sdkmessageprocessingstepid"
if ($existingStep) {
  $stepId = $existingStep.sdkmessageprocessingstepid
  Write-Host "Step exists $stepId"
} else {
  $body = @{
    name = $stepName
    mode = 0 # Sync
    rank = 1
    stage = 40 # PostOperation
    supporteddeployment = 0 # ServerOnly
    asyncautodelete = $false
    "sdkmessageid@odata.bind" = "/sdkmessages($msgId)"
    "sdkmessagefilterid@odata.bind" = "/sdkmessagefilters($filterId)"
    "eventhandler_plugintypeid@odata.bind" = "/plugintypes($typeId)"
  } | ConvertTo-Json
  $created = Invoke-RestMethod -Method Post -Uri "$base/sdkmessageprocessingsteps" -Headers $headers -Body $body
  $stepId = $created.sdkmessageprocessingstepid
  Write-Host "Created step $stepId"
}

Write-Host "DONE Custom API + plugin registration"
Write-Host "API=$apiId ASM=$asmId TYPE=$typeId STEP=$stepId"
