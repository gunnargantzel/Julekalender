# Samtidighet og dobbeltvinnere

## Krav

To brukere skal aldri kunne vinne samme luke.

## Løsning

Produksjonstrekning har **én** skrivesti: Custom API `jul_ExecuteDraw`, kjørt synkront av plugin `ExecuteDrawPlugin`.

Azure Functions skal **ikke** oppdatere `jul_drawcount` direkte via Web API PATCH. Hvis Custom API feiler, avvises trekningen (fail closed). Det finnes ingen fallback som trekker lokalt mot produksjonsdata.

## Garantier

1. **Unik alternate key** på `jul_gevinst.jul_lukeid` — maks én gevinst per luke.
2. **Unik alternate key** på `(jul_lukeid, jul_drawnumber)` — samme trekknummer kan ikke registreres to ganger.
3. **Unik alternate key** på `jul_requestid` — idempotente replay.
4. **Innebygd RowVersion/ETag** på `jul_luke` med `ConcurrencyBehavior.IfRowVersionMatches` (eller tilsvarende Update med RowVersion).
5. Begrenset **retry** ved RowVersion-/nøkkelkonflikt med ny lesing.

En Dataverse-plugintransaksjon alene er **ikke** nok. De unike nøklene og RowVersion er de harde garantiene.

## Mock / CI

`MockCalendarStore` speiler samme semantikk (lås + RowVersion + unike nøkler) og testes med parallelle kall.

## Før produksjonssetting

Kjør integrasjonstest mot et Dataverse-utviklingsmiljø med parallelle `jul_ExecuteDraw`-kall. Hvis atomisk oppførsel ikke kan verifiseres, **stopp** — ikke gå i produksjon.
