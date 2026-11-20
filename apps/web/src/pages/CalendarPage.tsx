import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { Snow } from '../components/Snow'
import { api } from '../services/api'
import type { CalendarResponse } from '../types/api'

const statusLabel: Record<string, string> = {
  locked: 'Ikke åpnet',
  available: 'Tilgjengelig',
  won: 'Vunnet',
  closed: 'Stengt',
}

const statusClass: Record<string, string> = {
  locked: 'border-white/10 bg-pine/40 text-snow/50',
  available: 'border-gold/50 bg-pine-light text-gold-soft shadow-md shadow-gold/10',
  won: 'border-berry/50 bg-berry/30 text-cream',
  closed: 'border-white/5 bg-black/20 text-snow/40',
}

export function CalendarPage() {
  const [data, setData] = useState<CalendarResponse | null>(null)

  useEffect(() => {
    const load = () => {
      api
        .register()
        .then(() => api.calendar())
        .then(setData)
        .catch(console.error)
    }
    load()

    const onVisible = () => {
      if (document.visibilityState === 'visible') load()
    }
    document.addEventListener('visibilitychange', onVisible)
    window.addEventListener('pageshow', onVisible)
    window.addEventListener('focus', onVisible)
    return () => {
      document.removeEventListener('visibilitychange', onVisible)
      window.removeEventListener('pageshow', onVisible)
      window.removeEventListener('focus', onVisible)
    }
  }, [])

  const byDay = new Map<number, typeof data extends null ? never : CalendarResponse['doors']>()
  data?.doors.forEach((d) => {
    const list = byDay.get(d.day) ?? []
    list.push(d)
    byDay.set(d.day, list)
  })

  return (
    <div className="relative mx-auto min-h-screen max-w-3xl px-4 pb-16 pt-6">
      <Snow count={24} />
      <header className="relative z-10 mb-6">
        <Link to="/" className="text-sm text-gold hover:underline">
          ← Tilbake
        </Link>
        <h1 className="mt-2 text-2xl font-semibold text-gold-soft">Kalenderoversikt</h1>
        <p className="text-sm text-snow/70">24 dager · 2 premier per dag · Hemmelige premier holdes skjult</p>
      </header>

      <div className="relative z-10 grid grid-cols-2 gap-3 sm:grid-cols-3 md:grid-cols-4">
        {Array.from({ length: 24 }, (_, i) => i + 1).map((day) => {
          const doors = byDay.get(day) ?? []
          return (
            <div key={day} className="rounded-2xl border border-gold/15 bg-pine-light/50 p-3 backdrop-blur">
              <div className="mb-2 text-center text-lg font-bold text-gold">{day}.</div>
              <div className="space-y-2">
                {doors.map((door) => (
                  <div
                    key={door.id}
                    className={`rounded-xl border px-2 py-2 text-center text-xs ${statusClass[door.status] ?? statusClass.locked}`}
                  >
                    <div className="font-semibold">{door.slot}</div>
                    <div>{statusLabel[door.status] ?? door.status}</div>
                  </div>
                ))}
              </div>
            </div>
          )
        })}
      </div>
    </div>
  )
}
