/** Where to go after signing in: a page of this app, or home. Never another site. */
export function returnPath(next: string | null): string {
  if (!next || !/^\/(?![/\\])[^\u0000-\u001f\\]*$/.test(next) || /^\/sign-in([?#/]|$)/.test(next)) return '/'
  return next
}
