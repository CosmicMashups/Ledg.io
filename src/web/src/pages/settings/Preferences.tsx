import { useState } from 'react'
import { saveTotalsPlace, type Totals, totalsPlace } from '@/lib/preferences'

export function Preferences() {
  const [place, setPlace] = useState(totalsPlace)
  const choose = (next: Totals) => {
    setPlace(next)
    saveTotalsPlace(next)
  }
  return (
    <fieldset className="flex flex-col gap-1">
      <legend className="font-medium">Totals and buttons on a journal</legend>
      <p className="text-muted text-sm">Saved at once, for you on this computer.</p>
      {([['bottom', 'At the bottom'], ['top', 'At the top']] as const).map(([value, text]) => (
        <label key={value} className="flex min-h-6 pointer-coarse:min-h-11 items-center gap-2">
          <input type="radio" name="totals" className="size-4 accent-primary" checked={place === value} onChange={() => choose(value)} />
          {text}
        </label>
      ))}
    </fieldset>
  )
}
