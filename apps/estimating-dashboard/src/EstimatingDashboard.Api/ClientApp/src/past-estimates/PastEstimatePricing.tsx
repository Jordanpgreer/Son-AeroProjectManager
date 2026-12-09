import { ChevronRight, EyeOff } from 'lucide-react'
import { useId, useState } from 'react'
import { money, type ArchiveDetail } from './archive'
import './past-estimate-pricing.css'

type QuoteDocument = ArchiveDetail['document']
type Part = QuoteDocument['parts'][number]

function PartRows({ part, currency, position, showItemPrices }: {
  part: Part
  currency: string | null
  position: number
  showItemPrices?: boolean | null
}) {
  const [expanded, setExpanded] = useState(false)
  const pricingId = useId()
  const label = part.number || part.description || 'Unnamed part'
  const hasTiers = part.tiers.length > 0
  const description = part.number ? part.description : null
  const longDescription = description && (description.length > 65 || description.includes('\n'))
  return <>
    <tr>
      <td className="pe-pricing-index">{position}</td>
      <th scope="row" className="pe-pricing-name">
        {label}{part.revision && <span title="Linked item revision at the time Arda captured this quote"> · {part.revision}</span>}
        {longDescription
          ? <><details className="pe-part-description"><summary>
              <span>{description}</span><ChevronRight size={13} aria-hidden="true" />
            </summary></details>{part.leadTime && <small>Lead time · {part.leadTime}</small>}</>
          : (description || part.leadTime) && <p>{[description, part.leadTime].filter(Boolean).join(' · ')}</p>}
        {hasTiers && <button type="button" className="pe-pricing-toggle" aria-label={`Quantity pricing for ${label}`}
          aria-expanded={expanded} aria-controls={pricingId} onClick={() => setExpanded(!expanded)}>
          <ChevronRight size={13} aria-hidden="true" />Quantity pricing ({part.tiers.length})
        </button>}
      </th>
      <td className="pe-pricing-num">{part.quantity ?? '—'}{part.unit && <small>{part.unit}</small>}</td>
      <td className="pe-pricing-num">{money(part.unitPrice, currency)}</td>
      <td className="pe-pricing-num">{money(part.total, currency)}</td>
    </tr>
    {hasTiers && <tr id={pricingId} hidden={!expanded} className="pe-pricing-tiers">
      <td colSpan={5}>
        <table aria-label={`Quantity pricing for ${label}`}>
          <caption>Quantity pricing</caption>
          <thead><tr><th scope="col">Quantity</th><th scope="col" className="pe-pricing-num">Unit price</th><th scope="col">Quote PDF</th></tr></thead>
          <tbody>{expanded && part.tiers.map((tier, index) => <tr key={index}>
            <th scope="row">{tier.quantity ?? '—'}</th>
            <td className="pe-pricing-num">{money(tier.unitPrice, currency)}</td>
            <td>{showItemPrices === false || tier.showOnPdf === false
              ? <span className="pe-pricing-hidden"><EyeOff size={13} aria-hidden="true" />Hidden on PDF</span>
              : tier.showOnPdf === true ? 'Shown on PDF' : 'Unspecified'}</td>
          </tr>)}</tbody>
        </table>
      </td>
    </tr>}
  </>
}

export default function PastEstimatePricing({ doc }: { doc: QuoteDocument }) {
  const [feesOpen, setFeesOpen] = useState(true)
  const feeBody = useId()
  const partNames = new Map(doc.parts.map(part => [part.id, part.number || part.description || part.id]))
  const subtotal = doc.totalCurrency && doc.currency?.toUpperCase() === doc.totalCurrency.toUpperCase()
    ? doc.presentation?.subtotal : null
  return <section className="pe-pricing" aria-label="Quote summary">
    <h3>Summary</h3>
    <div className="pe-pricing-scroll" role="region" aria-label="Quote line items" tabIndex={0}>
      <table className="pe-pricing-ledger" aria-label="Quote line items">
        <thead><tr>
          <th scope="col" className="pe-pricing-index" aria-label="Line number">#</th><th scope="col">Item / revision</th>
          <th scope="col" className="pe-pricing-num">Qty</th><th scope="col" className="pe-pricing-num">Unit price</th>
          <th scope="col" className="pe-pricing-num">Line total</th>
        </tr></thead>
        <tbody aria-label="Quoted parts">{doc.parts.length
          ? doc.parts.map((part, index) => <PartRows key={part.id} part={part} currency={doc.currency}
              position={index + 1} showItemPrices={doc.presentation?.showItemPrices} />)
          : <tr><td colSpan={5} className="pe-pricing-empty">No part lines recorded.</td></tr>}</tbody>
        <tbody><tr><td colSpan={5} className="pe-pricing-fee-heading">
          {doc.fees.length > 0
            ? <button type="button" className="pe-pricing-fee-toggle" aria-expanded={feesOpen} aria-controls={feeBody}
                onClick={() => setFeesOpen(!feesOpen)}><ChevronRight size={14} aria-hidden="true" />Additional fees</button>
            : <span>Additional fees <small>None recorded</small></span>}
        </td></tr></tbody>
        <tbody id={feeBody} hidden={!feesOpen} aria-label="Additional fees">
          {doc.fees.map((fee, index) => {
            const feeCode = fee.name && fee.name.length <= 6 && !/\s/.test(fee.name) ? fee.name : null
            return <tr key={fee.id}>
              <td className="pe-pricing-index">{feeCode || doc.parts.length + index + 1}</td>
              <th scope="row" className="pe-pricing-fee">
                {feeCode ? (fee.description || feeCode) : (fee.name || fee.description || 'Unnamed fee')}
                {!feeCode && fee.name && fee.description && <p>{fee.description}</p>}
                {fee.partLineId && <small>Part {partNames.get(fee.partLineId) || fee.partLineId}</small>}
              </th>
              <td className="pe-pricing-num">{fee.quantity ?? '—'}</td>
              <td className="pe-pricing-num">{money(fee.unitPrice, doc.currency)}</td>
              <td className="pe-pricing-num">{money(fee.total, doc.currency)}</td>
            </tr>
          })}
        </tbody>
      </table>
    </div>
    <dl className="pe-pricing-totals">
      {subtotal != null && <div><dt>Subtotal</dt><dd>{money(subtotal, doc.totalCurrency)}</dd></div>}
      <div><dt>Total</dt><dd>{money(doc.total, doc.totalCurrency)}</dd></div>
    </dl>
  </section>
}
