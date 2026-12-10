import { Bookmark, Check, ClipboardCheck, FilePenLine, Send, Tag, X } from 'lucide-react'
import { money } from './archive'
import './past-estimate-status-cards.css'

export interface PastEstimateStatus {
  outcome: string
  count: number
  totals: { currency: string | null; total: number }[]
}

interface Props {
  statuses: PastEstimateStatus[]
  selected: string
  onSelect: (outcome: string) => void
  loading: boolean
  error?: string
}

const standardStatuses = new Map([
  ['Draft', FilePenLine],
  ['Needs Approval', Bookmark],
  ['Approved', ClipboardCheck],
  ['Sent', Send],
  ['Won', Check],
  ['Lost', X],
])

export default function PastEstimateStatusCards({ statuses, selected, onSelect, loading, error }: Props) {
  const summaries = new Map(statuses.map(status => [status.outcome, status]))
  const outcomes = new Set([...standardStatuses.keys(), ...summaries.keys()])
  if (selected) outcomes.add(selected)

  return (
    <div className="pe-status-overview" role="group" aria-label="Filter quotes by status" aria-busy={loading}>
      <div className="pe-status-cards">
        {Array.from(outcomes, outcome => {
          const summary = summaries.get(outcome)
          const count = loading || error ? null : summary?.count ?? 0
          const Icon = standardStatuses.get(outcome) ?? Tag
          const active = selected === outcome
          return (
            <button
              key={outcome}
              type="button"
              className="pe-status-card"
              data-outcome={outcome}
              aria-pressed={active}
              title={active ? 'Clear status filter' : `Show ${outcome} quotes`}
              onClick={() => onSelect(active ? '' : outcome)}
            >
              <span className="pe-status-card-icon"><Icon size={20} strokeWidth={2.4} aria-hidden="true" /></span>
              <span className="pe-status-card-label">{outcome}</span>
              <span className="pe-status-card-metrics">
                <span className="pe-status-card-count" aria-label={count == null ? 'Count unavailable' : `${count} quotes`}>
                  {count == null ? '—' : count.toLocaleString()}
                </span>
                {count !== null && summary && summary.totals.length > 0 && (
                  <span className="pe-status-card-totals">
                    {summary.totals.map(({ currency, total }) => (
                      <span key={currency ?? ''}>{money(total, currency)}{currency == null && ' (currency unknown)'}</span>
                    ))}
                  </span>
                )}
              </span>
            </button>
          )
        })}
      </div>
      {error && <p className="pe-status-card-error" role="status">Status counts and totals are unavailable.</p>}
    </div>
  )
}
