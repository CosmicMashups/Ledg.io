/** The server's own sentence when it gave one. */
export function problemText(error: unknown, status?: number): string {
  const detail = (error as { detail?: unknown } | undefined)?.detail
  if (typeof detail === 'string' && detail) return detail
  if (status === 403) return 'You do not have permission to do that.'
  return 'That was not saved. Check your connection and try again.'
}
