import { useEffect, useRef, useState } from 'react'
import { money } from '@/lib/money'
import { gsap, reduced, useGSAP } from '@/ui/motion'

type Point = { label: string; revenue: number; expense: number }
const series = [['revenue', 'Revenue', 'var(--series-a)'], ['expense', 'Expenses', 'var(--series-b)']] as const
const short = new Intl.NumberFormat('en-US', { notation: 'compact', maximumFractionDigits: 1 })

/** Paired bars per period, with the same figures as a table for those who cannot see them. */
export function Chart({ points }: { points: Point[] }) {
  const box = useRef<SVGSVGElement>(null)
  const drawn = useRef<string>(undefined)
  // drawn at its real width, so the labels stay the size of the text around them
  const [width, setWidth] = useState(640)
  useEffect(() => {
    const watch = new ResizeObserver(([entry]) => entry.contentRect.width && setWidth(entry.contentRect.width))
    watch.observe(box.current!)
    return () => watch.disconnect()
  }, [])
  const narrow = width < 480
  const values = points.flatMap((p) => [p.revenue, p.expense])
  const top = Math.max(1, ...values), bottom = Math.min(0, ...values)
  const y = (v: number) => 12 + ((top - v) / (top - bottom)) * 170
  const step = (width - 60) / Math.max(points.length, 4)
  const bar = Math.min(24, (step - 10) / 2)

  // bars grow when the figures change, not when the screen is first drawn
  const key = JSON.stringify(points)
  useGSAP(() => {
    if (drawn.current && drawn.current !== key && !reduced())
      gsap.from(box.current!.querySelectorAll('rect'), { scaleY: 0, transformOrigin: 'bottom', duration: 0.3, ease: 'power3.out', clearProps: 'transform' })
    drawn.current = key
  }, { dependencies: [key] })

  return (
    <div className="px-4 pt-3 pb-2">
      <ul aria-hidden className="flex justify-end gap-4 text-sm text-muted">
        {series.map(([id, name, fill]) => <li key={id} className="flex items-center gap-1.5"><span className="size-2.5 rounded-[2px]" style={{ background: fill }} />{name}</li>)}
      </ul>
      <svg ref={box} aria-hidden viewBox={`0 0 ${width} 210`} height="210" className="w-full text-xs" fill="var(--muted)">
        {[top, (top + bottom) / 2, bottom, ...(bottom < 0 ? [0] : [])].map((v) => (
          <g key={v}>
            <line x1="52" x2={width - 4} y1={y(v)} y2={y(v)} stroke="var(--line)" />
            <text x="46" y={y(v) + 4} textAnchor="end">{short.format(v)}</text>
          </g>
        ))}
        {points.map((p, i) => {
          const x = 56 + i * step + step / 2
          return (
            <g key={p.label}>
              {series.map(([id, name, fill], n) => (
                <rect key={id} x={x + (n ? 1 : -bar - 1)} width={bar} y={y(Math.max(0, p[id]))} height={Math.abs(y(p[id]) - y(0))} rx="2" fill={fill}>
                  <title>{`${name}, ${p.label}: ${money(p[id])}`}</title>
                </rect>
              ))}
              <text x={x} y="202" textAnchor="middle">{narrow ? p.label.split(' ')[0] : p.label}</text>
            </g>
          )
        })}
      </svg>
      <table className="sr-only">
        <caption>Revenue and expenses by period</caption>
        <thead><tr><th scope="col">Period</th>{series.map(([id, name]) => <th key={id} scope="col">{name}</th>)}</tr></thead>
        <tbody>
          {points.map((p) => <tr key={p.label}><th scope="row">{p.label}</th><td>{money(p.revenue)}</td><td>{money(p.expense)}</td></tr>)}
        </tbody>
      </table>
    </div>
  )
}
