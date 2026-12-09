import {
  ADMIN_MODULES,
  ARDA_ACCESS_SECTIONS,
  ENGINEERING_SECTIONS,
  PROJECT_TRACKER_SECTIONS,
  QUALITY_SECTIONS,
} from './adminNavigationModel'

export const ADMIN_OVERVIEW_HREF = '#/admin'

export function parseAdminRoute(hash: string) {
  const [path, ...queryParts] = hash.split('?')
  const [, rawModule, rawSection] = path.replace(/^#\/?/, '').toLowerCase().split('/')
  const moduleKey = rawModule === 'hub' || rawModule === 'people' ? 'access' : rawModule
  const item = ADMIN_MODULES.find(({ key }) => key === moduleKey)
  const query = queryParts.length ? `?${queryParts.join('?')}` : ''

  if (!item) {
    return { module: 'overview' as const, item: undefined, section: 'overview', href: ADMIN_OVERVIEW_HREF, query }
  }

  if (item.key === 'access') {
    const sectionKey = rawModule === 'hub' ? 'preview' : rawModule === 'people' ? 'people' : rawSection
    const section = ARDA_ACCESS_SECTIONS.find(({ key }) => key === sectionKey)
      ?? ARDA_ACCESS_SECTIONS.find(({ key }) => key === 'groups')!
    return { module: item.key, item, section: section.key, href: section.href, query }
  }

  const sections = item.key === 'project-tracker' ? PROJECT_TRACKER_SECTIONS
    : item.key === 'engineering' ? ENGINEERING_SECTIONS
    : item.key === 'quality-assurance' ? QUALITY_SECTIONS
    : []
  const sectionKey = sections.find(({ key }) => key === rawSection)?.key
  const href = sectionKey ? `#/admin/${item.key}/${sectionKey}` : item.href
  return { module: item.key, item, section: href.split('/').at(-1)!, href, query }
}
