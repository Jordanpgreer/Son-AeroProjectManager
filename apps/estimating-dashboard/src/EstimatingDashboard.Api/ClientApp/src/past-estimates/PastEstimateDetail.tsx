import { ArrowLeft, Download, FileText } from 'lucide-react'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { archiveLink, dateLabel, money, revisionOptionLabel, revisionPdfUrl, type ArchiveDetail } from './archive'
import { useArchiveRequest } from './useArchiveRequest'
import PastEstimateRevisionFiles from '../PastEstimateRevisionFiles'
import RevisionPreview from './RevisionPreview'
import RevisionImport from './RevisionImport'

function Fields({ entries }: { entries: [string, ReactNode][] }) {
  return <dl className="pe-fields">{entries.map(([label, value]) =>
    <div key={label}><dt>{label}</dt><dd>{value || '—'}</dd></div>)}</dl>
}

export default function PastEstimateDetail({ params, quote, canUpload }: { params: URLSearchParams; quote: string; canUpload: boolean }) {
  const version = params.get('version')
  const url = '/api/past-estimates/' + encodeURIComponent(quote) + (version ? '?versionId=' + encodeURIComponent(version) : '')
  const request = useArchiveRequest<ArchiveDetail>(url)
  const detail = request.data
  const doc = detail?.document
  const heading = useRef<HTMLHeadingElement>(null)
  const [showPreview, setShowPreview] = useState(false)
  const revision = doc?.revision || detail?.sourceRevision
  useEffect(() => { if (detail) heading.current?.focus({ preventScroll: true }) }, [detail])
  return <section className="quote-dashboard-page qd-dashboard pe-page">
    <a href={archiveLink(params, { quote: null, version: null })} className="pe-back"><ArrowLeft size={16} />Back to past estimates</a>
    {request.error ? <div className="qd-empty qd-table-card" role="alert">{request.error}<button className="qd-secondary-button" onClick={request.retry}>Retry</button></div>
      : !detail || !doc ? <div className="qd-empty qd-table-card" role="status">Loading quote details…</div>
      : <>
        <section className="qd-table-card pe-card">
          <div className="pe-header">
            <div><h2 ref={heading} tabIndex={-1}>Quote #{doc.quoteNumber}{revision && <small> · {revision}</small>}</h2><p>{doc.customer}</p></div>
            <label className="pe-version"><span>Quote revision</span><select value={detail.versionId} onChange={event => {
              const selected = detail.versions.find(candidate => String(candidate.id) === event.target.value)
              if (selected) window.location.hash = archiveLink(params, { version: selected.isCurrent ? null : String(selected.id) })
            }}>
              {detail.versions.map(item => <option value={item.id} key={item.id}>{revisionOptionLabel(item)}</option>)}
            </select></label>
          </div>
          <Fields entries={[
            ['Outcome', doc.outcome], ['Quote total', money(doc.total, doc.totalCurrency)], ['RFQ / reference', doc.rfqReference],
            ['Salesperson', doc.salesPerson], ['Customer contact', doc.contact], ['Assigned estimator', doc.estimator],
          ]} />
          <div className="pe-document-actions">
            <button className="qd-secondary-button" aria-expanded={showPreview} aria-controls={showPreview ? 'past-estimate-preview' : undefined}
              onClick={() => setShowPreview(open => !open)}><FileText size={15} aria-hidden="true" />
              {showPreview ? 'Close preview' : 'View revision'}</button>
            <a className="pe-download" href={revisionPdfUrl(detail.id, detail.versionId, true)} download>
              <Download size={15} aria-hidden="true" />Download PDF</a>
          </div>
        </section>
        {showPreview && <RevisionPreview key={detail.versionId} url={revisionPdfUrl(detail.id, detail.versionId)}
          title={`Quote ${doc.quoteNumber}${revision ? ' · ' + revision : ''} PDF preview`} />}
        <section className="qd-table-card pe-card"><h3>Quote dates</h3>
          <Fields entries={[
            ['RFQ received', dateLabel(doc.receivedDate)], ['Assigned to estimating', dateLabel(doc.assignedDate)],
            ['Estimating completed', dateLabel(doc.completedDate)], ['RFQ due', dateLabel(doc.dueDate)],
            ['Quoted', dateLabel(doc.quotedDate)], ['Closed', dateLabel(doc.closedDate)], ['Expiration', dateLabel(doc.expirationDate)],
          ]} />
        </section>
        <section className="qd-table-card"><h3 className="pe-table-title">Quoted parts</h3>
          {!doc.parts.length ? <p className="pe-empty">No part lines recorded.</p> : <div className="qd-table-scroll">
            <table className="qd-table pe-lines" aria-label="Quoted parts"><thead><tr>
              {['Part / revision', 'Description', 'Lead time', 'Quantity', 'Unit price', 'Line total', 'Quantity pricing'].map(label => <th scope="col" key={label}>{label}</th>)}
            </tr></thead><tbody>{doc.parts.map(part => <tr key={part.id}>
              <th scope="row">{part.number || '—'}{part.revision && <small className="pe-secondary" title="Linked item revision at the time Arda captured this quote">Linked rev {part.revision}</small>}</th>
              <td className="pe-description">{part.description || '—'}</td><td>{part.leadTime || '—'}</td>
              <td>{part.quantity ?? '—'}{part.unit && <small className="pe-secondary">{part.unit}</small>}</td><td>{money(part.unitPrice, doc.currency)}</td>
              <td>{money(part.total, doc.currency)}</td><td>{part.tiers.length ? <ul className="pe-tiers" aria-label="Quantity and unit price">{part.tiers.map((tier, index) =>
                <li key={index}>{tier.quantity ?? '—'} @ {money(tier.unitPrice, doc.currency)}
                  {tier.showOnPdf === false && <small className="pe-secondary">Hidden on quote PDF</small>}
                </li>)}</ul> : '—'}</td>
            </tr>)}</tbody></table>
          </div>}
        </section>
        <section className="qd-table-card"><h3 className="pe-table-title">Additional fees</h3>
          {!doc.fees.length ? <p className="pe-empty">No fee lines recorded.</p> : <div className="qd-table-scroll">
            <table className="qd-table pe-lines" aria-label="Additional fees"><thead><tr>
              {['Fee', 'Description', 'Applies to', 'Quantity', 'Unit price', 'Line total'].map(label => <th scope="col" key={label}>{label}</th>)}
            </tr></thead><tbody>{doc.fees.map(fee => <tr key={fee.id}>
              <th scope="row">{fee.name || '—'}</th><td className="pe-description">{fee.description || '—'}</td>
              <td>{fee.partLineId ? doc.parts.find(part => part.id === fee.partLineId)?.number || fee.partLineId : 'Quote'}</td>
              <td>{fee.quantity ?? '—'}</td><td>{money(fee.unitPrice, doc.currency)}</td><td>{money(fee.total, doc.currency)}</td>
            </tr>)}</tbody></table></div>}
        </section>
        <section className="qd-table-card pe-card"><h3>Note to customer</h3>
          <p className="pe-notes">{doc.customerNotes || 'No customer note recorded.'}</p>
        </section>
        <PastEstimateRevisionFiles quoteId={detail.id} />
        {canUpload && <RevisionImport sourceId={detail.id} onImported={request.refresh} />}
      </>}
  </section>
}
