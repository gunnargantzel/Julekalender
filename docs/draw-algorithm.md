# Vinneralgoritme

Når en luke opprettes, genereres en kryptografisk tilfeldig vinnerposisjon med:

```csharp
RandomNumberGenerator.GetInt32(1, 31) // inkl. 1, ekskl. 31 → 1..30
```

Posisjonen lagres i Dataverse (`jul_winnerposition`) og returneres **aldri** til frontend.

Hver gyldige trekning øker `jul_drawcount` med 1. Når telleren er lik vinnerposisjonen, vinner den aktuelle enheten, og luken markeres som vunnet.

## Lik sannsynlighet — hva som er likt

- Ved **generering** har hver posisjon 1–30 samme sannsynlighet (1/30).
- Dette er **ikke** det samme som lik vinnersannsynlighet per person/enhet.
- Enhet som trekker tidlig på en luke har annen sjanse enn en som kommer sent, avhengig av gjenværende posisjoner og forsøksgrenser.

## Garanti

En premie er garantert utdelt hvis det gjennomføres minst `winnerPosition` gyldige trekninger på luken (og maksimalt 30). Kommer det ikke nok trekninger, forblir premien tilgjengelig (carry-over) frem til trekningen stenger 22. desember 23:59:59 Europe/Oslo.

## Lukevalg

Backend velger automatisk blant kvalifiserte luker. Luker med lavest `drawCount / maxDraws` prioriteres; ved likhet velges tilfeldig.
