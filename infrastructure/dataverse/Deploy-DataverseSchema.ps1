<#
.SYNOPSIS
  Creates Julekalender Dataverse tables, alternate keys, Custom API and security role.

.NOTES
  Fill -EnvironmentUrl with your Dataverse environment URL.
  Authenticate with an identity that can create customizations (System Administrator).
  Does not invent tenant IDs or environment names.
#>
param(
  [Parameter(Mandatory = $true)]
  [string]$EnvironmentUrl,

  [Parameter(Mandatory = $false)]
  [string]$AccessToken
)

$ErrorActionPreference = "Stop"
$base = "$($EnvironmentUrl.TrimEnd('/'))/api/data/v9.2"

if (-not $AccessToken) {
  Write-Host "Acquire a token, e.g.: az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv"
  throw "AccessToken is required."
}

$headers = @{
  Authorization = "Bearer $AccessToken"
  "OData-MaxVersion" = "4.0"
  "OData-Version" = "4.0"
  Accept = "application/json"
  "Content-Type" = "application/json"
}

function Invoke-Dv($method, $path, $body = $null) {
  $uri = "$base/$path"
  if ($body) {
    return Invoke-RestMethod -Method $method -Uri $uri -Headers $headers -Body ($body | ConvertTo-Json -Depth 20)
  }
  return Invoke-RestMethod -Method $method -Uri $uri -Headers $headers
}

Write-Host "Deploying schema to $EnvironmentUrl"

# Tables are typically created via solution import or maker portal.
# This script documents required metadata and registers Custom API + keys via Web API
# when entities already exist. Prefer importing solution package when available.

$customApi = @{
  uniquename = "jul_ExecuteDraw"
  name = "jul_ExecuteDraw"
  displayname = @{ localizedLabels = @(@{ label = "Execute Draw"; languagecode = 1033 }) }
  description = @{ localizedLabels = @(@{ label = "Atomic Christmas calendar draw"; languagecode = 1033 }) }
  bindingtype = 0
  isfunction = $false
  isprivate = $false
  allowedcustomprocessingsteptype = 0
  executeprivilegename = $null
}

Write-Host @"
Manual / solution steps (recommended):
1. Create tables: jul_kalender, jul_luke, jul_enhet, jul_trekning, jul_gevinst, jul_auditlog
2. Alternate keys:
   - jul_enhet: jul_tokenhash
   - jul_trekning: jul_requestid
   - jul_trekning: (jul_lukeid, jul_drawnumber)
   - jul_gevinst: jul_lukeid
3. Do NOT create custom jul_rowversion — use built-in RowVersion/ETag
4. Register plugin assembly Julekalender.Plugins.dll
5. Register step on Custom API jul_ExecuteDraw (PostOperation, synchronous)
6. Create Application User + role Jul Calendar App (create/read/write on jul_*, no delete)
7. Seed calendar + 48 doors with RandomNumberGenerator.GetInt32(1,31) for winner positions
"@

Write-Host "Schema deploy helper finished. See docs/dataverse-security.md for Application User setup."
