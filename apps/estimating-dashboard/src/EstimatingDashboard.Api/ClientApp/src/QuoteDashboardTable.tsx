import { AlertTriangle, ArrowUpRight, ChevronLeft, ChevronRight, CircleCheck, CircleDashed, CircleDot,
  ClockAlert, Eye, Link2, LoaderCircle, PauseCircle, Plus, Send } from 'lucide-react'
import { quoteStatusUrl } from './estimatingNavigation'
import { dashboardLastPage, type DashboardQuote, type QuoteDashboardResponse } from './quoteDashboardApi'
import { currency, formatOptionalDate } from './quoteDashboardFormatting'
import type { QuoteRecord } from './quoteStore'

const statusIcons = {
  'Untouched': CircleDashed, 'In progress': CircleDot, 'RFQ Sent': Send,
  'Ready for Review': Eye, 'On Hold': PauseCircle, 'Complete': CircleCheck,
}

export default function QuoteDashboardTable({ data, loading, unavailable, localQuotes, canGenerate, storageError, onGenerate, onPage }: {
  data: QuoteDashboardResponse | null; loading: boolean; unavailable: boolean
  localQuotes: QuoteRecord[]; canGenerate: boolean; storageError: boolean
  onGenerate: (quote: DashboardQuote) => void; onPage: (page: number) => void
}) {
  const pages = data ? dashboardLastPage(data.total, data.pageSize) : 1
  const hasOpenQuotes = data?.records.some(quote => !quote.isCompleted)
  const hasCompletedQuotes = data?.records.some(quote => quote.isCompleted)
  const rows = data?.records.map(quote => ({
    quote,
    linkedQuotes: localQuotes.filter(local => local.sourceQuote?.quoteHistoryId === quote.id),
  })) ?? []
  const showEstimates = rows.some(({ quote, linkedQuotes }) =>
    linkedQuotes.length > 0 || (canGenerate && quote.canGenerateEstimate))
  const summaryHeading = !hasOpenQuotes ? 'Value'
    : hasCompletedQuotes ? 'Vendor RFQs Outstanding / Value' : 'Vendor RFQs Outstanding'
  return <section className="qd-table-card" id="quote-dashboard-results" aria-label="Quotes" aria-busy={loading}>
    {loading && !data ? <div className="qd-empty" role="status"><LoaderCircle className="is-spinning" size={23} />Loading quotes…</div>
      : !data && unavailable ? <div className="qd-empty" role="status">Quote results are unavailable.</div>
        : !data || data.records.length === 0 ? <div className="qd-empty" role="status"><strong>No quotes in this view</strong><span>Try a different search or quote filter.</span></div>
        : <table className="qd-queue">
          <thead><tr>
            <th scope="col" className="qd-id">Quote</th>
            <th scope="col">Customer</th>
            <th scope="col" className="qd-part">Part number</th>
            <th scope="col" className="qd-owner">Estimator</th>
            <th scope="col" className="qd-stage">Arda status</th>
            <th scope="col" className="qd-deadline">RFQ due</th>
            <th scope="col" className={hasOpenQuotes ? 'qd-outstanding' : 'qd-amount'}>{summaryHeading}</th>
            {showEstimates && <th scope="col" className="qd-estimate">Estimate</th>}
          </tr></thead>
          <tbody>{rows.map(({ quote, linkedQuotes }) => {
            const href = quote.canOpenQuoteStatus ? quoteStatusUrl(quote.quoteNumber) : null
            const status = quote.ardaStatus ?? 'Untouched'
            const StatusIcon = statusIcons[status] ?? CircleDashed
            return <tr key={quote.id} className={href ? 'qd-openable' : undefined} onClick={href ? event => {
              if (event.target instanceof Element && event.target.closest('a, button')) return
              if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || window.getSelection()?.type === 'Range') return
              window.location.hash = href
            } : undefined}>
              <th scope="row">
                <span className="qd-number">
                  {href ? <a href={href} aria-label={`Open Quote Status for quote ${quote.quoteNumber}`}>
                    #{quote.quoteNumber}<ArrowUpRight size={14} aria-hidden="true" />
                  </a> : `#${quote.quoteNumber}`}
                  {quote.hasFulcrumWarnings && <span title="Production review needed"><AlertTriangle size={14} aria-label="Production review needed" /></span>}
                </span>
              </th>
              <td className="qd-client">{quote.customer || '—'}</td>
              <td title={quote.partNumbers.length ? quote.partNumbers.join(', ') : 'Part numbers are not available in the current snapshot'}>
                {quote.partNumbers.length ? quote.partNumbers.join(', ') : '—'}
              </td>
              <td>{quote.estimatingRep?.trim() || 'Unassigned'}</td>
              <td><span className="qd-state" data-status={status}><StatusIcon size={14} aria-hidden="true" />{status}</span></td>
              <td>
                <span className={quote.isOverdue ? 'qd-late' : undefined}>
                  {formatOptionalDate(quote.rfqDueDate?.slice(0, 10) ?? null)}
                  {quote.isOverdue && <small><ClockAlert size={13} aria-hidden="true" />Overdue</small>}
                </span>
              </td>
              {quote.isCompleted ? <td className="qd-amount">{currency(quote.totalValue)}</td>
                : <td><VendorRfqCounts counts={quote.vendorRfqsOutstanding} /></td>}
              {showEstimates && <td className="qd-estimate">
                {linkedQuotes.length > 0
                  ? <div className="qd-estimate-links">{linkedQuotes.map((local, index) => {
                    const part = (local.draft ?? local.revisions.at(-1))?.estimate.metadata.partNumber
                    return <a key={local.id} href={`#/calculator?quote=${encodeURIComponent(local.id)}`} aria-label={`Open estimate ${part || index + 1} for quote ${quote.quoteNumber}`}><Link2 size={13} />{part || `Estimate ${index + 1}`}</a>
                  })}</div>
                  : canGenerate && quote.canGenerateEstimate && <button className="qd-estimate-action" type="button"
                    disabled={storageError} onClick={() => onGenerate(quote)} aria-label={`Create estimate for quote ${quote.quoteNumber}`}><Plus size={13} />Create estimate</button>}
              </td>}
            </tr>
          })}</tbody>
        </table>}
    {data && (data.total > data.pageSize || data.page > 1) && <nav className="qd-pagination" aria-label="Quote result pages">
      <span>Page {data.page} of {pages.toLocaleString()}</span>
      <button type="button" disabled={loading || data.page <= 1} onClick={() => onPage(data.page - 1)}><ChevronLeft size={15} />Previous</button>
      <button type="button" disabled={loading || data.page >= pages} onClick={() => onPage(data.page + 1)}>Next<ChevronRight size={15} /></button>
    </nav>}
  </section>
}

function VendorRfqCounts({ counts }: { counts: DashboardQuote['vendorRfqsOutstanding'] }) {
  if (!counts) return <span className="qd-rfq-empty">RFQ data unavailable</span>
  const { toSend, awaitingReply } = counts
  if (toSend === 0 && awaitingReply === 0) return <span className="qd-rfq-empty">None outstanding</span>
  return <span className="qd-requests">
    {toSend > 0 && <span className="qd-send"><strong>{toSend.toLocaleString()}</strong> to send</span>}
    {awaitingReply > 0 && <span className="qd-wait"><strong>{awaitingReply.toLocaleString()}</strong> awaiting reply</span>}
  </span>
}
