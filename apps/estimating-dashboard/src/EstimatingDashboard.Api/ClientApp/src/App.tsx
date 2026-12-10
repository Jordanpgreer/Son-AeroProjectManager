import { useArdaSidebar, ArdaSidebarPin } from './ArdaSidebar'
import { lazy, Suspense, useEffect, useState } from 'react'
import {
  AlertTriangle,
  Archive,
  BookOpen,
  Calculator,
  ChevronDown,
  LayoutDashboard,
  History,
  ListChecks,
  MessagesSquare,
  LockKeyhole,
  ShieldCheck,
} from 'lucide-react'
import EstimateCalculatorPage from './EstimateCalculatorPage'
import EstimatingRatesPage from './EstimatingRatesPage'
import EstimatingHistoryPage from './EstimatingHistoryPage'
import OperationRulesPage from './OperationRulesPage'
import QuotesDashboardPage from './QuotesDashboardPage'
import {
  estimatingPermissions,
  hasEstimatingPermission,
} from './authorization'
import type { EstimatingMe } from './authorization'
import { persistTheme, readThemePreference } from './theme'
import type { AppTheme } from './theme'
import ArdaGlobalNavigation from './ArdaGlobalNavigation'

import {
  PAGE_META,
  canViewEstimatingPage,
  firstAccessibleEstimatingPage,
  pageFromHash,
  type EstimatingPage,
} from './estimatingNavigation'

const PastEstimatesPage = lazy(() => import('./past-estimates/PastEstimatesPage'))
const QuoteStatusPage = lazy(() => import('./vendor-quotes/QuoteStatusPage'))

function defaultHubUrl() {
  const hostname = window.location.hostname.toLowerCase()
  const permanentHosts = new Set([
    'hub.son4l.local',
    'projects.hub.son4l.local',
    'engineering.hub.son4l.local',
    'estimating.hub.son4l.local',
    'quality.hub.son4l.local',
  ])
  if (permanentHosts.has(hostname)) {
    return 'https://hub.son4l.local'
  }
  const localHosts = new Set(['localhost', '127.0.0.1', '[::1]'])
  if (localHosts.has(hostname)) return `http://${window.location.hostname}:5140`
  if (hostname === 'son-iis2') {
    return window.location.protocol === 'https:'
      ? 'https://SON-IIS2:6140'
      : 'http://SON-IIS2:5140'
  }
  return 'https://hub.son4l.local'
}

export const hubUrl = defaultHubUrl()

function ThemeSwitch({
  theme,
  onChange,
}: {
  theme: AppTheme
  onChange: (theme: AppTheme) => void
}) {
  const dark = theme === 'dark'
  const actionLabel = dark ? 'Switch to light mode' : 'Switch to dark mode'
  return (
    <label className="theme-switch" title={actionLabel}>
      <input
        type="checkbox"
        className="theme-switch__checkbox"
        checked={dark}
        onChange={() => onChange(dark ? 'light' : 'dark')}
        aria-label={actionLabel}
      />
      <span className="theme-switch__container" aria-hidden="true">
        <span className="theme-switch__clouds" />
        <span className="theme-switch__stars-container">
          <i />
          <i />
          <i />
          <i />
        </span>
        <span className="theme-switch__circle-container">
          <span className="theme-switch__sun-moon-container">
            <span className="theme-switch__moon">
              <i className="theme-switch__spot" />
              <i className="theme-switch__spot" />
              <i className="theme-switch__spot" />
            </span>
          </span>
        </span>
      </span>
    </label>
  )
}

export default function App() {
  const [theme, setTheme] = useState(() => readThemePreference())
  const [page, setPage] = useState<EstimatingPage>(() => pageFromHash() ?? 'quotes')
  const sidebar = useArdaSidebar()
  const sidebarCollapsed = sidebar.collapsed
  const [me, setMe] = useState<EstimatingMe | null>(null)
  const [accessLoading, setAccessLoading] = useState(true)
  const [accessError, setAccessError] = useState<string | null>(null)
  const [historyImportOpen, setHistoryImportOpen] = useState(false)
  const [referencesOpen, setReferencesOpen] = useState(() => page === 'rates' || page === 'operation-rules')

  useEffect(() => {
    if (window.location.hash.replace(/^#\/?/, '').split('?')[0].toLowerCase() === 'fulcrum-builder') {
      window.history.replaceState(null, '', `${window.location.pathname}${window.location.search}#/calculator`)
    }
    if (!pageFromHash()) {
      window.history.replaceState(
        null,
        '',
        `${window.location.pathname}${window.location.search}#/quotes`,
      )
    }

    const updateRoute = () => {
      const nextPage = pageFromHash()
      if (!nextPage) {
        window.history.replaceState(
          null,
          '',
          `${window.location.pathname}${window.location.search}#/quotes`,
        )
        setPage('quotes')
        return
      }
      setPage(nextPage)
    }

    window.addEventListener('hashchange', updateRoute)
    return () => window.removeEventListener('hashchange', updateRoute)
  }, [])

  useEffect(() => {
    if (page === 'rates' || page === 'operation-rules') setReferencesOpen(true)
  }, [page])


  useEffect(() => {
    persistTheme(theme)
  }, [theme])

  useEffect(() => {
    const syncTheme = () => setTheme(readThemePreference())
    const onVisibility = () => {
      if (document.visibilityState === 'visible') syncTheme()
    }
    window.addEventListener('focus', syncTheme)
    document.addEventListener('visibilitychange', onVisibility)
    return () => {
      window.removeEventListener('focus', syncTheme)
      document.removeEventListener('visibilitychange', onVisibility)
    }
  }, [])

  useEffect(() => {
    document.title = `${PAGE_META[page].title} · Arda`
  }, [page])

  useEffect(() => {
    let active = true
    void fetch('/api/me', { credentials: 'include' })
      .then(async (response) => {
        if (!response.ok) {
          const payload = await response.json().catch(() => null) as { message?: string } | null
          throw new Error(payload?.message ?? `Access service responded ${response.status}.`)
        }
        return response.json() as Promise<EstimatingMe>
      })
      .then((currentUser) => {
        if (active) {
          setMe(currentUser)
          setAccessError(null)
        }
      })
      .catch((cause) => {
        if (active) {
          setMe(null)
          setAccessError(cause instanceof Error ? cause.message : 'Unable to verify Estimating access.')
        }
      })
      .finally(() => {
        if (active) setAccessLoading(false)
      })
    return () => {
      active = false
    }
  }, [])

  const permissions = me?.permissions ?? []
  const firstAccessiblePage = firstAccessibleEstimatingPage(permissions)
  const canViewCurrentPage = Boolean(me && canViewEstimatingPage(permissions, page))
  const meta = PAGE_META[canViewCurrentPage ? page : firstAccessiblePage ?? page]
  const canManageQuotes = hasEstimatingPermission(
    me,
    estimatingPermissions.manageQuotes,
  ) && !me?.isPreview
  const canManageInputs = hasEstimatingPermission(
    me,
    estimatingPermissions.manageInputs,
  ) && !me?.isPreview
  const canViewPastEstimates = hasEstimatingPermission(me, estimatingPermissions.viewPastEstimates)
  const canViewHistory = hasEstimatingPermission(me, estimatingPermissions.viewHistory)
  const canViewQuotes = hasEstimatingPermission(me, estimatingPermissions.quotesView)
  const canViewQuoteStatus = hasEstimatingPermission(me, estimatingPermissions.quoteStatusView)
  const canViewCalculator = hasEstimatingPermission(me, estimatingPermissions.calculatorView)
  const canViewRates = hasEstimatingPermission(me, estimatingPermissions.ratesView)
  const canViewOperationRules = hasEstimatingPermission(me, estimatingPermissions.operationRulesView)
  const canAdministerRates = hasEstimatingPermission(
    me,
    estimatingPermissions.administerRates,
  ) && !me?.isPreview
  const canImportHistory = hasEstimatingPermission(
    me,
    estimatingPermissions.importHistory,
  ) && !me?.isPreview
  useEffect(() => {
    if (accessLoading || !me || canViewCurrentPage || !firstAccessiblePage) return
    window.history.replaceState(
      null,
      '',
      `${window.location.pathname}${window.location.search}#/${firstAccessiblePage}`,
    )
    setPage(firstAccessiblePage)
  }, [accessLoading, canViewCurrentPage, firstAccessiblePage, me])

  useEffect(() => {
    if (page !== 'history' || !canImportHistory) setHistoryImportOpen(false)
  }, [canImportHistory, page])

  if (accessLoading || !me) {
    return (
      <main className="estimating-access-state">
        <span className="access-state-icon">
          {accessLoading
            ? <ShieldCheck size={30} aria-hidden="true" />
            : <LockKeyhole size={30} aria-hidden="true" />}
        </span>
        <span className="eyebrow">Estimating access</span>
        <h1>{accessLoading ? 'Checking Module Access' : 'Access Unavailable'}</h1>
        <p>{accessLoading
          ? 'Verifying your enabled Estimating role...'
          : accessError ?? 'Your account does not have enabled access to Estimating.'}</p>
        {!accessLoading && (
          <a className="primary-action-button" href={hubUrl} target="_top">
            <AlertTriangle size={17} aria-hidden="true" />
            Return to Applications
          </a>
        )}
      </main>
    )
  }

  if (!firstAccessiblePage) {
    return (
      <main className="estimating-access-state">
        <span className="access-state-icon"><LockKeyhole size={30} aria-hidden="true" /></span>
        <span className="eyebrow">Permission controlled</span>
        <h1>No Estimating pages assigned</h1>
        <p>Your account can open Estimating, but your group does not currently have permission to view any pages.</p>
        <a href={hubUrl} target="_top">Back to Applications</a>
      </main>
    )
  }

  return (
    <div className={`estimating-shell estimating-app ${sidebarCollapsed ? 'is-sidebar-collapsed' : ''} ${me.isPreview ? 'access-preview-active' : ''}`.trim()}>
      <a className="skip-link" href="#main-content">Skip to main content</a>

      <aside className="sidebar" id="estimating-sidebar" {...sidebar.sidebarProps}>
        <a
          className="brand brand-hub-link"
          href={hubUrl}
          target="_top"
          aria-label="Return to Arda applications"
          title="Return to Arda applications"
        >
          <img className="brand-lockup brand-lockup-standard" src="/brand/arda-lockup.png" alt="" />
          <img className="brand-lockup brand-lockup-reversed" src="/brand/arda-lockup-reversed.png" alt="" />
          <img className="brand-mark brand-mark-standard" src="/brand/arda-mark.png" alt="" />
          <img className="brand-mark brand-mark-reversed" src="/brand/arda-mark-reversed.png" alt="" />
        </a>

<ArdaGlobalNavigation
          currentApplicationId="estimating-dashboard"
          hubUrl={hubUrl}
          disabled={me.isPreview}
          currentPages={<>
          <nav className="primary-nav" aria-label="Estimating pages">
            {canViewQuotes && <a
              className={`nav-link ${page === 'quotes' ? 'active' : ''}`}
              href="#/quotes"
              aria-current={page === 'quotes' ? 'page' : undefined}
              title="Quotes Dashboard"
            >
              <span className="nav-icon"><LayoutDashboard size={17} aria-hidden="true" /></span>
              <span className="nav-link-label">Quotes Dashboard</span>
            </a>}
            {canViewPastEstimates && <a className={`nav-link ${page === 'past-estimates' ? 'active' : ''}`} href="#/past-estimates"
              aria-current={page === 'past-estimates' ? 'page' : undefined} title="Past Estimates">
              <span className="nav-icon"><Archive size={17} aria-hidden="true" /></span>
              <span className="nav-link-label">Past Estimates</span>
            </a>}
            {canViewQuoteStatus && <a
              className={`nav-link ${page === 'quote-status' ? 'active' : ''}`}
              href="#/quote-status"
              aria-current={page === 'quote-status' ? 'page' : undefined}
              title="Quote Status"
            >
              <span className="nav-icon"><MessagesSquare size={17} aria-hidden="true" /></span>
              <span className="nav-link-label">Quote Status</span>
            </a>}
            {canViewCalculator && <a
              className={`nav-link ${page === 'calculator' ? 'active' : ''}`}
              href="#/calculator"
              aria-current={page === 'calculator' ? 'page' : undefined}
              title="Estimate Calculator"
            >
              <span className="nav-icon"><Calculator size={17} aria-hidden="true" /></span>
              <span className="nav-link-label">Estimate Calculator</span>
            </a>}
            {canViewHistory && <a
              className={`nav-link ${page === 'history' ? 'active' : ''}`}
              href="#/history"
              aria-current={page === 'history' ? 'page' : undefined}
              title="Estimating Logs"
            >
              <span className="nav-icon"><History size={17} aria-hidden="true" /></span>
              <span className="nav-link-label">Estimating Logs</span>
            </a>}
          </nav>
        {(canViewRates || canViewOperationRules) && <section className="nav-section references-nav" aria-labelledby="references-nav-heading">
          <button
            type="button"
            className="nav-heading references-nav-toggle"
            id="references-nav-heading"
            aria-expanded={referencesOpen}
            aria-controls="references-nav-links"
            title="References"
            onClick={() => {
              if (sidebarCollapsed) sidebar.expand()
              setReferencesOpen((current) => !current || sidebarCollapsed)
            }}
          >
            <span className="nav-icon"><BookOpen size={16} aria-hidden="true" /></span>
            <span>References</span>
            <ChevronDown className="references-nav-chevron" size={15} aria-hidden="true" />
          </button>
          <div className="arda-nav-disclosure" id="references-nav-links" data-open={referencesOpen} inert={!referencesOpen}>
            <nav className="primary-nav references-nav-links" aria-label="Estimating references">
              {canViewRates && <a className={`nav-link ${page === 'rates' ? 'active' : ''}`} href="#/rates" aria-current={page === 'rates' ? 'page' : undefined} title="Rates Reference">
                <span className="nav-icon"><BookOpen size={17} aria-hidden="true" /></span>
                <span className="nav-link-label">Rates Reference</span>
              </a>}
              {canViewOperationRules && <a className={`nav-link ${page === 'operation-rules' ? 'active' : ''}`} href="#/operation-rules" aria-current={page === 'operation-rules' ? 'page' : undefined} title="Operation Rules">
                <span className="nav-icon"><ListChecks size={17} aria-hidden="true" /></span>
                <span className="nav-link-label">Operation Rules</span>
              </a>}
            </nav>
          </div>
        </section>}
          </>}
        />
        <ArdaSidebarPin pinned={sidebar.pinned} onToggle={sidebar.togglePinned} />
      </aside>

      <main className="main-area">
        {me.isPreview && <section className="access-preview-banner" role="status">
          <div>
            <strong>Read-only preview: {me.previewTargetTitle ?? me.displayName}</strong>
            <span>Role and permissions are previewed. This user&apos;s browser-local quote records are not available on this computer.</span>
          </div>
          <a href="/access-preview/end" target="_top">Return to Admin</a>
        </section>}
        <header className="topbar">
          <div className="topbar-title-area">
            <div className="page-title-block">
              <span className="eyebrow">{meta.eyebrow}</span>
              <h1>{meta.title}</h1>
              <p>{meta.subtitle}</p>
            </div>
          </div>
          <div className="topbar-actions">
            <span className="topbar-user-name" title={me.displayName}>
              {me.displayName}
            </span>
            <a
              className="topbar-brand-link"
              href={hubUrl}
              target="_top"
              aria-label="Return to Arda applications"
              title="Return to Arda applications"
            >
              <img className="topbar-brand-mark-standard" src="/brand/arda-mark.png" alt="" />
              <img className="topbar-brand-mark-reversed" src="/brand/arda-mark-reversed.png" alt="" />
            </a>
            <ThemeSwitch theme={theme} onChange={setTheme} />
          </div>
        </header>

        <nav className="mobile-page-nav" aria-label="Estimating pages">
          {canViewQuotes && <a href="#/quotes" aria-current={page === 'quotes' ? 'page' : undefined}>
            <LayoutDashboard size={16} aria-hidden="true" />
            Quotes
          </a>}
          {canViewPastEstimates && <a href="#/past-estimates" aria-current={page === 'past-estimates' ? 'page' : undefined}>
            <Archive size={16} aria-hidden="true" />Past Estimates
          </a>}
          {canViewQuoteStatus && <a href="#/quote-status" aria-current={page === 'quote-status' ? 'page' : undefined}>
            <MessagesSquare size={16} aria-hidden="true" />
            Quote Status
          </a>}
          {canViewCalculator && <a href="#/calculator" aria-current={page === 'calculator' ? 'page' : undefined}>
            <Calculator size={16} aria-hidden="true" />
            Calculator
          </a>}
          {canViewRates && <a href="#/rates" aria-current={page === 'rates' ? 'page' : undefined}>
            <BookOpen size={16} aria-hidden="true" />
            Rates
          </a>}
          {canViewHistory && <a href="#/history" aria-current={page === 'history' ? 'page' : undefined}>
            <History size={16} aria-hidden="true" />
            Logs
          </a>}
          {canViewOperationRules && <a href="#/operation-rules" aria-current={page === 'operation-rules' ? 'page' : undefined}>
            <ListChecks size={16} aria-hidden="true" />
            Rules
          </a>}
        </nav>

        <div className="main-scroll">
          <div className="view" id="main-content" tabIndex={-1}>
            {page === 'quotes' && canViewQuotes && (
              <QuotesDashboardPage
                key={me.accountName}
                ownerAccountName={me.accountName}
                canGenerateQuotes={canManageQuotes && canManageInputs}
                canViewAllQuotes={canViewHistory}
              />
            )}
            {page === 'past-estimates' && canViewPastEstimates && (
              <Suspense fallback={<div className="qd-empty" role="status">Loading past estimates…</div>}>
                <PastEstimatesPage key={me.accountName} accountKey={me.accountName} canUpload={hasEstimatingPermission(me, estimatingPermissions.administerSettings) && !me.isPreview} />
              </Suspense>
            )}
            {page === 'quote-status' && canViewQuoteStatus && (
              <Suspense fallback={<div role="status" className="quote-empty-state">Loading quote status…</div>}>
                <QuoteStatusPage key={me.accountName} me={me} />
              </Suspense>
            )}
            {page === 'calculator' && canViewCalculator && (
              <EstimateCalculatorPage
                key={me.accountName}
                ownerAccountName={me.accountName}
                canManageQuotes={canManageQuotes}
                canManageInputs={canManageInputs}
              />
            )}
            {page === 'rates' && canViewRates && <EstimatingRatesPage />}
            {page === 'operation-rules' && canViewOperationRules && (
              <OperationRulesPage canEdit={canAdministerRates} />
            )}
            {page === 'history' && canViewHistory && (
              <EstimatingHistoryPage
                canImport={canImportHistory}
                importOpen={historyImportOpen}
                onImportOpenChange={setHistoryImportOpen}
              />
            )}
          </div>
        </div>
      </main>
    </div>
  )
}
