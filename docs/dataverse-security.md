# Dataverse Application User og sikkerhetsroller

## Application User

1. Registrer en app-registrering i Entra ID (eller bruk managed identity for Function App).
2. Opprett Application User i Dataverse knyttet til appens objekt-ID.
3. Tildel kun rollen **Jul Calendar App** (least privilege).

## Rolle: Jul Calendar App

På tabellene `jul_kalender`, `jul_luke`, `jul_enhet`, `jul_trekning`, `jul_gevinst`, `jul_auditlog`:

| Privilege | Organization |
|-----------|--------------|
| Create    | Ja           |
| Read      | Ja           |
| Write     | Ja           |
| Delete    | Nei          |
| Append/Append To | Ja    |

I tillegg (Custom API / plugin-kjøring som app-bruker):

- `prvReadPluginType`, `prvReadPluginAssembly`, `prvReadSdkMessage`, `prvReadSdkMessageProcessingStep`, `prvReadCustomAPI`

Ikke gi System Administrator eller brede roller. Deltakere har ingen Dataverse-tilgang.

## Autentisering fra Functions

- **Managed Identity** (anbefalt i Azure): `Dataverse__AuthMode=ManagedIdentity`, Function App system-assigned identity som Application User.
- **Sertifikat**: `Dataverse__AuthMode=Certificate` med `TenantId`, `ClientId`, `CertificateThumbprint`.

## Felt som aldri eksponeres til deltakere

- `jul_winnerposition`
- rå enhetstoken (kun hash lagres)
- rå hentekode i lagring (kun hash; plaintext returneres én gang ved gevinst til samme enhet via API)

## Deploy

Se `infrastructure/dataverse/tables.json` og `Deploy-DataverseSchema.ps1`.
