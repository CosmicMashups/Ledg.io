import { formatAmount } from './journal'

/** An amount from the server, two decimals or more, negative in parentheses. */
export const money = (amount: number | string) => formatAmount(BigInt(Math.round(Number(amount) * 10000)))

export function saveFile(data: Blob, name: string) {
  const link = document.createElement('a')
  link.href = URL.createObjectURL(data)
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 1000)
}
