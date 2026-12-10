export type Theme = 'system' | 'light' | 'dark'
const dark = () => window.matchMedia('(prefers-color-scheme: dark)')

export const savedTheme = (): Theme => (localStorage.getItem('ledg.theme') as Theme | null) ?? 'system'

export function applyTheme(theme: Theme = savedTheme()) {
  document.documentElement.dataset.theme = theme === 'system' ? (dark().matches ? 'dark' : 'light') : theme
}

export function saveTheme(theme: Theme) {
  localStorage.setItem('ledg.theme', theme)
  applyTheme(theme)
}

export const followSystemTheme = () => dark().addEventListener('change', () => applyTheme())
