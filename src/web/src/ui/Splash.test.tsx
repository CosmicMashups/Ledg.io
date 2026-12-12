// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, expect, test, vi } from 'vitest'
import { SLOW_AFTER_MS, Splash } from './Splash'

afterEach(() => { cleanup(); vi.useRealTimers() })

test('says what it is doing, and offers a reload only when it is slow', () => {
  vi.useFakeTimers()
  window.matchMedia = () => ({ matches: true }) as MediaQueryList
  render(<Splash stage={1} />)

  expect(screen.getByRole('status').textContent).toBe('Finding your sign-in.')
  expect(screen.getByRole('button', { name: 'Open Ledg.io: done' })).toBeTruthy()

  fireEvent.click(screen.getByRole('button', { name: 'Check security: waiting' }))
  expect(screen.getByText('Step 4 of 4, Check security: waiting')).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Reload' })).toBeNull()

  act(() => { vi.advanceTimersByTime(SLOW_AFTER_MS) })
  expect(screen.getByRole('button', { name: 'Reload' })).toBeTruthy()
})
