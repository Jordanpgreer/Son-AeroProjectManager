import { useEffect, useMemo, useRef, useState } from 'react'
import { ExternalLink, LockKeyhole } from 'lucide-react'
import AccessPanel from './AccessPanel'
import BennySettingsPanel from './BennySettingsPanel'
import AccessPreviewPanel from './AccessPreviewPanel'
import AdminNavigation from './AdminNavigation'
import AdminOverview from './AdminOverview'
import { ADMIN_OVERVIEW_HREF, parseAdminRoute } from './adminRoute'
import { canOpenAdminConsole } from '../navigation'
import { buildAdminNavigation, ARDA_ACCESS_SECTIONS, PROJECT_TRACKER_SECTIONS, ENGINEERING_SECTIONS, QUALITY_SECTIONS } from './adminNavigationModel'
import EngineeringStoragePanel from './EngineeringStoragePanel'
import ErrorTrackerPanel from './ErrorTrackerPanel'
import EstimatorSettingsPanel from './EstimatorSettingsPanel'
import PastEstimatesBackupPanel from './PastEstimatesBackupPanel'
import EstimatingImportAccessPanel from './EstimatingImportAccessPanel'
import IntegrationCredentialsPanel from './IntegrationCredentialsPanel'
import ApiCustomizerPanel from './ApiCustomizerPanel'
import QualityAssignmentRulesPanel from './QualityAssignmentRulesPanel'
import QualityTeamsPanel from './QualityTeamsPanel'
import QualityShippingImportPanel from './QualityShippingImportPanel'
import { hasQualityImportPermissions } from './qualityShippingImport'
import RaidLogPanel from './RaidLogPanel'
import WalkthroughSettingsPanel from './WalkthroughSettingsPanel'
import { TrackerApiError, trackerApi } from './api'
import { ImportsPanel } from './ProjectTrackerDataPanels'
import {
  HolidaysPanel,
  WorkCalendarPanel,
  WorkCentersPanel,
} from './ProjectTrackerSettingsPanels'
import type {
  ArdaAccessSection,
  ProjectTrackerAdminSection,
  ProjectTrackerUser,
  AdminAccessPreviewTarget,
} from './types'
import './admin.css'
import './admin-responsive.css'
import './access-management.css'
import './admin-workspace.css'
import './quality-teams.css'

const PERMISSIONS = {
  manageUsers: 'access.manageUsers',
  manageGroups: 'access.manageGroups',
  calendar: 'settings.workCalendar.manage',
  workCenters: 'settings.workCenters.manage',
  workCenterImports: 'settings.workCenters.import',
  holidays: 'settings.holidays.manage',
  imports: 'import.manage',
} as const

function NoAccess({ detail }: { detail: string }) {
  return (
    <section className="admin-surface admin-placeholder" role="alert">
      <span className="admin-placeholder-icon"><LockKeyhole size={25} /></span>
      <h2>No access to this section</h2>
      <p>{detail}</p>
    </section>
  )
}

function AccessPreviewOverview({
  onPreviewAccess,
}: {
  onPreviewAccess: (target: AdminAccessPreviewTarget) => void
}) {
  return (
    <section className="admin-surface admin-hub-overview" aria-label="Hub access preview">
      <AccessPreviewPanel onPreview={onPreviewAccess} />
    </section>
  )
}

export default function AdminConsole({
  locationHash,
  currentAccountName,
  currentPortalRole,
  onPreviewAccess,
  onPreviewWalkthrough,
}: {
  locationHash: string
  currentAccountName: string | null
  currentPortalRole: string | null
  onPreviewAccess: (target: AdminAccessPreviewTarget) => void
  onPreviewWalkthrough: (target: AdminAccessPreviewTarget) => Promise<void>
}) {
  const route = parseAdminRoute(locationHash)
  const activeModule = route.item
  const panelHeadingRef = useRef<HTMLHeadingElement>(null)
  const panelRef = useRef<HTMLElement>(null)
  const [trackerUser, setTrackerUser] = useState<ProjectTrackerUser | null>(null)
  const [permissionsLoading, setPermissionsLoading] = useState(true)
  const [permissionsError, setPermissionsError] = useState<string | null>(null)
  const [permissionRevision, setPermissionRevision] = useState(0)
  const refreshPermissions = () => setPermissionRevision((revision) => revision + 1)

  useEffect(() => {
    const controller = new AbortController()
    void trackerApi<ProjectTrackerUser>('/api/me', { signal: controller.signal })
      .then((user) => {
        if (controller.signal.aborted) return
        setTrackerUser(user)
        setPermissionsError(null)
      })
      .catch((cause) => {
        if (controller.signal.aborted) return
        if (cause instanceof TrackerApiError && (cause.status === 401 || cause.status === 403)) setTrackerUser(null)
        setPermissionsError('Could not verify your administration permissions. Try again.')
      })
      .finally(() => {
        if (!controller.signal.aborted) setPermissionsLoading(false)
      })
    return () => controller.abort()
  }, [currentAccountName, permissionRevision])

  const granted = useMemo(
    () => new Set(trackerUser?.permissions ?? []),
    [trackerUser],
  )
  const canManageUsers = granted.has(PERMISSIONS.manageUsers)
  const canManageGroups = granted.has(PERMISSIONS.manageGroups)
  const isArdaAdmin = canOpenAdminConsole(currentPortalRole)
  const canPreviewAccess = isArdaAdmin
  const canViewEngineeringSettings = granted.has('engineering.settings.view')
  const canViewQualitySettings = granted.has('quality-assurance.settings.view')
  const canManageQualityRules = granted.has('quality-assurance.rules.manage')
  const canManageQualityTeams = granted.has('quality-assurance.teams.manage')
  const canImportQualityShipments = hasQualityImportPermissions(granted)
  const canManageEstimatingSettings = granted.has('estimating.settings.admin')
  const canManageEstimatingImportAccess = canManageGroups
  const canManageWorkCenters = granted.has(PERMISSIONS.workCenters)
  const canImportWorkCenters = granted.has(PERMISSIONS.workCenterImports)
  const isAdministrator = trackerUser?.groups.some(
    (group) => group.toLowerCase() === 'administrators',
  ) ?? false
  // Mirrors the API's ManageWalkthrough policy (Administrators group +
  // access.manageGroups). Module admins satisfy neither, so Benny's tab is
  // hidden from them and the panel refuses to render if they guess the URL.
  const canAdministerBenny = isAdministrator && canManageGroups
  const canOpenSection = (section: ProjectTrackerAdminSection) => {
    if (section === 'walkthrough') return isAdministrator && canManageGroups
    if (section === 'calendar') return granted.has(PERMISSIONS.calendar)
    if (section === 'work-centers') return canManageWorkCenters || canImportWorkCenters
    if (section === 'holidays') return granted.has(PERMISSIONS.holidays)
    return isAdministrator && granted.has(PERMISSIONS.imports)
  }
  const selectedTrackerSection = route.section as ProjectTrackerAdminSection
  const selectedAccessSection = route.section as ArdaAccessSection
  const selectedSectionAllowed = canOpenSection(selectedTrackerSection)
  const firstAllowedTrackerSection = permissionsLoading || permissionsError
    ? undefined
    : PROJECT_TRACKER_SECTIONS.find((section) => canOpenSection(section.key))?.key
  const selectedAccessSectionAllowed = selectedAccessSection === 'preview'
    ? canPreviewAccess
    : !permissionsLoading && !permissionsError && (selectedAccessSection === 'groups' ? canManageGroups : canManageUsers)
  const hadAccessSectionPermission = selectedAccessSection === 'groups' ? canManageGroups : canManageUsers
  const firstAllowedAccessSection: ArdaAccessSection | undefined = permissionsLoading || permissionsError
    ? undefined
    : canManageGroups
      ? 'groups'
      : canManageUsers
        ? 'people'
        : canPreviewAccess
          ? 'preview'
          : undefined
  const activeSection = (route.module === 'access' ? ARDA_ACCESS_SECTIONS
    : route.module === 'project-tracker' ? PROJECT_TRACKER_SECTIONS
    : route.module === 'engineering' ? ENGINEERING_SECTIONS
    : route.module === 'quality-assurance' ? QUALITY_SECTIONS : []).find((section) => section.key === route.section)
  const pageTitle = activeSection?.label ?? activeModule?.label ?? 'Admin overview'
  const permissionsReady = !permissionsLoading && !permissionsError
  const navigation = buildAdminNavigation({
    isArdaAdmin,
    canSeeBenny: permissionsReady && canAdministerBenny,
    canManageGroups: permissionsReady && canManageGroups,
    canManageUsers: permissionsReady && canManageUsers,
    canPreviewAccess,
    canOpenTrackerSection: (section) => permissionsReady && canOpenSection(section),
    canViewEngineeringSettings: permissionsReady && canViewEngineeringSettings,
    canManageEstimating: permissionsReady && (canManageEstimatingSettings || canManageEstimatingImportAccess),
    canViewQualitySettings: permissionsReady && canViewQualitySettings,
    canManageQualityTeams: permissionsReady && canManageQualityTeams,
    canImportQualityShipments: permissionsReady && canImportQualityShipments,
  })

  useEffect(() => {
    const canonicalHash = route.href + route.query
    if (window.location.hash !== canonicalHash) {
      window.history.replaceState(null, '', canonicalHash)
    }
  }, [route.href, route.query])

  useEffect(() => {
    document.title = pageTitle + ' · Arda'
    if (panelRef.current) panelRef.current.scrollTop = 0
    panelHeadingRef.current?.focus()
  }, [pageTitle, route.href])

  useEffect(() => {
    if (route.module !== 'project-tracker'
      || permissionsLoading
      || permissionsError
      || selectedSectionAllowed
      || !firstAllowedTrackerSection) return

    window.location.replace(`#/admin/project-tracker/${firstAllowedTrackerSection}`)
  }, [
    firstAllowedTrackerSection,
    permissionsError,
    permissionsLoading,
    route.module,
    selectedSectionAllowed,
  ])

  useEffect(() => {
    if (route.module !== 'access'
      || permissionsLoading
      || permissionsError
      || selectedAccessSectionAllowed
      || !firstAllowedAccessSection) return

    window.location.replace(firstAllowedAccessSection === 'preview'
      ? '#/admin/access/preview'
      : firstAllowedAccessSection === 'people'
        ? '#/admin/access/people'
        : '#/admin/access')
  }, [
    firstAllowedAccessSection,
    permissionsError,
    permissionsLoading,
    route.module,
    selectedAccessSectionAllowed,
  ])

  return (
    <main className="portal-main admin-main" id="main-content">
      <AdminNavigation currentHref={route.href} groups={navigation.groups} />
      <section ref={panelRef} className="admin-module-panel" aria-labelledby="admin-workspace-title">
        <header className="admin-workspace-head">
          <div>
            {activeModule && (
              <nav className="admin-breadcrumb" aria-label="Breadcrumb">
                <a href={ADMIN_OVERVIEW_HREF}>Admin overview</a>
                {activeModule.label !== pageTitle && (
                  <><span aria-hidden="true">/</span><span>{activeModule.label}</span></>
                )}
              </nav>
            )}
            <h1 id="admin-workspace-title" ref={panelHeadingRef} tabIndex={-1}>{pageTitle}</h1>
            {activeModule && activeModule.key !== 'access' && (
              <p className="admin-workspace-description">{activeModule.description}</p>
            )}
          </div>
          {activeModule?.openUrl && (
            <a className="ghost-button" href={activeModule.openUrl} target="_top">
              Open {activeModule.label} <ExternalLink size={15} aria-hidden="true" />
            </a>
          )}
        </header>
        <div id="admin-section-panel" className="admin-workspace-content">
          {route.module === 'overview' && (
            <>
              {permissionsError && (
                <div className="admin-permission-error" role="alert">
                  <span>{permissionsError}</span>
                  <button type="button" className="ghost-button" onClick={refreshPermissions}>Retry</button>
                </div>
              )}
              <AdminOverview
                canManageUsers={permissionsReady && canManageUsers}
                canManageGroups={permissionsReady && canManageGroups}
                canPreviewAccess={canPreviewAccess}
                applicationLinks={navigation.applicationLinks}
                operationLinks={navigation.operationLinks}
                systemLinks={navigation.systemLinks}
                permissionsLoading={permissionsLoading}
              />
            </>
          )}
          {route.module === 'access' && selectedAccessSection !== 'preview' && permissionsLoading && <div className="admin-loading" role="status">Checking Access permissions...</div>}
          {route.module === 'access' && selectedAccessSection !== 'preview' && !permissionsLoading && permissionsError && (
            <div className="admin-permission-error" role="alert">
              <span>{permissionsError}{hadAccessSectionPermission && ' Your unsaved edits are kept. Editing and saving are paused until permissions are verified.'}</span>
              <button type="button" className="ghost-button" onClick={refreshPermissions}>Retry</button>
            </div>
          )}
          {route.module === 'access' && selectedAccessSection !== 'preview' && !permissionsLoading && !permissionsError && !selectedAccessSectionAllowed && <NoAccess detail={`Your groups do not grant permission to manage ${selectedAccessSection === 'people' ? 'people' : 'permission groups'}.`} />}
          {route.module === 'access' && selectedAccessSection !== 'preview' && !permissionsLoading && hadAccessSectionPermission && (
            <AccessPanel
              key={selectedAccessSection}
              currentAccountName={trackerUser?.accountName ?? currentAccountName}
              canManageUsers={canManageUsers}
              canManageGroups={canManageGroups}
              verificationBlocked={Boolean(permissionsError)}
              view={selectedAccessSection === 'people' ? 'people' : 'groups'}
              onAccessChanged={refreshPermissions}
            />
          )}
          {route.module === 'access' && selectedAccessSection === 'preview' && !canPreviewAccess && <NoAccess detail="Access preview requires the Arda Administrator role." />}
          {route.module === 'access' && selectedAccessSection === 'preview' && canPreviewAccess && <AccessPreviewOverview onPreviewAccess={onPreviewAccess} />}
          {route.module === 'project-tracker' && permissionsLoading && <div className="admin-loading" role="status">Checking Project Tracker permissions...</div>}
          {route.module === 'project-tracker' && !permissionsLoading && permissionsError && <NoAccess detail={permissionsError} />}
          {route.module === 'project-tracker' && !permissionsLoading && !permissionsError && !selectedSectionAllowed && <NoAccess detail="Your Project Tracker groups do not grant the permission required for this administration section." />}
          {route.module === 'project-tracker' && !permissionsLoading && !permissionsError && selectedSectionAllowed && (
            <>
              {route.section === 'walkthrough' && <WalkthroughSettingsPanel onPreviewWalkthrough={onPreviewWalkthrough} />}
              {route.section === 'calendar' && <WorkCalendarPanel />}
              {route.section === 'work-centers' && (
                <WorkCentersPanel
                  canManage={canManageWorkCenters}
                  canImport={canImportWorkCenters}
                />
              )}
              {route.section === 'holidays' && <HolidaysPanel />}
              {route.section === 'imports' && <ImportsPanel />}
            </>
          )}
          {route.module === 'engineering' && permissionsLoading && <div className="admin-loading" role="status">Checking Engineering permissions...</div>}
          {route.module === 'engineering' && !permissionsLoading && permissionsError && <NoAccess detail={permissionsError} />}
          {route.module === 'engineering' && !permissionsLoading && !permissionsError && !canViewEngineeringSettings && <NoAccess detail="Your groups do not grant permission to view Engineering settings." />}
          {route.module === 'engineering' && !permissionsLoading && !permissionsError && canViewEngineeringSettings && <EngineeringStoragePanel/>}
          {route.module === 'quality-assurance' && permissionsLoading && <div className="admin-loading" role="status">Checking Quality Assurance permissions...</div>}
          {route.module === 'quality-assurance' && !permissionsLoading && permissionsError && <NoAccess detail={permissionsError} />}
          {route.module === 'quality-assurance' && route.section !== 'shipping-import' && !permissionsLoading && !permissionsError && !canViewQualitySettings && <NoAccess detail="Your groups do not grant permission to view Quality settings." />}
          {route.module === 'quality-assurance' && route.section === 'shipping-import' && permissionsReady && !canImportQualityShipments && <NoAccess detail="Shipping Excel Import requires the View Quality Shipments and Import Quality Shipments permissions." />}
          {route.module === 'quality-assurance' && route.section === 'shipping-import' && permissionsReady && canImportQualityShipments && <QualityShippingImportPanel />}
          {route.module === 'quality-assurance' && !permissionsLoading && !permissionsError && canViewQualitySettings && route.section === 'assignment-rules' && <QualityAssignmentRulesPanel canManage={canManageQualityRules} />}
          {route.module === 'quality-assurance' && !permissionsLoading && !permissionsError && canViewQualitySettings && route.section === 'teams' && !canManageQualityTeams && <NoAccess detail="Managing Quality teams requires the Manage Quality Teams permission." />}
          {route.module === 'quality-assurance' && !permissionsLoading && !permissionsError && canViewQualitySettings && route.section === 'teams' && canManageQualityTeams && <QualityTeamsPanel />}
          {route.module === 'raid-log' && !isArdaAdmin && <NoAccess detail="The RAID Log is available only to Arda administrators." />}
          {route.module === 'raid-log' && isArdaAdmin && <RaidLogPanel currentAccountName={trackerUser?.accountName ?? currentAccountName} />}
          {route.module === 'errors' && !isArdaAdmin && <NoAccess detail="The Error Tracker is available only to Arda administrators." />}
          {route.module === 'errors' && isArdaAdmin && <ErrorTrackerPanel />}
          {route.module === 'estimating' && permissionsLoading && <div className="admin-loading" role="status">Checking Estimating permissions...</div>}
          {route.module === 'estimating' && !permissionsLoading && permissionsError && <NoAccess detail={permissionsError} />}
          {route.module === 'estimating' && !permissionsLoading && !permissionsError && !canManageEstimatingSettings && !canManageEstimatingImportAccess && <NoAccess detail="Your groups do not grant permission to administer Estimating settings or group import access." />}
          {route.module === 'estimating' && !permissionsLoading && !permissionsError && (canManageEstimatingSettings || canManageEstimatingImportAccess) && (
            <div className="estimating-admin-stack">
              {canManageEstimatingSettings && granted.has('estimating.past-estimates.view') && <PastEstimatesBackupPanel key={currentAccountName} accountKey={currentAccountName ?? ''} />}
              {canManageEstimatingImportAccess && <EstimatingImportAccessPanel />}
              {canManageEstimatingSettings
                ? <EstimatorSettingsPanel />
                : <p className="admin-readonly-note">Active estimator settings require the Administer Estimating Settings permission.</p>}
            </div>
          )}
          {route.module === 'benny' && permissionsLoading && <div className="admin-loading" role="status">Checking Benny permissions...</div>}
          {route.module === 'benny' && !permissionsLoading && permissionsError && <NoAccess detail={permissionsError} />}
          {route.module === 'benny' && !permissionsLoading && !permissionsError && !canAdministerBenny && <NoAccess detail="Benny administration requires the Arda Administrators group and the Manage Permission Groups permission." />}
          {route.module === 'benny' && !permissionsLoading && !permissionsError && canAdministerBenny && <BennySettingsPanel />}
          {route.module === 'integrations' && !isArdaAdmin && <NoAccess detail="API key management requires the Arda Administrator role." />}
          {route.module === 'integrations' && isArdaAdmin && <IntegrationCredentialsPanel key={currentAccountName} accountKey={currentAccountName ?? ''} />}
          {route.module === 'api-customizer' && !isArdaAdmin && <NoAccess detail="API Customizer is available only to Arda administrators." />}
          {route.module === 'api-customizer' && isArdaAdmin && <ApiCustomizerPanel />}
        </div>
      </section>
    </main>
  )
}
