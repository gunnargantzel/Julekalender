import { motion } from 'motion/react'

type Props = {
  shaking?: boolean
  opening?: boolean
  size?: 'md' | 'lg'
}

export function GiftBox({ shaking, opening, size = 'lg' }: Props) {
  const dim = size === 'lg' ? 'w-40 h-40 sm:w-52 sm:h-52' : 'w-24 h-24'

  return (
    <motion.div
      className={`relative mx-auto ${dim}`}
      animate={
        shaking
          ? { rotate: [-6, 6, -6, 6, 0], y: [0, -4, 0, -4, 0] }
          : opening
            ? { scale: [1, 1.1, 1], rotate: [0, -5, 5, 0] }
            : { y: [0, -8, 0] }
      }
      transition={
        shaking
          ? { duration: 0.45, repeat: Infinity }
          : opening
            ? { duration: 0.8 }
            : { duration: 2.4, repeat: Infinity, ease: 'easeInOut' }
      }
    >
      <div className="absolute inset-x-4 bottom-2 top-10 rounded-xl bg-berry shadow-2xl shadow-black/40" />
      <div className="absolute inset-x-2 top-6 h-10 rounded-lg bg-gold shadow-lg" />
      <div className="absolute left-1/2 top-6 bottom-2 w-5 -translate-x-1/2 bg-gold" />
      <div className="absolute left-1/2 top-1 h-8 w-16 -translate-x-1/2">
        <div className="absolute left-0 top-2 h-6 w-8 rounded-full border-4 border-gold-soft rotate-[-25deg]" />
        <div className="absolute right-0 top-2 h-6 w-8 rounded-full border-4 border-gold-soft rotate-[25deg]" />
      </div>
      {opening && (
        <motion.div
          className="absolute inset-x-2 top-2 h-10 rounded-lg bg-gold"
          initial={{ y: 0, rotate: 0 }}
          animate={{ y: -28, rotate: -18, opacity: 0.9 }}
          transition={{ duration: 0.6 }}
        />
      )}
    </motion.div>
  )
}
