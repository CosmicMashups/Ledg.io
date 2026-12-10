const shown = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' })

/** An accounting date (yyyy-mm-dd) as "10 Dec 2026". */
export const showDate = (iso: string) => shown.format(new Date(`${iso}T00:00:00Z`))

/** Today where the person is, as yyyy-mm-dd. */
export const today = () => new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date())
