import { useCallback, useEffect, useRef, useState } from 'react'

const STORAGE_KEY = 'jul_sound_enabled'

/** The Christmas Station live stream. Page: https://thechristmasstation.org/ */
export const JULERADIO_STREAM_URL = 'https://stream.radio.co/s63541ce9b/listen'

function rnd(min: number, max: number) {
  return min + Math.random() * (max - min)
}

function ensureNoiseBuffer(ctx: AudioContext, seconds = 0.35) {
  const length = Math.floor(ctx.sampleRate * seconds)
  const buffer = ctx.createBuffer(1, length, ctx.sampleRate)
  const data = buffer.getChannelData(0)
  for (let i = 0; i < length; i++) {
    data[i] = (Math.random() * 2 - 1) * Math.pow(1 - i / length, 0.6)
  }
  return buffer
}

function playHo(ctx: AudioContext, when: number, pitch: number, duration: number, volume: number) {
  const amp = ctx.createGain()
  amp.connect(ctx.destination)
  amp.gain.setValueAtTime(0.001, when)
  amp.gain.exponentialRampToValueAtTime(volume, when + 0.05)
  amp.gain.setValueAtTime(volume * 0.85, when + duration * 0.35)
  amp.gain.exponentialRampToValueAtTime(0.001, when + duration)

  const filter = ctx.createBiquadFilter()
  filter.type = 'lowpass'
  filter.frequency.setValueAtTime(700, when)
  filter.frequency.exponentialRampToValueAtTime(320, when + duration)
  filter.Q.value = 1.4
  filter.connect(amp)

  const o1 = ctx.createOscillator()
  const o2 = ctx.createOscillator()
  const o3 = ctx.createOscillator()
  o1.type = 'sawtooth'
  o2.type = 'triangle'
  o3.type = 'sine'
  o1.frequency.setValueAtTime(pitch, when)
  o2.frequency.setValueAtTime(pitch * 1.5, when)
  o3.frequency.setValueAtTime(pitch * 2.02, when)
  o1.frequency.exponentialRampToValueAtTime(pitch * 0.78, when + duration)
  o2.frequency.exponentialRampToValueAtTime(pitch * 1.15, when + duration)
  o3.frequency.exponentialRampToValueAtTime(pitch * 1.55, when + duration)

  const mix1 = ctx.createGain()
  const mix2 = ctx.createGain()
  const mix3 = ctx.createGain()
  mix1.gain.value = 0.45
  mix2.gain.value = 0.35
  mix3.gain.value = 0.2
  o1.connect(mix1)
  o2.connect(mix2)
  o3.connect(mix3)
  mix1.connect(filter)
  mix2.connect(filter)
  mix3.connect(filter)

  const noise = ctx.createBufferSource()
  const nGain = ctx.createGain()
  const nFilter = ctx.createBiquadFilter()
  noise.buffer = ensureNoiseBuffer(ctx, duration + 0.05)
  nFilter.type = 'bandpass'
  nFilter.frequency.value = 800
  nGain.gain.setValueAtTime(0.001, when)
  nGain.gain.exponentialRampToValueAtTime(volume * 0.35, when + 0.04)
  nGain.gain.exponentialRampToValueAtTime(0.001, when + duration * 0.75)
  noise.connect(nFilter)
  nFilter.connect(nGain)
  nGain.connect(amp)

  o1.start(when)
  o2.start(when)
  o3.start(when)
  noise.start(when)
  const stopAt = when + duration + 0.05
  o1.stop(stopAt)
  o2.stop(stopAt)
  o3.stop(stopAt)
  noise.stop(stopAt)
}

function playSleighSparkle(ctx: AudioContext, when: number) {
  ;[1800, 2400, 3100, 3900].forEach((f, i) => {
    const t = when + i * 0.06
    const osc = ctx.createOscillator()
    const gain = ctx.createGain()
    osc.type = 'sine'
    osc.frequency.value = f + rnd(-60, 60)
    gain.gain.setValueAtTime(0.001, t)
    gain.gain.exponentialRampToValueAtTime(0.07, t + 0.01)
    gain.gain.exponentialRampToValueAtTime(0.001, t + 0.11)
    osc.connect(gain)
    gain.connect(ctx.destination)
    osc.start(t)
    osc.stop(t + 0.12)
  })
}

function playSuspenseTick(ctx: AudioContext, startAt: number, pitch: number, peak: number) {
  const osc = ctx.createOscillator()
  const gain = ctx.createGain()
  osc.type = 'triangle'
  osc.frequency.setValueAtTime(pitch, startAt)
  osc.frequency.exponentialRampToValueAtTime(pitch * 1.3, startAt + 0.1)
  gain.gain.setValueAtTime(0.001, startAt)
  gain.gain.exponentialRampToValueAtTime(peak, startAt + 0.012)
  gain.gain.exponentialRampToValueAtTime(0.001, startAt + 0.14)
  osc.connect(gain)
  gain.connect(ctx.destination)
  osc.start(startAt)
  osc.stop(startAt + 0.16)
}

function playSuspensePulse(ctx: AudioContext, startAt: number, duration: number) {
  const osc = ctx.createOscillator()
  const gain = ctx.createGain()
  osc.type = 'sine'
  osc.frequency.setValueAtTime(55, startAt)
  osc.frequency.exponentialRampToValueAtTime(88, startAt + duration)
  gain.gain.setValueAtTime(0.001, startAt)
  gain.gain.exponentialRampToValueAtTime(0.09, startAt + 0.2)
  gain.gain.exponentialRampToValueAtTime(0.001, startAt + duration)
  osc.connect(gain)
  gain.connect(ctx.destination)
  osc.start(startAt)
  osc.stop(startAt + duration + 0.02)
}

export function useSound() {
  // Default on; only stay off if the user previously turned it off.
  const [enabled, setEnabled] = useState(() => localStorage.getItem(STORAGE_KEY) !== 'false')
  const [radioError, setRadioError] = useState<string | null>(null)
  const ctxRef = useRef<AudioContext | null>(null)
  const radioRef = useRef<HTMLAudioElement | null>(null)

  const ensureRadio = useCallback(() => {
    if (!radioRef.current) {
      const audio = new Audio()
      audio.preload = 'none'
      audio.crossOrigin = 'anonymous'
      audio.loop = false
      audio.volume = 0.55
      audio.src = JULERADIO_STREAM_URL
      audio.addEventListener('error', () => {
        setRadioError('Kunne ikke starte The Christmas Station. Prøv igjen.')
      })
      radioRef.current = audio
    }
    return radioRef.current
  }, [])

  useEffect(() => {
    localStorage.setItem(STORAGE_KEY, enabled ? 'true' : 'false')
    const audio = ensureRadio()
    if (enabled) {
      setRadioError(null)
      void audio.play().catch(() => {
        setRadioError('Nettleseren blokkerte radio. Trykk Lyd på igjen.')
        setEnabled(false)
      })
    } else {
      audio.pause()
    }
  }, [enabled, ensureRadio])

  useEffect(() => {
    return () => {
      const audio = radioRef.current
      if (audio) {
        audio.pause()
        audio.src = ''
        radioRef.current = null
      }
    }
  }, [])

  const ensureCtx = useCallback(async () => {
    if (!ctxRef.current) {
      ctxRef.current = new AudioContext()
    }
    if (ctxRef.current.state === 'suspended') {
      await ctxRef.current.resume()
    }
    return ctxRef.current
  }, [])

  /** Lower radio briefly so SFX are heard. */
  const duckRadio = useCallback((ms: number) => {
    const audio = radioRef.current
    if (!audio || audio.paused) return
    const previous = audio.volume
    audio.volume = Math.min(previous, 0.18)
    window.setTimeout(() => {
      if (radioRef.current) radioRef.current.volume = previous
    }, ms)
  }, [])

  const playDrumroll = useCallback(async () => {
    if (!enabled) return
    duckRadio(2200)
    const ctx = await ensureCtx()
    const t = ctx.currentTime + 0.02
    playSuspensePulse(ctx, t, 2.0)
    const pitches = [392, 440, 494, 523, 587, 659, 698, 784, 880, 988]
    let offset = 0.08
    pitches.forEach((pitch, i) => {
      const gap = Math.max(0.08, 0.28 - i * 0.022)
      playSuspenseTick(ctx, t + offset, pitch + rnd(-8, 8), 0.06 + i * 0.007)
      offset += gap
    })
    playSuspenseTick(ctx, t + offset + 0.04, 1046, 0.1)
  }, [duckRadio, enabled, ensureCtx])

  const playWin = useCallback(async () => {
    if (!enabled) return
    duckRadio(2500)
    const ctx = await ensureCtx()
    const t = ctx.currentTime + 0.12
    const base = rnd(92, 102)
    playSleighSparkle(ctx, t)
    playHo(ctx, t + 0.05, base, 0.42, 0.38)
    playHo(ctx, t + 0.52, base + 7, 0.42, 0.4)
    playHo(ctx, t + 1.0, base + 14, 0.65, 0.45)
    playSleighSparkle(ctx, t + 1.55)
  }, [duckRadio, enabled, ensureCtx])

  return { enabled, setEnabled, playDrumroll, playWin, radioError }
}
