import confetti from 'canvas-confetti'
import { Gift, Sparkles } from 'lucide-react'
import { AnimatePresence, motion } from 'motion/react'
import { useCallback, useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { GiftBox } from '../components/GiftBox'
import { SelfieCapture } from '../components/SelfieCapture'
import { Snow } from '../components/Snow'
import { SoundToggle } from '../components/SoundToggle'
import { useSound } from '../hooks/useSound'
import { api } from '../services/api'
import type { AvailableResponse, DrawResponse, WinningDto } from '../types/api'

type Phase = 'idle' | 'drawing' | 'selfie' | 'result'

/** Formats API localDate (yyyy-MM-dd) as Norwegian dd.MM.yyyy. */
function formatNbDate(isoDate: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(isoDate)
  return m ? `${m[3]}.${m[2]}.${m[1]}` : isoDate
}

export function HomePage() {
  const { enabled, setEnabled, playDrumroll, playWin, radioError } = useSound()
  const [available, setAvailable] = useState<AvailableResponse | null>(null)
  const [phase, setPhase] = useState<Phase>('idle')
  const [countdown, setCountdown] = useState(3)
  const [result, setResult] = useState<DrawResponse | null>(null)
  const [winnings, setWinnings] = useState<WinningDto[]>([])
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [selfieBusy, setSelfieBusy] = useState(false)
  const [pendingWin, setPendingWin] = useState<DrawResponse | null>(null)

  const refresh = useCallback(async () => {
    await api.register()
    const [a, w] = await Promise.all([api.available(), api.winnings()])
    setAvailable(a)
    setWinnings(w)
  }, [])

  useEffect(() => {
    refresh().catch((e: Error) => setError(e.message))
  }, [refresh])

  // Refresh when returning to the app (mobile background → foreground, tab focus).
  useEffect(() => {
    const onVisible = () => {
      if (document.visibilityState !== 'visible') return
      if (phase === 'drawing' || phase === 'selfie') return
      refresh().catch((e: Error) => setError(e.message))
    }
    document.addEventListener('visibilitychange', onVisible)
    window.addEventListener('pageshow', onVisible)
    window.addEventListener('focus', onVisible)
    return () => {
      document.removeEventListener('visibilitychange', onVisible)
      window.removeEventListener('pageshow', onVisible)
      window.removeEventListener('focus', onVisible)
    }
  }, [refresh, phase])

  const handleWin = (res: DrawResponse) => {
    setPendingWin(res)
    setResult(res)
    setPhase('selfie')
    // Play Santa laugh after a short beat so it isn't drowned by the draw chimes
    window.setTimeout(() => {
      void playWin()
    }, 280)
    confetti({ particleCount: 160, spread: 70, origin: { y: 0.65 }, colors: ['#d4af37', '#b91c1c', '#fff8e7'] })
  }

  const runDrawAnimation = async (drawPromise: Promise<DrawResponse>) => {
    setBusy(true)
    setError(null)
    setResult(null)
    setPendingWin(null)
    setPhase('drawing')
    setCountdown(3)
    void playDrumroll()

    for (let c = 3; c >= 1; c--) {
      setCountdown(c)
      await new Promise((r) => setTimeout(r, 700))
    }

    try {
      const res = await drawPromise
      if (res.result === 'WIN') {
        handleWin(res)
      } else {
        setResult(res)
        setPhase('result')
      }
      await refresh()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Noe gikk galt')
      setPhase('idle')
    } finally {
      setBusy(false)
    }
  }

  const onDraw = async () => {
    if (busy || phase === 'drawing' || phase === 'selfie') return
    await runDrawAnimation(api.draw(crypto.randomUUID()))
  }

  const onSelfieCaptured = async (dataUrl: string) => {
    if (!pendingWin?.winningId) {
      setError('Mangler gevinst-ID for selfie.')
      return
    }
    setSelfieBusy(true)
    setError(null)
    try {
      await api.saveSelfie(pendingWin.winningId, dataUrl)
      setPhase('result')
      await refresh()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Kunne ikke lagre selfie')
      throw e
    } finally {
      setSelfieBusy(false)
    }
  }

  const needsSelfie = winnings.some((w) => !w.hasSelfie)
  // Only show "used all attempts" when there are still open doors this user can't draw on.
  // If availableDoors is 0, prizes for opened days are gone — that is not a device/attempt issue.
  const noAttempts =
    (available?.drawOpen ?? false) &&
    (available?.availableDoors ?? 0) > 0 &&
    (available?.attemptsRemaining ?? 0) <= 0
  const selfieDoneForPending =
    pendingWin?.winningId && winnings.find((w) => w.id === pendingWin.winningId)?.hasSelfie

  return (
    <div className="relative mx-auto min-h-screen max-w-lg px-4 pb-16 pt-6">
      <Snow />
      <header className="relative z-10 mb-6 flex items-center justify-between">
        <div>
          <p className="text-xs uppercase tracking-[0.2em] text-gold/80">Powered by Pasinfo</p>
          <h1 className="font-semibold text-2xl text-gold-soft sm:text-3xl">Julekalender 2026</h1>
        </div>
        <div className="flex flex-col items-end gap-1">
          <SoundToggle enabled={enabled} onToggle={setEnabled} />
          {radioError && <p className="max-w-[11rem] text-right text-[10px] text-red-300">{radioError}</p>}
        </div>
      </header>

      <main className="relative z-10 space-y-6">
        <section className="rounded-3xl border border-gold/20 bg-pine-light/50 p-5 shadow-2xl backdrop-blur">
          <div className="mb-4 flex items-center justify-between text-sm text-snow/80">
            <span>{available?.localDate ? formatNbDate(available.localDate) : '…'}</span>
            <span className="inline-flex items-center gap-1 text-gold">
              <Sparkles size={14} /> {available?.availableDoors ?? 0} premier
            </span>
          </div>

          {available && (!available.drawOpen || available.availableDoors === 0) && (
            <p className="mb-4 rounded-2xl bg-berry/20 p-3 text-center text-sm text-cream">
              {available.message || 'Det er ingen trekking i dag.'}
            </p>
          )}

          {phase !== 'selfie' && (
            <GiftBox shaking={phase === 'drawing'} opening={result?.result === 'WIN' && phase === 'result'} />
          )}

          <AnimatePresence mode="wait">
            {phase === 'drawing' && (
              <motion.p
                key="cd"
                initial={{ opacity: 0, scale: 0.8 }}
                animate={{ opacity: 1, scale: 1 }}
                exit={{ opacity: 0 }}
                className="mt-4 text-center text-4xl font-bold text-gold"
              >
                {countdown}
              </motion.p>
            )}
          </AnimatePresence>

          {phase === 'selfie' && pendingWin && (
            <motion.div initial={{ opacity: 0, y: 10 }} animate={{ opacity: 1, y: 0 }} className="mt-2 space-y-3">
              <p className="text-center text-2xl font-bold text-gold">GRATULERER!</p>
              <p className="text-center text-gold-soft">{pendingWin.prize?.name}</p>
              <SelfieCapture onCaptured={onSelfieCaptured} busy={selfieBusy} />
            </motion.div>
          )}

          {phase === 'result' && result && (
            <motion.div
              initial={{ opacity: 0, y: 12 }}
              animate={{ opacity: 1, y: 0 }}
              className="mt-5 rounded-2xl border border-gold/30 bg-pine/80 p-4 text-center"
            >
              {result.result === 'WIN' ? (
                <>
                  <p className="text-2xl font-bold text-gold">GRATULERER!</p>
                  <p className="mt-1 text-cream">{result.message}</p>
                  <p className="mt-3 text-lg text-gold-soft">{result.prize?.name}</p>
                  {selfieDoneForPending &&
                    winnings.find((w) => w.id === pendingWin?.winningId)?.selfieDataUrl && (
                      <img
                        src={winnings.find((w) => w.id === pendingWin?.winningId)!.selfieDataUrl!}
                        alt="Din vinnerselfie"
                        className="mx-auto mt-3 h-36 w-36 rounded-2xl object-cover ring-2 ring-gold/50"
                      />
                    )}
                  <p className="mt-2 text-sm text-snow/70">
                    Åpne luke {result.door} selv på den fysiske julekalenderen.
                  </p>
                </>
              ) : (
                <>
                  <p className="text-xl font-semibold text-gold-soft">{result.message}</p>
                  <p className="mt-2 text-sm text-snow/70">
                    Luke {result.door} · {result.attemptsRemainingForDoor ?? 0} forsøk igjen på denne luken
                  </p>
                </>
              )}
            </motion.div>
          )}

          {noAttempts && phase !== 'drawing' && phase !== 'selfie' && (
            <p className="mt-4 rounded-2xl bg-berry/20 p-3 text-center text-sm text-cream">
              Du har brukt alle tilgjengelige forsøk akkurat nå. Kom tilbake når nye luker åpner — da får du nye
              forsøk!
            </p>
          )}

          {error && <p className="mt-3 text-center text-sm text-red-300">{error}</p>}

          <button
            type="button"
            disabled={busy || phase === 'selfie' || !available?.drawOpen || noAttempts}
            onClick={onDraw}
            className="mt-6 flex w-full items-center justify-center gap-2 rounded-2xl bg-gradient-to-b from-gold to-[#b8860b] px-6 py-4 text-lg font-bold text-pine shadow-lg shadow-black/30 transition enabled:active:scale-[0.98] disabled:cursor-not-allowed disabled:opacity-40"
          >
            <Gift size={22} />
            Prøv lykken!
          </button>

          <p className="mt-3 text-center text-sm text-snow/70">
            {available?.attemptsRemaining ?? 0} forsøk tilgjengelig
          </p>
        </section>

        {(winnings.length > 0 || needsSelfie) && (
          <section className="rounded-3xl border border-gold/20 bg-pine-light/40 p-4">
            <h2 className="mb-2 font-semibold text-gold">Dine gevinster</h2>
            <ul className="space-y-3">
              {winnings.map((w) => (
                <li key={w.id} className="rounded-xl bg-pine/60 px-3 py-3 text-sm">
                  <div className="flex gap-3">
                    {w.selfieDataUrl ? (
                      <img
                        src={w.selfieDataUrl}
                        alt=""
                        className="h-16 w-16 shrink-0 rounded-xl object-cover ring-1 ring-gold/40"
                      />
                    ) : (
                      <div className="flex h-16 w-16 shrink-0 items-center justify-center rounded-xl bg-berry/30 text-xs text-cream">
                        Mangler selfie
                      </div>
                    )}
                    <div className="min-w-0 flex-1">
                      <div className="font-medium text-cream">
                        {w.prizeName} · Luke {w.door}
                      </div>
                      {!w.hasSelfie && (
                        <p className="text-xs text-snow/70">Ta en selfie for å låse gevinsten.</p>
                      )}
                    </div>
                  </div>
                  {!w.hasSelfie && phase !== 'selfie' && (
                    <button
                      type="button"
                      className="mt-2 text-xs text-gold underline"
                      onClick={() => {
                        setPendingWin({
                          result: 'WIN',
                          message: 'HO HO HO! Du vant!',
                          door: w.door,
                          prize: { name: w.prizeName },
                          winningId: w.id,
                          requiresSelfie: true,
                        })
                        setPhase('selfie')
                      }}
                    >
                      Ta selfie nå
                    </button>
                  )}
                </li>
              ))}
            </ul>
          </section>
        )}

        <nav className="flex justify-center text-sm">
          <Link className="text-gold underline-offset-4 hover:underline" to="/admin">
            Admin
          </Link>
        </nav>
      </main>
    </div>
  )
}
