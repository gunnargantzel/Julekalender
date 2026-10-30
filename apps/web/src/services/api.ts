import type {
  AdminDashboard,
  AdminDoor,
  AvailableResponse,
  CalendarResponse,
  DrawResponse,
  WinningDto,
} from '../types/api'

const ADMIN_PIN_SESSION_KEY = 'jul_admin_pin'

function getCsrf(): string {
  const match = document.cookie.match(/(?:^|; )jul_csrf=([^;]*)/)
  return match ? decodeURIComponent(match[1]) : ''
}

export function getStoredAdminPin(): string | null {
  return sessionStorage.getItem(ADMIN_PIN_SESSION_KEY)
}

export function storeAdminPin(pin: string) {
  sessionStorage.setItem(ADMIN_PIN_SESSION_KEY, pin)
}

export function clearAdminPin() {
  sessionStorage.removeItem(ADMIN_PIN_SESSION_KEY)
}

async function request<T>(path: string, init: RequestInit = {}, adminToken?: string): Promise<T> {
  const headers = new Headers(init.headers)
  if (!headers.has('Content-Type') && init.body) {
    headers.set('Content-Type', 'application/json')
  }
  if (init.method && init.method !== 'GET' && init.method !== 'HEAD') {
    headers.set('X-CSRF-Token', getCsrf())
  }
  if (adminToken) {
    headers.set('Authorization', `Bearer ${adminToken}`)
  }
  if (path.startsWith('/api/manage')) {
    const pin = getStoredAdminPin()
    if (pin) {
      headers.set('X-Admin-Pin', pin)
    }
    if (import.meta.env.VITE_MOCK_ADMIN === 'true') {
      headers.set('X-Mock-Admin', 'true')
    }
  }
  if (import.meta.env.VITE_MOCK_NOW) {
    headers.set('X-Mock-Now', import.meta.env.VITE_MOCK_NOW)
  }

  const res = await fetch(path, {
    ...init,
    headers,
    credentials: 'include',
  })

  if (!res.ok) {
    let message = res.statusText
    try {
      const err = await res.json()
      message = err.error ?? message
    } catch {
      /* ignore */
    }
    throw new Error(message || `HTTP ${res.status}`)
  }

  if (res.status === 204) {
    return undefined as T
  }

  const contentType = res.headers.get('content-type') ?? ''
  if (contentType.includes('text/csv')) {
    return (await res.text()) as T
  }

  return res.json() as Promise<T>
}

export const api = {
  register: () => request<{ deviceId: string }>('/api/devices/register', { method: 'POST', body: '{}' }),
  calendar: () => request<CalendarResponse>('/api/calendar'),
  available: () => request<AvailableResponse>('/api/calendar/available'),
  draw: (requestId: string) =>
    request<DrawResponse>('/api/draw', {
      method: 'POST',
      body: JSON.stringify({ requestId }),
    }),
  winnings: () => request<WinningDto[]>('/api/winnings'),
  saveSelfie: (winningId: string, imageDataUrl: string) =>
    request<WinningDto>(`/api/winnings/${winningId}/selfie`, {
      method: 'POST',
      body: JSON.stringify({ imageDataUrl }),
    }),
  resetMock: () => request<{ reset: boolean }>('/api/dev/reset', { method: 'POST', body: '{}' }),
  simulateWin: () =>
    request<DrawResponse>('/api/dev/simulate-win', { method: 'POST', body: '{}' }),
  adminDashboard: (token?: string) => request<AdminDashboard>('/api/manage/dashboard', {}, token),
  adminDoors: (token?: string) => request<AdminDoor[]>('/api/manage/doors', {}, token),
  adminUpsertPrize: (
    body: { doorId?: string; prizeName: string; prizeDescription?: string; prizeImageUrl?: string },
    token?: string,
  ) => request('/api/manage/prizes', { method: 'POST', body: JSON.stringify(body) }, token),
  adminPatchDoor: (id: string, body: Record<string, string>, token?: string) =>
    request(`/api/manage/doors/${id}`, { method: 'PATCH', body: JSON.stringify(body) }, token),
  adminClaim: (id: string, token?: string) =>
    request(`/api/manage/winners/${id}/claim`, { method: 'POST', body: '{}' }, token),
  adminSearchClaim: (code: string, token?: string) =>
    request<WinningDto>(`/api/manage/claim-search?code=${encodeURIComponent(code)}`, {}, token),
  adminExport: (token?: string) => request<string>('/api/manage/export', {}, token),
  adminFinalDistribute: (token?: string) =>
    request<{ closedDoors: number }>('/api/manage/final-distribution', { method: 'POST', body: '{}' }, token),
}
