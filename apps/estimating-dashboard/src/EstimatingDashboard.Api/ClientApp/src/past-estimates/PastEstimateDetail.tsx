import { ArrowLeft, ChevronDown, Download, FileText } from 'lucide-react'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { archiveLink, revisionOptionLabel, revisionPdfUrl, type ArchiveDetail } from './archive'
import { useArchiveRequest } from './useArchiveRequest'
import PastEstimateRevisionFiles from '../PastEstimateRevisionFiles'
import PastEstimatePricing from './PastEstimatePricing'
import RevisionPreview from './RevisionPreview'
import RevisionImport from './RevisionImport'

function RecordSection({ title, children }: { title: string; children: ReactNode }) {
  return <details className="pe-record-panel" open>
    <summary><h3>{title}</h3><ChevronDown size={15} aria-hidden="true" /></summary>
    {children}
  </details>
}

function Field({ label, value }: { label: string; value: ReactNode }) {
  return <div><dt>{label}</dt><dd>{value || '—'}</dd></div>
}

function Status({ value }: { value: string }) {
  return <span className="pe-outcome" data-status={value.toLowerCase()}><i aria-hidden="true" />{value}</span>
}

const dateFormat = new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', year: 'numeric', timeZone: 'UTC' })
function recordDate(value: string | null | undefined) {
  if (!value) return '—'
  const date = new Date(value.slice(0, 10) + 'T00:00:00Z')
  return Number.isNaN(date.valueOf()) ? value : dateFormat.format(date)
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

  return <section className="quote-dashboard-page qd-dashboard pe-page pe-record">
    <header className="pe-record-heading">
      <a href={archiveLink(params, { quote: null, version: null })} className="pe-back"><ArrowLeft size={15} />Past estimates</a>
      {detail && doc && <>
        <div className="pe-record-identity">
          <h2 ref={heading} tabIndex={-1}>Quote #{doc.quoteNumber}</h2>
          {doc.outcome && <Status value={doc.outcome} />}
          <select className="pe-revision-select" aria-label="Quote revision" value={detail.versionId} onChange={event => {
            const selected = detail.versions.find(candidate => String(candidate.id) === event.target.value)
            if (selected) window.location.hash = archiveLink(params, { version: selected.isCurrent ? null : String(selected.id) })
          }}>
            {detail.versions.map(item => <option value={item.id} key={item.id}>{revisionOptionLabel(item)}</option>)}
          </select>
          {(doc.createdUtc || doc.modifiedUtc) && <p className="pe-source-dates">
            {doc.createdUtc && <span>Created {recordDate(doc.createdUtc)}</span>}
            {doc.modifiedUtc && <span>Modified {recordDate(doc.modifiedUtc)}</span>}
          </p>}
        </div>
        <div className="pe-revision-bar">
          <button className="pe-view-revision" aria-expanded={showPreview} aria-controls={showPreview ? 'past-estimate-preview' : undefined}
            onClick={() => setShowPreview(open => !open)}><FileText size={16} aria-hidden="true" />
            {showPreview ? 'Close preview' : 'View revision'}</button>
          <a className="pe-download" href={revisionPdfUrl(detail.id, detail.versionId, true)} download>
            <Download size={16} aria-hidden="true" />Download PDF</a>
        </div>
      </>}
    </header>
    {request.error ? <div className="qd-empty qd-table-card" role="alert">{request.error}<button className="qd-secondary-button" onClick={request.retry}>Retry</button></div>
      : !detail || !doc ? <div className="qd-empty qd-table-card" role="status">Loading quote details…</div>
      : <>
        {showPreview && <RevisionPreview key={`preview-${detail.versionId}`} url={revisionPdfUrl(detail.id, detail.versionId)}
          title={`Quote ${doc.quoteNumber}${revision ? ' · ' + revision : ''} PDF preview`} />}
        <div className="pe-record-columns" key={detail.versionId}>
          <div className="pe-record-stack">
            <RecordSection title="Details"><dl className="pe-record-fields">
              <Field label="Customer" value={doc.customer} />
              <Field label="Status" value={doc.outcome && <Status value={doc.outcome} />} />
              <Field label="Currency" value={doc.currency} />
              <Field label="Priority" value={doc.priority} />
              <Field label="Salesperson" value={doc.salesPerson} />
              <Field label="Customer contact" value={doc.contact} />
            </dl></RecordSection>
            <PastEstimatePricing doc={doc} />
            {doc.customerNotes && <RecordSection title="Note to customer"><p className="pe-notes">{doc.customerNotes}</p></RecordSection>}
          </div>
          <div className="pe-record-stack">
            <RecordSection title="Deliverables timeline"><dl className="pe-record-fields">
              <Field label="Quoted" value={recordDate(doc.quotedDate)} />
              <Field label="Closed" value={recordDate(doc.closedDate)} />
              <Field label="Expiration" value={recordDate(doc.expirationDate)} />
            </dl></RecordSection>
            <RecordSection title="RFQ & estimating"><dl className="pe-record-fields pe-record-list">
              <Field label="RFQ reference" value={doc.rfqReference} />
              <Field label="Estimator" value={doc.estimator} />
              <Field label="RFQ received" value={recordDate(doc.receivedDate)} />
              <Field label="Assigned to estimating" value={recordDate(doc.assignedDate)} />
              <Field label="Estimating completed" value={recordDate(doc.completedDate)} />
              <Field label="RFQ due" value={recordDate(doc.dueDate)} />
            </dl></RecordSection>
            <PastEstimateRevisionFiles quoteId={detail.id} />
          </div>
        </div>
        {canUpload && <RevisionImport sourceId={detail.id} onImported={request.refresh} />}
      </>}
  </section>
}
