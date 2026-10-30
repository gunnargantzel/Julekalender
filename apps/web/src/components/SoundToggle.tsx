import { Volume2, VolumeX } from 'lucide-react'

export function SoundToggle({
  enabled,
  onToggle,
}: {
  enabled: boolean
  onToggle: (value: boolean) => void
}) {
  return (
    <button
      type="button"
      onClick={() => onToggle(!enabled)}
      className="inline-flex items-center gap-2 rounded-full border border-gold/40 bg-pine-light/70 px-3 py-2 text-sm text-gold-soft backdrop-blur"
      aria-pressed={enabled}
    >
      {enabled ? <Volume2 size={16} /> : <VolumeX size={16} />}
      {enabled ? 'Juleradio på' : 'Juleradio av'}
    </button>
  )
}
