import { PublicClientApplication } from '@azure/msal-browser'
import { Download, Images, RotateCcw, Shield } from 'lucide-react'
import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api, clearAdminPin, getStoredAdminPin, storeAdminPin } from '../services/api'
import type { AdminDashboard, AdminDoor } from '../types/api'

const clientId = import.meta.env.VITE_ENTRA_CLIENT_ID as string | undefined
const tenantId = import.meta.env.VITE_ENTRA_TENANT_ID as string | undefined
const apiScope = import.meta.env.VITE_ENTRA_API_SCOPE as string | undefined
const mockAdmin = import.meta.env.VITE_MOCK_ADMIN === 'true'
const expectedPin = (import.meta.env.VITE_ADMIN_PIN as string | undefined) ?? '007'
const wallOfFameKey = (import.meta.env.VITE_WALL_OF_FAME_KEY as string | undefined) ?? '7f6587365d9e48f2b8773edb'
const wallOfFameUrl = `/api/wall-of-fame/page?k=${encodeURIComponent(wallOfFameKey)}`

function winStatusLabel(status: string) {
  if (status === 'Unclaimed') return 'Luke ikke åpnet'
  if (status === 'Claimed') return 'Luke åpnet'
  return status
}

export function AdminPage() {
  const [unlocked, setUnlocked] = useState(() => getStoredAdminPin() === expectedPin)
  const [pinInput, setPinInput] = useState('')
  const [pinError, setPinError] = useState<string | null>(null)
  const [token, setToken] = useState<string | undefined>()
  const [dashboard, setDashboard] = useState<AdminDashboard | null>(null)
  const [doors, setDoors] = useState<AdminDoor[]>([])
  const [error, setError] = useState<string | null>(null)
  const [selectedDoor, setSelectedDoor] = useState<AdminDoor | null>(null)
  const [prizeName, setPrizeName] = useState('')
  const [prizeDescription, setPrizeDescription] = useState('')
  const [resetBusy, setResetBusy] = useState(false)

  const msal = useMemo(() => {
    if (!clientId || !tenantId) return null
    return new PublicClientApplication({
      auth: {
        clientId,
        authority: `https://login.microsoftonline.com/${tenantId}`,
        redirectUri: window.location.origin + '/admin',
      },
      cache: { cacheLocation: 'sessionStorage' },
    })
  }, [])

  const load = useCallback(async (accessToken?: string) => {
    const [d, doorsRes] = await Promise.all([
      api.adminDashboard(accessToken),
      api.adminDoors(accessToken),
    ])
    setDashboard(d)
    setDoors(doorsRes)
  }, [])

  useEffect(() => {
    if (!unlocked) return
    if (mockAdmin) {
      load(undefined).catch((e: Error) => setError(e.message))
      return
    }
    if (!msal) {
      setError('Entra ID er ikke konfigurert. Sett VITE_ENTRA_* eller VITE_MOCK_ADMIN=true for lokal mock.')
    }
  }, [load, msal, unlocked])

  const submitPin = (e: FormEvent) => {
    e.preventDefault()
    if (pinInput.trim() !== expectedPin) {
      setPinError('Feil PIN')
      return
    }
    storeAdminPin(pinInput.trim())
    setPinError(null)
    setUnlocked(true)
  }

  const logoutPin = () => {
    clearAdminPin()
    setUnlocked(false)
    setDashboard(null)
    setDoors([])
    setPinInput('')
  }

  const login = async () => {
    if (!msal || !apiScope) {
      setError('Mangler Entra-konfigurasjon')
      return
    }
    await msal.initialize()
    const result = await msal.loginPopup({ scopes: [apiScope] })
    setToken(result.accessToken)
    await load(result.accessToken)
  }

  if (!unlocked) {
    return (
      <div className="mx-auto flex min-h-screen max-w-sm flex-col justify-center px-4 text-cream">
        <Link to="/" className="mb-6 text-sm text-gold hover:underline">
          ← Spill
        </Link>
        <h1 className="mb-2 flex items-center gap-2 text-2xl font-semibold text-gold-soft">
          <Shield size={22} /> Admin
        </h1>
        <p className="mb-4 text-sm text-snow/70">Oppgi PIN for å åpne administrasjon.</p>
        <form onSubmit={submitPin} className="space-y-3">
          <input
            type="password"
            inputMode="numeric"
            autoComplete="one-time-code"
            value={pinInput}
            onChange={(e) => setPinInput(e.target.value)}
            className="w-full rounded-xl border border-gold/30 bg-pine px-4 py-3 text-center text-lg tracking-[0.4em] text-cream"
            placeholder="PIN"
            autoFocus
          />
          {pinError && <p className="text-sm text-red-300">{pinError}</p>}
          <button type="submit" className="w-full rounded-xl bg-gold py-3 font-semibold text-pine">
            Åpne
          </button>
        </form>
      </div>
    )
  }

  const savePrize = async () => {
    if (!selectedDoor) return
    await api.adminUpsertPrize(
      {
        doorId: selectedDoor.id,
        prizeName,
        prizeDescription,
        prizeImageUrl: selectedDoor.prizeImageUrl ?? undefined,
      },
      token,
    )
    await load(token)
  }

  const toggleDoor = async (door: AdminDoor) => {
    const next = door.status === 'Closed' ? 'Available' : 'Closed'
    await api.adminPatchDoor(door.id, { status: next }, token)
    await load(token)
  }

  const exportCsv = async () => {
    const csv = await api.adminExport(token)
    const blob = new Blob([csv], { type: 'text/csv' })
    const url = URL.createObjectURL(blob)
    const a = document.createElement('a')
    a.href = url
    a.download = 'julekalender-stats.csv'
    a.click()
    URL.revokeObjectURL(url)
  }

  const finalDistribute = async () => {
    if (!confirm('Steng alle udelte luker? Dette endrer ikke historiske trekninger.')) return
    await api.adminFinalDistribute(token)
    await load(token)
  }

  const resetTestData = async () => {
    if (
      !confirm(
        'Nullstill testdata? Sletter alle trekninger (forsøk), gevinster, åpner 2 testluker for i dag, og setter desember-lukene tilbake til start.',
      )
    ) {
      return
    }
    setResetBusy(true)
    setError(null)
    try {
      const result = await api.adminResetTest(token)
      await load(token)
      alert(
        `Nullstilt: ${result.drawsDeleted} forsøk/trekninger, ${result.winsDeleted} gevinster, ${result.doorsReset} luker. Hard-refresh spill-siden for å se nye forsøk.`,
      )
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Nullstilling feilet')
    } finally {
      setResetBusy(false)
    }
  }

  return (
    <div className="mx-auto min-h-screen max-w-6xl px-4 py-6 text-cream">
      <header className="mb-6 flex flex-wrap items-center justify-between gap-3">
        <div>
          <Link to="/" className="text-sm text-gold hover:underline">
            ← Spill
          </Link>
          <h1 className="mt-1 flex items-center gap-2 text-2xl font-semibold text-gold-soft">
            <Shield size={22} /> Admin
          </h1>
        </div>
        <div className="flex gap-2">
          {!mockAdmin && (
            <button
              type="button"
              onClick={login}
              className="rounded-xl bg-gold px-4 py-2 font-semibold text-pine"
            >
              Logg inn med Entra ID
            </button>
          )}
          {mockAdmin && (
            <span className="rounded-full border border-gold/40 px-3 py-1 text-xs text-gold">Mock-admin</span>
          )}
          <button
            type="button"
            onClick={logoutPin}
            className="rounded-xl border border-gold/30 px-3 py-1 text-xs text-gold-soft"
          >
            Lås
          </button>
        </div>
      </header>

      {error && <p className="mb-4 rounded-xl bg-berry/30 p-3 text-sm">{error}</p>}

      {dashboard && (
        <section className="mb-6 grid grid-cols-2 gap-3 md:grid-cols-4">
          {[
            ['Premier totalt', dashboard.totalPrizes],
            ['Utdelte', dashboard.awardedPrizes],
            ['Tilgjengelige', dashboard.availablePrizes],
            ['Trekninger', dashboard.totalDraws],
            ['Unike enheter', dashboard.uniqueDevices],
            ['Luke ikke åpnet', dashboard.unclaimedWins],
            ['Ikke vunnet', dashboard.unwonPrizes],
          ].map(([label, value]) => (
            <div key={label as string} className="rounded-2xl border border-gold/20 bg-pine-light/50 p-4">
              <div className="text-xs uppercase tracking-wide text-snow/60">{label}</div>
              <div className="text-2xl font-bold text-gold">{value as number}</div>
            </div>
          ))}
        </section>
      )}

      <section className="mb-6 flex flex-wrap gap-2">
        <a
          href={wallOfFameUrl}
          target="_blank"
          rel="noreferrer"
          className="inline-flex items-center gap-2 rounded-xl border border-gold/40 bg-gold/10 px-3 py-2 text-sm text-gold-soft hover:bg-gold/20"
        >
          <Images size={16} /> Tidligere vinnere
        </a>
        <button
          type="button"
          onClick={exportCsv}
          className="inline-flex items-center gap-2 rounded-xl border border-gold/40 px-3 py-2 text-sm"
        >
          <Download size={16} /> Eksporter CSV
        </button>
        <button
          type="button"
          onClick={finalDistribute}
          className="rounded-xl border border-berry/50 bg-berry/20 px-3 py-2 text-sm"
        >
          Sluttfordeling
        </button>
        <button
          type="button"
          disabled={resetBusy}
          onClick={resetTestData}
          className="inline-flex items-center gap-2 rounded-xl border border-gold/50 bg-gold/10 px-3 py-2 text-sm text-gold disabled:opacity-40"
        >
          <RotateCcw size={16} />
          {resetBusy ? 'Nullstiller…' : 'Nullstill testdata'}
        </button>
      </section>

      <section className="mb-6 grid gap-4 lg:grid-cols-2">
        <div className="rounded-2xl border border-gold/20 bg-pine-light/40 p-4">
          <h2 className="mb-3 font-semibold text-gold">Luker</h2>
          <div className="max-h-96 space-y-2 overflow-y-auto">
            {doors.map((d) => (
              <button
                type="button"
                key={d.id}
                onClick={() => {
                  setSelectedDoor(d)
                  setPrizeName(d.prizeName)
                  setPrizeDescription(d.prizeDescription)
                }}
                className="flex w-full items-center justify-between rounded-xl bg-pine/60 px-3 py-2 text-left text-sm hover:bg-pine"
              >
                <span>
                  {d.label} · {d.status} · {d.drawCount}/{d.maxDraws}
                </span>
                <span className="text-gold-soft">{d.prizeName}</span>
              </button>
            ))}
          </div>
        </div>

        <div className="rounded-2xl border border-gold/20 bg-pine-light/40 p-4">
          <h2 className="mb-3 font-semibold text-gold">Rediger premie</h2>
          {selectedDoor ? (
            <div className="space-y-3">
              <p className="text-sm text-snow/70">Luke {selectedDoor.label}</p>
              <input
                value={prizeName}
                onChange={(e) => setPrizeName(e.target.value)}
                className="w-full rounded-xl border border-white/10 bg-pine px-3 py-2"
                placeholder="Premienavn"
              />
              <textarea
                value={prizeDescription}
                onChange={(e) => setPrizeDescription(e.target.value)}
                className="w-full rounded-xl border border-white/10 bg-pine px-3 py-2"
                rows={3}
                placeholder="Beskrivelse"
              />
              <p className="text-xs text-snow/50">
                Premiebilde: lim inn HTTPS-URL i feltet under (opplasting via blob kan kobles i Azure).
              </p>
              <input
                defaultValue={selectedDoor.prizeImageUrl ?? ''}
                onBlur={(e) =>
                  setSelectedDoor({ ...selectedDoor, prizeImageUrl: e.target.value || null })
                }
                className="w-full rounded-xl border border-white/10 bg-pine px-3 py-2"
                placeholder="https://…/premie.jpg"
              />
              <div className="flex gap-2">
                <button type="button" onClick={savePrize} className="rounded-xl bg-gold px-4 py-2 font-semibold text-pine">
                  Lagre
                </button>
                <button
                  type="button"
                  onClick={() => toggleDoor(selectedDoor)}
                  className="rounded-xl border border-gold/40 px-4 py-2"
                >
                  {selectedDoor.status === 'Closed' ? 'Åpne luke' : 'Steng luke'}
                </button>
              </div>
            </div>
          ) : (
            <p className="text-sm text-snow/60">Velg en luke i listen.</p>
          )}
        </div>
      </section>

      {dashboard && dashboard.winners.length > 0 && (
        <section className="rounded-2xl border border-gold/20 bg-pine-light/40 p-4">
          <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
            <h2 className="font-semibold text-gold">Vinnere</h2>
            <a
              href={wallOfFameUrl}
              target="_blank"
              rel="noreferrer"
              className="inline-flex items-center gap-1.5 text-sm text-gold underline hover:text-gold-soft"
            >
              <Images size={14} /> Åpne Wall of Fame
            </a>
          </div>
          <ul className="space-y-2 text-sm">
            {dashboard.winners.map((w) => (
              <li
                key={w.id}
                className="flex items-center justify-between gap-3 rounded-xl bg-pine/60 px-3 py-2"
              >
                <div className="min-w-0 flex-1">
                  <div className="truncate font-medium text-cream">
                    {w.prizeName} · {w.door}
                  </div>
                  <div className="text-xs text-snow/60">{winStatusLabel(w.status)}</div>
                </div>
                <div className="flex shrink-0 items-center gap-3">
                  {w.selfieDataUrl ? (
                    <img
                      src={w.selfieDataUrl}
                      alt="Vinnerselfie"
                      className="h-14 w-14 rounded-lg object-cover ring-1 ring-gold/40"
                    />
                  ) : (
                    <div className="flex h-14 w-14 items-center justify-center rounded-lg bg-black/30 text-[10px] text-snow/50">
                      ingen selfie
                    </div>
                  )}
                  {w.status === 'Unclaimed' && (
                    <button
                      type="button"
                      className="whitespace-nowrap text-gold underline"
                      onClick={() => api.adminClaim(w.id, token).then(() => load(token))}
                    >
                      Bekreft at luken er åpnet
                    </button>
                  )}
                </div>
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  )
}
