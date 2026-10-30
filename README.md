# Julekalender 2026

NFC-basert digital julekalender for ansatte. React (Vite) + Azure Functions (.NET 8) + Microsoft Dataverse.

## Lokal oppstart (mock — uten Dataverse)

### Backend

```bash
cd backend/functions
dotnet restore
func start
```

Krever [Azure Functions Core Tools](https://learn.microsoft.com/azure/azure-functions/functions-run-local).  
`local.settings.json` er satt til `Calendar__Mode=Mock` og `Calendar__AllowMock=true`.

Mock kan **ikke** kjøre hvis `AZURE_FUNCTIONS_ENVIRONMENT=Production` eller `Dataverse__EnvironmentUrl` er satt.

### Frontend

```bash
cd apps/web
cp .env.example .env   # eller bruk eksisterende .env med VITE_MOCK_ADMIN=true
npm install
npm run dev
```

Åpne http://localhost:5173 — Vite proxyer `/api` til Functions på port 7071.

### Simulere dato

Sett i `apps/web/.env`:

```env
VITE_MOCK_NOW=2026-12-22T10:00:00+01:00
```

Headeren `X-Mock-Now` sendes kun i mock-modus og respekteres av backend når `Calendar:Mode=Mock`.

### Nullstille mock

```http
POST /api/dev/reset
```

(endepunktet er deaktivert utenfor mock.)

### Tester

```bash
dotnet test backend/tests/Julekalender.Tests.csproj
```

## Prosjektstruktur

```text
apps/web                 React PWA
backend/domain           Forretningsregler + mock store
backend/drawcore         Delt trekklogikk (netstandard2.0)
backend/functions        Azure Functions API
backend/dataverse        Dataverse-klient (kun Custom API for trekk)
backend/plugins          Dataverse-plugin (net462)
backend/tests            xUnit + simulator
infrastructure/azure     Bicep
infrastructure/dataverse Schema / deploy-hjelp
docs/                    Arkitektur og sikkerhet
```

## Konfigurasjon

Se `backend/functions/appsettings.json` og `apps/web/.env.example`. Ingen hemmeligheter, tenant-ID-er eller miljø-URL-er er hardkodet.

## Admin-API

React-UI ligger på `/admin`. Azure Functions reserverer host-ruten `/admin`, derfor er REST-endepunktene under `/api/manage/*` (dashboard, doors, prizes, claim, export, final-distribution).

## Dokumentasjon

- [Vinneralgoritme](docs/draw-algorithm.md)
- [Samtidighet](docs/concurrency.md)
- [Dataverse-sikkerhet](docs/dataverse-security.md)
- [Azure-deploy](docs/azure-deploy.md)
- [NFC](docs/nfc.md)
