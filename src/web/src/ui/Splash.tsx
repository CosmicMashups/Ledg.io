import { type PointerEvent, useEffect, useRef, useState } from 'react'
import { Button } from './controls'
import { enter, gsap, reduced, useGSAP } from './motion'

export const SLOW_AFTER_MS = 8000

/** What happens before the first screen, in order. */
const STEPS = [
  { name: 'Open Ledg.io', now: 'Opening Ledg.io.' },
  { name: 'Find your sign-in', now: 'Finding your sign-in.' },
  { name: 'Load your account', now: 'Loading your account.' },
  { name: 'Check security', now: 'Checking security.' },
]

/**
 * The whole-page loading screen: the mark ruling its double underline, over one bar for each step.
 * A bar can be pointed at, focused or pressed to read which step it is and where it stands.
 * index.html draws the same thing as plain HTML, so nothing moves or jumps when this takes over.
 */
export function Splash({ stage }: { stage: number }) {
  const [picked, setPicked] = useState<number | null>(null)
  const steps = useRef<HTMLOListElement>(null)
  const [slow, setSlow] = useState(false)
  const mark = useRef<HTMLButtonElement>(null)
  const more = useRef<HTMLDivElement>(null)
  const ruling = useRef<gsap.core.Timeline>(null)

  useEffect(() => {
    const timer = setTimeout(() => setSlow(true), SLOW_AFTER_MS)
    return () => clearTimeout(timer)
  }, [])

  useGSAP(() => {
    if (reduced()) return
    // begins on the finished mark, which is what is already on screen
    ruling.current = gsap.timeline({ repeat: -1, delay: 0.5 })
      .to('[data-dot]', { opacity: 0, duration: 0.2 })
      .to('[data-rule]', { scaleX: 0, transformOrigin: 'right center', duration: 0.25, ease: 'power2.in', stagger: 0.06 }, '<')
      .fromTo('[data-rule]', { scaleX: 0 }, { scaleX: 1, transformOrigin: 'left center', duration: 0.55, ease: 'power2.inOut', stagger: 0.18, immediateRender: false })
      .fromTo('[data-dot]', { opacity: 0, y: -48 }, { opacity: 1, y: 0, duration: 0.35, ease: 'power3.out', immediateRender: false })
      .to({}, { duration: 0.7 })
  }, { scope: mark })

  // the step in hand sweeps across its bar, since nothing measures how far it has got
  useGSAP(() => {
    const bar = steps.current!.querySelectorAll('[data-fill]')[stage]!
    if (reduced()) gsap.set(bar, { scaleX: 0.5, transformOrigin: 'left center' })
    else gsap.fromTo(bar, { scaleX: 0.35, xPercent: -35 }, { xPercent: 100, transformOrigin: 'left center', duration: 1.1, ease: 'power1.inOut', repeat: -1 })
  }, { scope: steps, dependencies: [stage], revertOnUpdate: true })

  // a finished step fills the rest of its bar
  useGSAP(() => {
    if (stage && !reduced()) gsap.from(steps.current!.querySelectorAll('[data-fill]')[stage - 1]!, { scaleX: 0, transformOrigin: 'left center', duration: 0.3, ease: 'power3.out' })
  }, { scope: steps, dependencies: [stage] })

  const state = (i: number) => (i < stage ? 'done' : i === stage ? 'in progress' : 'waiting')

  useGSAP(() => { if (slow) enter(more.current, { y: 8 }) }, { dependencies: [slow] })

  // the mark turns a little toward the pointer, and a press rules it again
  const tilt = (x: number, y: number) => {
    if (!reduced()) gsap.to(mark.current, { rotationY: x * 24, rotationX: -y * 24, transformPerspective: 400, duration: 0.3, ease: 'power3.out', overwrite: 'auto' })
  }
  const follow = (e: PointerEvent<HTMLElement>) => {
    const box = e.currentTarget.getBoundingClientRect()
    tilt((e.clientX - box.left) / box.width - 0.5, (e.clientY - box.top) / box.height - 0.5)
  }

  return (
    <main className="flex min-h-dvh flex-col items-center justify-center gap-5 px-6 text-center">
      <button ref={mark} type="button" aria-label="Replay the animation" onPointerMove={follow} onPointerLeave={() => tilt(0, 0)}
        onClick={() => ruling.current?.restart()} className="size-24 cursor-pointer rounded-[18px]">
        <svg viewBox="205 205 614 614" aria-hidden className="size-full">
          <rect x="205" y="205" width="614" height="614" rx="111" fill="#1f3d36" />
          <path fill="#ffffff" d="M338 317H512L481 364V561H596L639 527H644V632H340L372 586V366Z" />
          <path data-rule fill="#ffffff" d="M337 662H723V683H337Z" />
          <path data-rule fill="#ffffff" d="M337 703H723V724H337Z" />
          <circle data-dot cx="702.5" cy="600" r="32.5" fill="#b08a3e" />
        </svg>
      </button>
      <p className="font-logo text-3xl font-semibold leading-none">Ledg.io</p>
      <div className="flex w-full max-w-72 flex-col items-center gap-1">
        <ol ref={steps} aria-label="Loading steps" className="flex w-full gap-1.5">
          {STEPS.map(({ name }, i) => (
            <li key={name} className="flex-1">
              <button type="button" aria-label={`${name}: ${state(i)}`} aria-current={i === stage ? 'step' : undefined}
                onPointerEnter={() => setPicked(i)} onPointerLeave={() => setPicked(null)} onFocus={() => setPicked(i)} onBlur={() => setPicked(null)} onClick={() => setPicked(i)}
                className="group flex min-h-11 w-full cursor-pointer items-center rounded-[4px]">
                <span className="block h-1.5 w-full overflow-hidden rounded-full bg-line transition-[height] group-hover:h-2.5 group-focus-visible:h-2.5">
                  {/* a key, so a bar that stops sweeping is drawn afresh */}
                  <span data-fill key={state(i)} className={`block size-full rounded-full bg-brass ${i > stage ? 'invisible' : ''}`} />
                </span>
              </button>
            </li>
          ))}
        </ol>
        <p role="status" className="sr-only">{STEPS[stage]!.now}</p>
        <p aria-hidden className="text-muted">
          {picked === null ? STEPS[stage]!.now : `Step ${picked + 1} of ${STEPS.length}, ${STEPS[picked]!.name}: ${state(picked)}`}
        </p>
      </div>
      {/* the room is kept, so the mark does not jump when this arrives */}
      <div className="min-h-28">
        {slow && (
          <div ref={more} className="flex flex-col items-center gap-3">
            <p role="alert">This is taking longer than usual. Check your connection.</p>
            <Button variant="quiet" onPress={() => location.reload()}>Reload</Button>
          </div>
        )}
      </div>
    </main>
  )
}
