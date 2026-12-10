// All movement in the app. Short, eases out, never bounces, and plays only in answer to something.
// When the person asks for less motion, only fades remain.
import { useGSAP } from '@gsap/react'
import gsap from 'gsap'
import { type RefObject, useRef } from 'react'

gsap.registerPlugin(useGSAP)
export { gsap, useGSAP }

export const reduced = () => matchMedia('(prefers-reduced-motion: reduce)').matches
const ease = 'power3.out'

type From = { x?: number; y?: number; xPercent?: number; scale?: number }
const rest = (from: From) => Object.fromEntries(Object.keys(from).map((k) => [k, k === 'scale' ? 1 : 0]))

/** Brings something that has just appeared into place, leaving no styles behind. */
export function enter(target: gsap.TweenTarget, from: From = {}, duration = 0.22) {
  const move = reduced() ? {} : from
  gsap.fromTo(target, { opacity: 0, ...move }, { opacity: 1, ...rest(move), duration, ease, overwrite: true, clearProps: 'opacity,transform' })
}

/** Plays an exit, then calls done. Faster than the way in. */
export function leave(target: gsap.TweenTarget, done: () => void, to: From = {}) {
  gsap.to(target, { opacity: 0, ...(reduced() ? {} : to), duration: 0.16, ease: 'power2.in', overwrite: true, onComplete: done })
}

/** A short side-to-side: that was refused. */
export function refuse(target: gsap.TweenTarget) {
  if (!reduced()) gsap.to(target, { keyframes: { x: [-6, 6, -4, 4, 0] }, duration: 0.3, ease: 'none', clearProps: 'transform' })
}

/** Moves the element in each time `key` changes, but not when it is first drawn. */
export function useEnterOnChange(ref: RefObject<HTMLElement | null>, key: unknown, from: { x?: number; y?: number } = { y: 8 }) {
  const first = useRef(key)
  useGSAP(() => {
    if (first.current === key) return
    first.current = undefined
    if (ref.current) enter(ref.current, from)
  }, { dependencies: [key] })
}

/**
 * Press, hover and tick feedback for every control, listening once at the document
 * so that no screen has to remember to add it.
 */
export function feedback(root: Document = document) {
  const control = (e: Event) => (e.target as Element).closest?.<HTMLElement>('button, nav a') ?? null
  let held: HTMLElement | null = null
  const release = () => {
    if (held) gsap.to(held, { scale: 1, duration: 0.18, ease, clearProps: 'transform' })
    held = null
  }
  const press = (e: Event) => {
    held = control(e)
    // small enough that the pointer cannot slip off the edge and cancel the press
    if (held && !reduced()) gsap.to(held, { scale: 0.98, duration: 0.08, ease })
  }
  root.addEventListener('pointerdown', press)
  root.addEventListener('pointerup', release)
  root.addEventListener('pointercancel', release)
  root.addEventListener('keydown', (e) => { if ((e.key === 'Enter' || e.key === ' ') && !e.repeat) press(e) })
  root.addEventListener('keyup', release)

  // the icon leans, the link stays put
  const icon = (e: PointerEvent, x: number) => {
    const link = control(e)
    if (!link?.matches('nav a') || link.contains(e.relatedTarget as Node | null) || reduced()) return
    const svg = link.querySelector('svg')
    if (svg) gsap.to(svg, { x, duration: 0.15, ease, ...(x ? {} : { clearProps: 'transform' }) })
  }
  root.addEventListener('pointerover', (e) => icon(e, 2))
  root.addEventListener('pointerout', (e) => icon(e, 0))

  root.addEventListener('change', (e) => {
    const el = e.target as HTMLInputElement
    if (reduced()) return
    if (el.type === 'checkbox') gsap.fromTo(el, { scale: 0.6 }, { scale: 1, duration: 0.2, ease, clearProps: 'transform' })
    else if (el.tagName === 'SELECT') gsap.fromTo(el, { opacity: 0.4 }, { opacity: 1, duration: 0.2, ease, clearProps: 'opacity' })
  })
}
