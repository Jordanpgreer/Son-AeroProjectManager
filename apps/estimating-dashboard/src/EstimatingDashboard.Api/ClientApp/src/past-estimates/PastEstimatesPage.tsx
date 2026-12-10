import { useCallback, useEffect, useState } from 'react'
import { ChevronLeft, ChevronRight, ListFilter, Search, X } from 'lucide-react'
import { archiveLink, money, type ArchiveFilters, type ArchiveList } from './archive'
import PastEstimateStatusCards, { type PastEstimateStatus } from './PastEstimateStatusCards'
import { useArchiveRequest } from './useArchiveRequest'
import PastEstimateDetail from './PastEstimateDetail'
import RevisionImport from './RevisionImport'
import ArchiveProgressIndicator from '../ArchiveProgressIndicator'
import './past-estimates.css'

const filters = [
  ['customer', 'Customer', 'customers'],
  ['estimator', 'Estimator', 'estimators'],
  ['salesPerson', 'Salesperson', 'salesPeople'],
] as const

export default function PastEstimatesPage({ canUpload, accountKey }: { canUpload: boolean; accountKey: string }) {
  const [hash, setHash] = useState(window.location.hash)
  const [captureRevision, setCaptureRevision] = useState(0)
  const captured = useCallback(() => setCaptureRevision(value => value + 1), [])
  useEffect(() => {
    const update = () => setHash(window.location.hash)
    window.addEventListener('hashchange', update)
    return () => window.removeEventListener('hashchange', update)
  }, [])
  const params = new URLSearchParams(hash.split('?')[1] ?? '')
  const quote = params.get('quote')
  function changeFilters(changes: Record<string, string | null>) {
    const next = archiveLink(params, { page: null, ...changes })
    window.history.replaceState(null, '', next)
    setHash(next)
  }
  if (quote) return <PastEstimateDetail key={quote} params={params} quote={quote} canUpload={canUpload} />
  return <>
    <ArchiveResults params={params} change={changeFilters} captureRevision={captureRevision} />
    <ArchiveProgressIndicator endpoint="/api/past-estimates/progress" accountKey={accountKey} onCaptureChange={captured} hideUnavailable />
    {canUpload && <RevisionImport onImported={captured} />}
  </>
}

function ArchiveResults({ params, change, captureRevision }: { params: URLSearchParams; change: (values: Record<string, string | null>) => void; captureRevision: number }) {
  const activeFilterCount = ['customer', 'estimator', 'salesPerson', 'dueFrom', 'dueTo'].filter(key => params.get(key)).length
  const [filtersOpen, setFiltersOpen] = useState(activeFilterCount > 0)
  const options = useArchiveRequest<ArchiveFilters>(filtersOpen ? '/api/past-estimates/filters' : null, 0, captureRevision)
  const [from, to] = ['dueFrom', 'dueTo'].map(key => params.get(key) ?? '')
  const badRange = Boolean(from && to && from > to)
  const query = new URLSearchParams(params)
  query.set('pageSize', '25')
  const list = useArchiveRequest<ArchiveList>(badRange ? null : '/api/past-estimates?' + query.toString(), 200, captureRevision)
  const summaryQuery = new URLSearchParams(params)
  for (const key of ['page', 'pageSize', 'outcome']) summaryQuery.delete(key)
  const summary = useArchiveRequest<{ statuses: PastEstimateStatus[] }>(badRange ? null : '/api/past-estimates/summary?' + summaryQuery.toString(), 200, captureRevision)
  const outcome = params.get('outcome') ?? ''
  const search = params.get('search') ?? ''
  const data = list.data
  const lastPage = data ? Math.max(1, Math.ceil(data.totalCount / data.pageSize)) : 1
  const filtered = Boolean(search || outcome || activeFilterCount)

  return <section className="quote-dashboard-page qd-dashboard pe-page pe-archive-list" aria-label="Past estimate search">
    {!badRange && <PastEstimateStatusCards statuses={summary.data?.statuses ?? []}
      selected={outcome} onSelect={value => change({ outcome: value })}
      loading={!summary.data && !summary.error} error={summary.error ?? ''} />}
    {summary.error && <button className="pe-summary-retry" onClick={summary.retry}>Retry status totals</button>}
    <div className="pe-search-tools"><div className="qd-search">
      <input type="search" aria-label="Search past estimates" value={search} maxLength={200}
        placeholder="Search quote number, part number, customer, or RFQ reference"
        onChange={event => change({ search: event.target.value })} />
      {search ? <button type="button" aria-label="Clear search" onClick={() => change({ search: null })}><X size={16} /></button>
        : <Search size={16} aria-hidden="true" />}
    </div>
      <button type="button" className="pe-filter-toggle" aria-expanded={filtersOpen} aria-controls="past-estimate-filters"
        onClick={() => setFiltersOpen(open => !open)}><ListFilter size={16} aria-hidden="true" />Filters{activeFilterCount > 0 && ` (${activeFilterCount})`}</button>
      {filtered && <a className="pe-text-link" href="#/past-estimates">Clear filters</a>}
    </div>
    <div className="pe-filters" id="past-estimate-filters" hidden={!filtersOpen}>
      {filters.map(([key, label, values]) => {
        const current = params.get(key) ?? ''
        const names = options.data?.[values] ?? []
        return <label key={key}><span>{label}</span><select value={current} onChange={event => change({ [key]: event.target.value })}>
          <option value="">All</option>
          {current && !names.includes(current) && <option>{current}</option>}
          {names.map(name => <option key={name}>{name}</option>)}
        </select></label>
      })}
      <label><span>RFQ due from</span><input type="date" value={from} max={to || undefined} onChange={event => change({ dueFrom: event.target.value })} /></label>
      <label><span>RFQ due through</span><input type="date" value={to} min={from || undefined} onChange={event => change({ dueTo: event.target.value })} /></label>
    </div>
    {options.error && <p className="qd-error" role="alert">Filter choices are unavailable. <button onClick={options.retry}>Retry</button></p>}
    <div className="qd-table-card">
      {badRange ? <p className="qd-empty" role="status">The end date must be on or after the start date.</p>
        : list.error ? <div className="qd-empty" role="alert">{list.error}<button className="qd-secondary-button" onClick={list.retry}>Retry</button></div>
        : !data ? <div className="qd-empty" role="status">Loading past estimates…</div>
        : !data.items.length ? <div className="qd-empty" role="status"><strong>No past estimates found</strong>{params.size ? <a href="#/past-estimates">Show all estimates</a> : 'Archived quotes will appear here after the Fulcrum sync.'}</div>
        : <div className="qd-table-scroll"><table className="qd-table pe-list-table" aria-label="Past estimates">
          <thead><tr>{['Quote number', 'Customer', 'Customer contact', 'Salesperson', 'Part number', 'Total', 'Status'].map(field => <th scope="col" className={field === 'Total' ? 'qd-value' : undefined} key={field}>{field}</th>)}</tr></thead>
          <tbody>{data.items.map(row => {
            const href = archiveLink(params, { quote: row.id })
            return <tr key={row.id} className="qd-openable" onClick={event => {
              if (event.target instanceof Element && event.target.closest('a')) return
              if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || window.getSelection()?.type === 'Range') return
              window.location.hash = href
            }}>
              <th scope="row"><span className="qd-quote-number"><a href={href} aria-label={`Open quote ${row.quoteNumber}`}>#{row.quoteNumber}</a></span>
                {row.priority && <span className="pe-cell-note">{row.priority}</span>}</th>
              <td className="qd-customer">{row.customer || '—'}</td>
              <td className="pe-contact">{row.contact || row.contactEmail || '—'}
                {row.contact && row.contactEmail && <span className="pe-cell-note">{row.contactEmail}</span>}</td>
              <td>{row.salesPerson ? <span className="pe-seller"><span className="pe-initials" aria-hidden="true">{sellerInitials(row.salesPerson)}</span>{row.salesPerson}</span> : '—'}</td>
              <td className="qd-parts">{row.partNumbers.join(', ') || '—'}</td>
              <td className="qd-value">{money(row.totalValue, row.currency)}</td>
              <td><span className="pe-status-chip" data-outcome={row.outcome}><i aria-hidden="true" />{row.outcome || 'Unspecified'}</span></td>
            </tr>
          })}</tbody>
        </table></div>}
      {data && <div className="pe-list-footer">
        <span role="status">{data.totalCount.toLocaleString()} {data.totalCount === 1 ? 'quote' : 'quotes'}{outcome && ` · ${outcome}`}</span>
        {(lastPage > 1 || data.page > 1) && <nav className="qd-pagination" aria-label="Past estimate pages">
        <span>Page {data.page} of {lastPage.toLocaleString()}</span>
        <button disabled={data.page <= 1} onClick={() => change({ page: String(data.page - 1) })}><ChevronLeft size={16} />Previous</button>
        <button disabled={data.page >= lastPage} onClick={() => change({ page: String(data.page + 1) })}>Next<ChevronRight size={16} /></button>
        </nav>}
      </div>}
    </div>
  </section>
}

function sellerInitials(name: string) {
  const words = name.trim().split(/\s+/)
  return (words[0].charAt(0) + (words.length > 1 ? words[words.length - 1].charAt(0) : '')).toLocaleUpperCase()
}
