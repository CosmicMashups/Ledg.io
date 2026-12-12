// @vitest-environment jsdom
import { act, cleanup, render, screen } from '@testing-library/react'
import { afterEach, expect, test, vi } from 'vitest'
import { SLOW_AFTER_MS, Splash } from './Splash'

afterEach(() => { cleanup(); vi.useRealTimers() })

test('says what it is doing, and offers a reload only when it is slow', () => {
  vi.useFakeTimers()
  window.matchMedia = () => ({ matches: true }) as MediaQueryList
  render(<Splash step="Checking your sign-in." />)

  expect(screen.getByRole('status').textContent).toBe('Checking your sign-in.')
  expect(screen.queryByRole('button', { name: 'Reload' })).toBeNull()

  act(() => { vi.advanceTimersByTime(SLOW_AFTER_MS) })
  expect(screen.getByRole('button', { name: 'Reload' })).toBeTruthy()
})
