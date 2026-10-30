export function Snow({ count = 40 }: { count?: number }) {
  const flakes = Array.from({ length: count }, (_, i) => {
    const left = (i * 17) % 100
    const delay = (i % 10) * 0.7
    const duration = 8 + (i % 7)
    const size = 8 + (i % 10)
    return { left, delay, duration, size, id: i }
  })

  return (
    <div className="pointer-events-none fixed inset-0 overflow-hidden" aria-hidden>
      {flakes.map((f) => (
        <span
          key={f.id}
          className="snowflake"
          style={{
            left: `${f.left}%`,
            fontSize: `${f.size}px`,
            animationDuration: `${f.duration}s`,
            animationDelay: `${f.delay}s`,
          }}
        >
          ❄
        </span>
      ))}
    </div>
  )
}
