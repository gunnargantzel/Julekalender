export type DrawResult = 'WIN' | 'LOSE' | 'NONE' | 'CLOSED'

export interface PrizeDto {
  name: string
  imageUrl?: string | null
  description?: string | null
}

export interface DrawResponse {
  result: DrawResult
  message: string
  door?: string | null
  attemptsRemainingForDoor?: number | null
  prize?: PrizeDto | null
  claimCode?: string | null
  winningId?: string | null
  requiresSelfie?: boolean
}

export interface DoorPublic {
  id: string
  label: string
  day: number
  slot: string
  status: 'locked' | 'available' | 'won' | 'closed' | string
  date: string
  availableFrom: string
  prizeName?: string | null
  prizeImageUrl?: string | null
}

export interface CalendarResponse {
  year: number
  timeZone: string
  localDate: string
  drawOpen: boolean
  lastDrawClosesAt: string
  doors: DoorPublic[]
}

export interface AvailableResponse {
  availableDoors: number
  attemptsRemaining: number
  drawOpen: boolean
  localDate: string
  message: string
}

export interface WinningDto {
  id: string
  door: string
  prizeName: string
  prizeImageUrl?: string | null
  claimCode: string
  status: string
  wonAt: string
  claimedAt?: string | null
  selfieDataUrl?: string | null
  hasSelfie?: boolean
}

export interface AdminDashboard {
  totalPrizes: number
  awardedPrizes: number
  availablePrizes: number
  totalDraws: number
  uniqueDevices: number
  unclaimedWins: number
  unwonPrizes: number
  winners: WinningDto[]
}

export interface AdminDoor {
  id: string
  label: string
  date: string
  slot: string
  status: string
  prizeName: string
  prizeDescription: string
  prizeImageUrl?: string | null
  drawCount: number
  maxDraws: number
  availableFrom: string
  wonAt?: string | null
  hasWinner: boolean
  drawsForDoor: number
}
