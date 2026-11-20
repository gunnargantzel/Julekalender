<#
.SYNOPSIS
  Deploys Julekalender Azure resources into resource group Julekalender (Elise Norge).
#>
param(
  [string]$SubscriptionId = "56a46400-2e68-4a0c-a293-eeaf57fd2e5e",
  [string]$ResourceGroup = "Julekalender",
  [string]$Location = "norwayeast",
  [string]$NamePrefix = "jul"
)

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

az account set --subscription $SubscriptionId
az account show --query "{user:user.name,name:name,id:id}" -o json

az group create `
  --name $ResourceGroup `
  --location $Location `
  --tags project=Julekalender owner=gunnar.gantzel@pasinfo.no `
  | Out-Null

az deployment group create `
  --resource-group $ResourceGroup `
  --template-file (Join-Path $here "main.bicep") `
  --parameters namePrefix=$NamePrefix
