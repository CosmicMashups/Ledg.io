// One person's choices on this computer.
export type Totals = 'bottom' | 'top'
export const totalsPlace = (): Totals => (localStorage.getItem('ledg.totals') === 'top' ? 'top' : 'bottom')
export const saveTotalsPlace = (place: Totals) => localStorage.setItem('ledg.totals', place)

/** Set while a screen holds work the server does not have, so that leaving it can ask first. */
export const unsaved = { journal: false }

/** Sent on the window when a draft is saved, posted or discarded, so counts are read again. */
export const journalsChanged = 'ledg:journals'
