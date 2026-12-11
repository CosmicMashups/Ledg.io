// @vitest-environment node
import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'

const css = readFileSync(new URL('./index.css', import.meta.url), 'utf8')
const block = (selector: string) => {
  const from = css.indexOf(`${selector} {`)
  return Object.fromEntries([...css.slice(from, css.indexOf('}', from)).matchAll(/--([\w-]+):\s*(#[0-9a-f]{6})/gi)].map((m) => [m[1], m[2]]))
}
const luminance = (hex: string) => {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((c) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4))
  return 0.2126 * r + 0.7152 * g + 0.0722 * b
}
const contrast = (a: string, b: string) => {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x)
  return (hi + 0.05) / (lo + 0.05)
}
// text needs 4.5:1; focus rings and field borders 3:1
const text = [['ink', 'page'], ['ink', 'panel'], ['muted', 'page'], ['muted', 'panel'], ['on-primary', 'primary'], ['on-primary', 'primary-hover'],
  ['on-side', 'side'], ['on-side', 'side-hover'], ['here', 'side'], ['here', 'side-hover'], ['on-side', 'side'], ['info', 'page'], ['warn', 'page'], ['error', 'page'], ['info', 'panel'], ['warn', 'panel'], ['error', 'panel'], ['label-ink', 'label'],
  ['ink', 'ground'], ['muted', 'ground'], ['info', 'ground'], ['error', 'ground'], ['ok', 'page'], ['ok', 'panel'], ['ok', 'ground']]
const marks = [['field', 'page'], ['focus', 'page'], ['focus-side', 'side'], ['series-a', 'page'], ['series-b', 'page'], ['focus', 'ground']]

describe.each([':root', '[data-theme="dark"]'])('S2-5 contrast in %s', (selector) => {
  const t = { ...block(':root'), ...block(selector) }
  it.each(text)('%s on %s reads', (a, b) => expect(contrast(t[a], t[b])).toBeGreaterThanOrEqual(4.5))
  it.each(marks)('%s on %s shows', (a, b) => expect(contrast(t[a], t[b])).toBeGreaterThanOrEqual(3))
})
