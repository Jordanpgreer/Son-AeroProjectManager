import {
  CalendarDays,
  CircleAlert,
  Factory,
  FolderTree,
  GraduationCap,
  UploadCloud,
  Waypoints,
  Calculator,
  ClipboardCheck,
  ListChecks,
  Database,
  Eye,
  GanttChart,
  KeyRound,
  MessageCircleQuestion,
  Settings2,
  ShieldCheck,
  TableProperties,
  Users,
} from 'lucide-react'
import { resolveModuleApplicationUrl } from './moduleUrls'
import type { AdminModuleKey, ArdaAccessSection, ProjectTrackerAdminSection, EngineeringAdminSection, QualityAdminSection } from './types'

export const ADMIN_MODULES: {
  key: AdminModuleKey
  label: string
  description: string
  icon: typeof Settings2
  href: string
  openUrl?: string
}[] = [
  {
    key: 'access',
    label: 'People & access',
    description: 'People, permission groups, and access preview',
    icon: Users,
    href: '#/admin/access',
  },
  {
    key: 'raid-log',
    label: 'RAID Log',
    description: 'Prioritized work, ownership, notes, and completion history',
    icon: ListChecks,
    href: '#/admin/raid-log/board',
  },
  {
    key: 'errors',
    label: 'Error Tracker',
    description: 'Recorded system failures, impact, and diagnostic references',
    icon: CircleAlert,
    href: '#/admin/errors/overview',
  },
  {
    key: 'project-tracker',
    label: 'Project Tracker',
    description: 'Scheduling references, recovery, and imports',
    icon: GanttChart,
    href: '#/admin/project-tracker/calendar',
    openUrl: resolveModuleApplicationUrl(window.location, 5135),
  },
  {
    key: 'engineering',
    label: 'Engineering',
    description: 'Engineering module administration',
    icon: Database,
    href: '#/admin/engineering/file-storage',
    openUrl: resolveModuleApplicationUrl(window.location, 5150),
  },
  {
    key: 'estimating',
    label: 'Estimating',
    description: 'Estimating module administration',
    icon: Calculator,
    href: '#/admin/estimating/overview',
    openUrl: resolveModuleApplicationUrl(window.location, 5160),
  },
  {
    key: 'integrations',
    label: 'API Keys',
    description: 'Protected credentials for connected systems',
    icon: KeyRound,
    href: '#/admin/integrations/api-keys',
  },
  {
    key: 'api-customizer',
    label: 'API Customizer',
    description: 'Fulcrum data catalogue and custom Excel reports',
    icon: TableProperties,
    href: '#/admin/api-customizer/overview',
  },
  {
    key: 'quality-assurance',
    label: 'Quality Assurance',
    description: 'Shipping imports, actions, teams, and queue routing',
    icon: ClipboardCheck,
    href: '#/admin/quality-assurance/assignment-rules',
    openUrl: resolveModuleApplicationUrl(window.location, 5170),
  },
  {
    key: 'benny',
    label: 'Benny',
    description: 'Assistant and idle activity across every module',
    icon: MessageCircleQuestion,
    href: '#/admin/benny/settings',
  },
]

export const ARDA_ACCESS_SECTIONS: {
  key: ArdaAccessSection
  label: string
  icon: typeof Settings2
  href: string
}[] = [
  { key: 'people', label: 'People', icon: Users, href: '#/admin/access/people' },
  { key: 'groups', label: 'Permission groups', icon: ShieldCheck, href: '#/admin/access' },
  { key: 'preview', label: 'Access preview', icon: Eye, href: '#/admin/access/preview' },
]

export const PROJECT_TRACKER_SECTIONS: {
  key: ProjectTrackerAdminSection
  label: string
  icon: typeof Settings2
}[] = [
  { key: 'walkthrough', label: 'Onboarding', icon: GraduationCap },
  { key: 'calendar', label: 'Work Calendar', icon: CalendarDays },
  { key: 'work-centers', label: 'Work Centers', icon: Factory },
  { key: 'holidays', label: 'Holidays', icon: CalendarDays },
  { key: 'imports', label: 'Imports', icon: UploadCloud },
]

export const ENGINEERING_SECTIONS: {
  key: EngineeringAdminSection
  label: string
  icon: typeof Settings2
}[] = [
  { key: 'file-storage', label: 'File Storage', icon: FolderTree },
]

export const QUALITY_SECTIONS: {
  key: QualityAdminSection
  label: string
  icon: typeof Settings2
}[] = [
  { key: 'assignment-rules', label: 'Workflow', icon: Waypoints },
  { key: 'teams', label: 'Teams', icon: Users },
  { key: 'shipping-import', label: 'Shipping Excel Import', icon: UploadCloud },
]

export interface AdminNavigationLink {
  label: string
  href: string
  icon: typeof Settings2
}

interface AdminNavigationBlock {
  label?: string
  links: AdminNavigationLink[]
}

export interface AdminNavigationGroup {
  key: 'access' | 'applications' | 'operations' | 'system'
  title: string
  blocks: AdminNavigationBlock[]
}

interface AdminNavigationPermissions {
  isArdaAdmin: boolean
  canSeeBenny: boolean
  canManageGroups: boolean
  canManageUsers: boolean
  canPreviewAccess: boolean
  canOpenTrackerSection: (section: ProjectTrackerAdminSection) => boolean
  canViewEngineeringSettings: boolean
  canManageEstimating: boolean
  canViewQualitySettings: boolean
  canManageQualityTeams: boolean
  canImportQualityShipments: boolean
}

function moduleLink(key: AdminModuleKey) {
  return ADMIN_MODULES.find((module) => module.key === key)!
}

export function buildAdminNavigation(access: AdminNavigationPermissions) {
  const accessLinks = ARDA_ACCESS_SECTIONS.filter(({ key }) => {
    if (key === 'people') return access.canManageUsers
    if (key === 'groups') return access.canManageGroups
    return access.canPreviewAccess
  })
  const trackerLinks = PROJECT_TRACKER_SECTIONS.filter(({ key }) => access.canOpenTrackerSection(key))
    .map((item) => ({ ...item, href: `#/admin/project-tracker/${item.key}` }))
  const engineeringLinks = access.canViewEngineeringSettings
    ? ENGINEERING_SECTIONS.map((item) => ({ ...item, href: `#/admin/engineering/${item.key}` }))
    : []
  const qualityLinks = QUALITY_SECTIONS.filter(({ key }) => {
    if (key === 'shipping-import') return access.canImportQualityShipments
    return access.canViewQualitySettings && (key !== 'teams' || access.canManageQualityTeams)
  }).map((item) => ({ ...item, href: `#/admin/quality-assurance/${item.key}` }))

  const applicationBlocks = [
    { module: moduleLink('project-tracker'), label: 'Project Tracker', links: trackerLinks },
    { module: moduleLink('engineering'), label: 'Engineering', links: engineeringLinks },
    { module: moduleLink('estimating'), links: access.canManageEstimating ? [moduleLink('estimating')] : [] },
    { module: moduleLink('quality-assurance'), label: 'Quality Assurance', links: qualityLinks },
  ].filter(({ links }) => links.length > 0)
  const operationLinks = access.isArdaAdmin ? [moduleLink('raid-log')] : []
  const systemLinks = [
    ...(access.isArdaAdmin ? [moduleLink('errors'), moduleLink('integrations'), moduleLink('api-customizer')] : []),
    ...(access.canSeeBenny ? [moduleLink('benny')] : []),
  ]
  const groups: AdminNavigationGroup[] = [
    { key: 'access', title: 'People & access', blocks: [{ links: accessLinks }] },
    { key: 'applications', title: 'Application settings', blocks: applicationBlocks },
    { key: 'operations', title: 'Operations', blocks: [{ links: operationLinks }] },
    { key: 'system', title: 'System & integrations', blocks: [{ links: systemLinks }] },
  ]

  return {
    groups: groups.filter(({ blocks }) => blocks.some(({ links }) => links.length > 0)),
    applicationLinks: applicationBlocks.map(({ module, links }) => ({
      label: module.label,
      href: (links.find(({ href }) => href === module.href) ?? links[0]).href,
    })),
    operationLinks,
    systemLinks,
  }
}
