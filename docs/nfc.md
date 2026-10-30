# NFC-flyt

1. Skriv en HTTPS-URL på NFC-brikken, for eksempel `https://<din-swa-host>/`.
2. Ansatte scanner brikken med telefonen; OS åpner nettleseren.
3. PWA/React-appen laster, kaller `POST /api/devices/register` og setter enhet-cookie.
4. Brukeren trykker «Prøv lykken!» — ingen innlogging.

Det brukes ikke device fingerprinting. Cookie-sletting, privat modus og bytte av nettleser gir ny enhet — dette er en akseptert begrensning.
