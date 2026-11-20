$ErrorActionPreference = "Stop"
$EnvUrl = "https://gunnar.crm4.dynamics.com"
$RoleId = "25e67484-a6d4-f111-a05b-70a8a53b5990"
$PrincipalId = "a3898061-df70-46f1-8f9c-69a9d6c40f1e"
$Entities = @("jul_kalender","jul_luke","jul_enhet","jul_trekning","jul_gevinst","jul_auditlog")

$token = az account get-access-token --resource $EnvUrl --query accessToken -o tsv
if (-not $token) { throw "No access token for Dataverse" }

$headers = @{
  Authorization = "Bearer $token"
  "OData-MaxVersion" = "4.0"
  "OData-Version" = "4.0"
  Accept = "application/json"
  "Content-Type" = "application/json"
  Prefer = "return=representation"
}
$base = "$EnvUrl/api/data/v9.2"

$privs = @()
foreach ($e in $Entities) {
  foreach ($p in @("Create","Read","Write","Append","AppendTo")) {
    $name = "prv${p}${e}"
    $uri = "$base/privileges?`$filter=name eq '$name'&`$select=privilegeid,name"
    try {
      $res = Invoke-RestMethod -Uri $uri -Headers $headers
      foreach ($row in $res.value) {
        $privs += @{ PrivilegeId = $row.privilegeid; Depth = "Global" }
        Write-Host "Found $($row.name)"
      }
    } catch {
      Write-Host "Miss $name : $($_.Exception.Message)"
    }
  }
}

# Required for Custom API plugin execution as application user
foreach ($name in @(
  "prvReadPluginType",
  "prvReadPluginAssembly",
  "prvReadSdkMessageProcessingStep",
  "prvReadSdkMessage",
  "prvReadCustomAPI",
  "prvAppendPluginType",
  "prvAppendToPluginType",
  "prvReadplugin"
)) {
  $uri = "$base/privileges?`$filter=name eq '$name'&`$select=privilegeid,name"
  try {
    $res = Invoke-RestMethod -Uri $uri -Headers $headers
    foreach ($row in $res.value) {
      $privs += @{ PrivilegeId = $row.privilegeid; Depth = "Global" }
      Write-Host "Found $($row.name)"
    }
  } catch {
    Write-Host "Miss $name : $($_.Exception.Message)"
  }
}
Write-Host "Total privileges: $($privs.Count)"
$body = @{ Privileges = $privs } | ConvertTo-Json -Depth 5
try {
  Invoke-RestMethod -Method Post -Uri "$base/roles($RoleId)/Microsoft.Dynamics.CRM.ReplacePrivilegesRole" -Headers $headers -Body $body | Out-Null
  Write-Host "ReplacePrivilegesRole OK"
} catch {
  Write-Host "ReplacePrivilegesRole failed: $($_.Exception.Message)"
  $_.ErrorDetails.Message
}

$sp = az ad sp show --id $PrincipalId -o json | ConvertFrom-Json
Write-Host "SP appId=$($sp.appId) id=$($sp.id)"
$bu = Invoke-RestMethod -Uri "$base/businessunits?`$filter=parentbusinessunitid eq null&`$select=businessunitid&`$top=1" -Headers $headers
$buId = $bu.value[0].businessunitid

$existing = Invoke-RestMethod -Uri "$base/systemusers?`$filter=azureactivedirectoryobjectid eq $PrincipalId&`$select=systemuserid,fullname&`$top=1" -Headers $headers
if ($existing.value.Count -gt 0) {
  $userId = $existing.value[0].systemuserid
  Write-Host "App user exists $userId"
} else {
  $createBody = @{
    applicationid = $sp.appId
    azureactivedirectoryobjectid = $PrincipalId
    "businessunitid@odata.bind" = "/businessunits($buId)"
  } | ConvertTo-Json
  $created = Invoke-RestMethod -Method Post -Uri "$base/systemusers" -Headers $headers -Body $createBody
  $userId = $created.systemuserid
  Write-Host "Created app user $userId"
}

$ref = @{ "@odata.id" = "$base/roles($RoleId)" } | ConvertTo-Json
try {
  Invoke-RestMethod -Method Post -Uri "$base/systemusers($userId)/systemuserroles_association/`$ref" -Headers $headers -Body $ref | Out-Null
  Write-Host "Role assigned"
} catch {
  Write-Host "Role assign: $($_.Exception.Message)"
  if ($_.ErrorDetails) { $_.ErrorDetails.Message }
}

Write-Host "DONE role+user"
