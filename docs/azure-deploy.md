# Azure-distribusjon

## Forutsetninger

- Azure-abonnement og ressursgruppe (navn velges av deg)
- Dataverse-miljø-URL
- Entra ID app-registrering for admin-SPA + API-audience
- Azure CLI / Bicep

## Infrastruktur

```bash
az group create --name <rg> --location <region>
az deployment group create \
  --resource-group <rg> \
  --template-file infrastructure/azure/main.bicep \
  --parameters namePrefix=<prefix>
```

Fyll deretter app-innstillinger på Function App (ikke commit hemmeligheter):

- `Calendar__Mode=Dataverse`
- `Calendar__AllowMock=false`
- `Dataverse__EnvironmentUrl=https://<your-org>.crm4.dynamics.com`
- `Dataverse__AuthMode=ManagedIdentity`
- `Entra__TenantId=...`
- `Entra__ClientId=...`
- `Entra__Audience=...`

## Static Web App

Bygg `apps/web` og deploy til SWA. Koble API til Function App (SWA linked backend) slik at `/api` er same-origin.

Sett SPA-variabler:

- `VITE_ENTRA_CLIENT_ID`
- `VITE_ENTRA_TENANT_ID`
- `VITE_ENTRA_API_SCOPE`
- `VITE_MOCK_ADMIN=false`

## Plugin

Bygg `backend/plugins` (net462), registrer assembly og steg på Custom API `jul_ExecuteDraw` (synchronous PostOperation).

## Admin REST-stier

Azure Functions reserverer host-ruten `/admin`. Produksjons-API for administrasjon ligger derfor under `/api/manage/*` (dashboard, doors, prizes, winners, export, final-distribution). React-UI forblir på `/admin`.

## Verifikasjon før prod

1. Mock-modus kan ikke aktiveres i Production (prosessen stopper).
2. Parallelle trekk mot Custom API — ingen dobbeltvinnere.
3. Admin uten token får 401.
4. Cookies er Secure + HttpOnly på HTTPS.
