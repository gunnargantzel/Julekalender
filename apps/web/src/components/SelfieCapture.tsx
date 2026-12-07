import { Camera, RefreshCw, Check } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'

type Props = {
  onCaptured: (dataUrl: string) => Promise<void>
  busy?: boolean
}

export function SelfieCapture({ onCaptured, busy }: Props) {
  const videoRef = useRef<HTMLVideoElement>(null)
  const streamRef = useRef<MediaStream | null>(null)
  const [preview, setPreview] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [starting, setStarting] = useState(true)

  const attachStream = async (stream: MediaStream) => {
    streamRef.current = stream
    const video = videoRef.current
    if (!video) return
    video.srcObject = stream
    await video.play()
  }

  const startCamera = async () => {
    setStarting(true)
    setError(null)
    try {
      streamRef.current?.getTracks().forEach((t) => t.stop())
      streamRef.current = null
      const stream = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: 'user', width: { ideal: 720 }, height: { ideal: 720 } },
        audio: false,
      })
      await attachStream(stream)
    } catch {
      setError('Kunne ikke åpne kamera. Gi tillatelse til kamera og prøv igjen.')
    } finally {
      setStarting(false)
    }
  }

  useEffect(() => {
    let cancelled = false
    void (async () => {
      await startCamera()
      if (cancelled) {
        streamRef.current?.getTracks().forEach((t) => t.stop())
        streamRef.current = null
      }
    })()
    return () => {
      cancelled = true
      streamRef.current?.getTracks().forEach((t) => t.stop())
      streamRef.current = null
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- mount/unmount only
  }, [])

  const snap = () => {
    const video = videoRef.current
    if (!video || !video.videoWidth) return
    const size = Math.min(video.videoWidth, video.videoHeight)
    const sx = (video.videoWidth - size) / 2
    const sy = (video.videoHeight - size) / 2
    const canvas = document.createElement('canvas')
    canvas.width = 480
    canvas.height = 480
    const ctx = canvas.getContext('2d')
    if (!ctx) return
    // Mirror selfie horizontally to match preview.
    ctx.translate(480, 0)
    ctx.scale(-1, 1)
    ctx.drawImage(video, sx, sy, size, size, 0, 0, 480, 480)
    setPreview(canvas.toDataURL('image/jpeg', 0.72))
  }

  const retake = async () => {
    setPreview(null)
    // Video stays mounted; re-bind stream if the track died or play() stopped.
    if (streamRef.current?.active && videoRef.current) {
      try {
        await attachStream(streamRef.current)
        return
      } catch {
        // Fall through to a full restart.
      }
    }
    await startCamera()
  }

  const confirm = async () => {
    if (!preview) return
    try {
      await onCaptured(preview)
      streamRef.current?.getTracks().forEach((t) => t.stop())
      streamRef.current = null
    } catch {
      // Keep preview + camera so the user can retry or retake after a save failure.
    }
  }

  return (
    <div className="space-y-3 text-center">
      <p className="text-sm font-medium text-gold-soft">Ta en selfie for å låse gevinsten</p>
      {error && <p className="text-sm text-red-300">{error}</p>}
      {starting && !error && <p className="text-sm text-snow/70">Starter kamera…</p>}

      <div className="relative mx-auto aspect-square w-full max-w-xs overflow-hidden rounded-2xl border border-gold/30 bg-black">
        {/* Keep <video> mounted so "Ta på nytt" does not lose the MediaStream binding. */}
        <video
          ref={videoRef}
          playsInline
          muted
          className={`h-full w-full scale-x-[-1] object-cover ${preview ? 'invisible absolute inset-0' : ''}`}
        />
        {preview && (
          <img src={preview} alt="Selfie" className="h-full w-full object-cover" />
        )}
      </div>

      <div className="flex flex-wrap justify-center gap-2">
        {!preview ? (
          <button
            type="button"
            onClick={snap}
            disabled={!!error || starting || busy}
            className="inline-flex items-center gap-2 rounded-xl bg-gold px-4 py-2 font-semibold text-pine disabled:opacity-40"
          >
            <Camera size={18} /> Ta bilde
          </button>
        ) : (
          <>
            <button
              type="button"
              onClick={() => void retake()}
              disabled={busy}
              className="inline-flex items-center gap-2 rounded-xl border border-gold/40 px-4 py-2 text-gold-soft"
            >
              <RefreshCw size={16} /> Ta på nytt
            </button>
            <button
              type="button"
              onClick={() => void confirm()}
              disabled={busy}
              className="inline-flex items-center gap-2 rounded-xl bg-gold px-4 py-2 font-semibold text-pine disabled:opacity-40"
            >
              <Check size={18} /> {busy ? 'Lagrer…' : 'Bruk denne'}
            </button>
          </>
        )}
      </div>
    </div>
  )
}
