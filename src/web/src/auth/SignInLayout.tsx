import { type ReactNode, useRef } from 'react'
import { useEnterOnChange } from '@/ui/motion'
import cover from './cover.webp'

/** The ledger cover beside the form. The name sits on the photograph's blank label. */
export function SignInLayout({ step, children }: { step: string; children: ReactNode }) {
  const form = useRef<HTMLDivElement>(null)
  useEnterOnChange(form, step, { x: 16 })
  return (
    <div className="grid min-h-dvh grid-rows-[12rem_1fr] sm:grid-rows-[17rem_1fr] lg:grid-cols-[minmax(0,44fr)_minmax(0,56fr)] lg:grid-rows-1">
      <header className="@container-[size] relative overflow-hidden bg-[#1f3d36]">
        {/* the box keeps the photograph's shape, so the label can be placed in per cent */}
        <div className="@container absolute left-1/2 top-1/2 aspect-[1122/1402] w-[100cqw] -translate-x-1/2 -translate-y-[33.5%] lg:w-[max(100cqw,min(80cqh,160cqw))] lg:-translate-y-1/2">
          <img src={cover} alt="" className="size-full" />
          <div className="absolute left-[22.4%] top-[24%] flex h-[19%] w-[58.3%] flex-col items-center justify-center gap-[1.2cqw] text-label-ink">
            <p className="font-logo text-[11cqw] font-semibold leading-none">Ledg.io</p>
            <p className="font-tagline text-[3.7cqw] italic leading-tight">Every entry, accounted for.</p>
          </div>
        </div>
      </header>
      <main className="flex items-start justify-center px-6 py-10 lg:items-center">
        <div ref={form} className="flex w-full max-w-88 flex-col gap-4">
          <img src="/icon.svg" alt="" className="size-12" />
          {children}</div>
      </main>
    </div>
  )
}
