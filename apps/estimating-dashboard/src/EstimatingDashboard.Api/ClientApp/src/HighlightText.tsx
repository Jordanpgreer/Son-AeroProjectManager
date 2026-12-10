import type { ReactNode } from 'react'

export default function HighlightText({ value, query }: { value: string | number; query: string }) {
  const text = String(value)
  const term = query.trim()
  if (!term) return <>{text}</>

  const literal = term.replace(/[.*+?^{}$()|[\]\\]/g, '\\$&')
  const pieces: ReactNode[] = []
  let cursor = 0
  for (const match of text.matchAll(new RegExp(literal, 'giu'))) {
    pieces.push(text.slice(cursor, match.index), <mark key={match.index}>{match[0]}</mark>)
    cursor = match.index + match[0].length
  }
  return <>{pieces}{text.slice(cursor)}</>
}
