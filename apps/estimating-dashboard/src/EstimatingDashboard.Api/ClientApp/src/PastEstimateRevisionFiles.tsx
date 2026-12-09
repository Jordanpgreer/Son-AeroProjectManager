import { useArchiveRequest } from './past-estimates/useArchiveRequest'

interface RevisionFiles {
  documents: { id: number; revisionLabel: string }[]
  sourceUrl: string | null
}

export default function PastEstimateRevisionFiles({ quoteId }: { quoteId: string }) {
  const base = '/api/past-estimates/' + encodeURIComponent(quoteId) + '/revision-files'
  const { data, error, retry } = useArchiveRequest<RevisionFiles>(base)
  if (error) return <p role="alert">Previously attached documents could not be loaded. <button onClick={retry}>Retry</button></p>
  if (!data?.documents.length && !data?.sourceUrl) return null
  return <section className="qd-table-card pe-card pe-originals">
    {data.documents.length > 0 && <>
      <h3>Previously attached originals</h3>
      <ul>{data.documents.map(file => <li key={file.id}>
        <a href={base + '/' + file.id} target="_blank" rel="noreferrer">{file.revisionLabel} · Original PDF</a>
      </li>)}</ul>
    </>}
    {data.sourceUrl && <a href={data.sourceUrl} target="_blank" rel="noreferrer">Open original quote in Fulcrum</a>}
  </section>
}
