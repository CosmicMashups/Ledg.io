import type { Page } from '@playwright/test'

/** Controls smaller than the agreed target. Links inside a sentence are exempt (WCAG 2.5.8). */
export const smallTargets = (page: Page, min: number) => page.evaluate((min) =>
  [...document.querySelectorAll<HTMLElement>('a[href], button, input, select, textarea, [role=button]')]
    .filter((el) => {
      // a box or radio is pressed through its label
      const box = (el.matches('[type=checkbox], [type=radio]') ? el.closest('label') ?? el : el).getBoundingClientRect()
      if (!box.width || !box.height || el.closest('[inert], .sr-only, [aria-hidden=true]') || el.matches('.sr-only')) return false
      const parent = el.parentElement!
      const inSentence = el.tagName === 'A' && parent.tagName === 'P' && parent.textContent!.trim() !== el.textContent!.trim()
      return !inSentence && (box.height < min - 0.5 || box.width < min - 0.5)
    })
    .map((el) => `${el.tagName} "${(el.getAttribute('aria-label') ?? el.textContent ?? '').trim().slice(0, 30)}" ${Math.round(el.getBoundingClientRect().width)}x${Math.round(el.getBoundingClientRect().height)}`), min)
