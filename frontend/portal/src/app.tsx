import { createContext, lazy, Suspense, useContext, useEffect, useRef, useState, type MouseEvent, type ReactNode } from 'react';
import { ApiError, id, record, scopedRequest, uuid, workspacePath } from './api';
import { membership, principal, signIn, type Membership } from './auth';
import { createScope, DataScope } from './session';
import { areas, href, navigation, route, type Route } from './routes';
import { Feedback, Heading, Panel } from './ui';
import { Icon } from './icons';
import { PageBoundary } from './page-boundary';

const Platform = lazy(() => import('./pages/platform'));
const Engineer = lazy(() => import('./pages/engineer'));
const Workspace = lazy(() => import('./pages/workspace'));
const Navigation = createContext<(url: string) => void>(() => undefined);
export const useNavigate = () => useContext(Navigation);
export function Link({ to, children, className, current }: { to: string; children: ReactNode; className?: string; current?: boolean }) {
  const navigate = useNavigate();
  function click(event: MouseEvent<HTMLAnchorElement>) {
    if (event.button !== 0 || event.metaKey || event.altKey || event.ctrlKey || event.shiftKey) return;
    event.preventDefault();
    navigate(to);
  }
  return <a href={to} onClick={click} className={className} aria-current={current ? 'page' : undefined}>{children}</a>;
}

function Shell({ current, children, allowed, actions }: { current: Route; children: ReactNode; allowed: boolean; actions?: ReactNode }) {
  const [theme, setTheme] = useState<'light' | 'dark'>('light');
  const [expanded, setExpanded] = useState(false);
  const lastRoute = useRef(current);
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
  }, [theme]);
  useEffect(() => {
    if (lastRoute.current !== current) document.getElementById('main-content')?.focus();
    lastRoute.current = current;
    document.title = (navigation[current.area].find(item => item[0] === current.page)?.[1] ?? areas[current.area]) + ' · Orchestrix';
  }, [current]);
  return <div className="layout">
    <a className="skip" href="#main-content">Skip to content</a>
    <aside className="sidebar">
      <Link className="brand" to={href(current.area, current.workspace)}><span className="brand-mark"><Icon name="mark" /></span><span>Orchestrix</span></Link>
      <div className="area-name">{areas[current.area]}</div>
      <button type="button" className="mobile-nav" aria-controls="section-nav" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>Navigation</button>
      <nav id="section-nav" className={expanded ? 'expanded' : ''} aria-label={areas[current.area]} onClick={() => setExpanded(false)}>
        {(allowed ? navigation[current.area] : navigation[current.area].slice(0, 1)).map(([page, name, icon]) =>
          <Link key={page} to={href(current.area, current.workspace, page)} current={current.page === page}><Icon name={icon}/><span>{name}</span></Link>)}
      </nav>
      <p className="sidebar-footer"><span className="small-dot" /> Orchestrix management</p>
    </aside>
    <div className="body">
      <header className="toolbar">
        <div className="crumb"><Link to={href(current.area, current.workspace)}>{areas[current.area]}</Link><span aria-hidden="true">/</span><span>{navigation[current.area].find(item => item[0] === current.page)?.[1] ?? 'Page'}</span></div>
        <div className="toolbar-actions">
          {actions}
          <button type="button" className="quiet" onClick={() => setTheme(theme === 'light' ? 'dark' : 'light')}><Icon name="sun" /> {theme === 'light' ? 'Dark theme' : 'Light theme'}</button>
        </div>
      </header>
      <main id="main-content" tabIndex={-1}><PageBoundary resetKey={[current.area,current.workspace,current.page,...current.args].join(':')}>{children}</PageBoundary></main>
    </div>
  </div>;
}

type User = { secret: string; principal: string | null; expires: number | null; life: AbortController };
function TenantApp({ current }: { current: Route }) {
  const [user, setUser] = useState<User | null>(null);
  const [known, setKnown] = useState<string[]>([]);
  const [login, setLogin] = useState<{ busy: boolean; error?: Error }>({ busy: false });
  const [activeGrant, setActiveGrant] = useState<{ workspace: string; admin: boolean } | null>(null);
  const holder = useRef<AbortController | null>(null);
  const navigate = useNavigate();
  const [target, setTarget] = useState('');
  const logout = (message?: string) => {
    holder.current?.abort();
    holder.current = null;
    setKnown([]);
    setActiveGrant(null);
    setTarget('');
    setUser(null);
    setLogin({ busy: false, error: message ? new Error(message) : undefined });
  };
  useEffect(() => {
    const discard = () => {
      holder.current?.abort();
      holder.current = null;
      setUser(null);
      setKnown([]);
      setActiveGrant(null);
      setTarget('');
      setLogin({ busy: false });
    };
    window.addEventListener('pagehide', discard);
    return () => { holder.current?.abort(); window.removeEventListener('pagehide', discard); };
  }, []);
  useEffect(() => {
    if (!user?.expires) return;
    const expiration = setTimeout(() => logout('Session expired. Sign in again.'), Math.max(0, user.expires - Date.now()));
    return () => clearTimeout(expiration);
  }, [user]);
  async function authenticate() {
    if (holder.current && !holder.current.signal.aborted) return;
    const life = new AbortController();
    holder.current = life;
    setLogin({ busy: true });
    try {
      const result = await signIn(life.signal);
      const account = result.canReadIdentity ? await scopedRequest(result.secret, life.signal, () => undefined)('/api/v1/identity', principal) : null;
      if (life.signal.aborted) return;
      setUser({ ...result, principal: account, life });
      setLogin({ busy: false });
    } catch (error) {
      if (!life.signal.aborted) logout(error instanceof Error ? error.message : 'Sign-in unavailable.');
    }
  }

  const allowed = !!(user && activeGrant?.workspace === current.workspace && (current.area === 'engineer' || activeGrant.admin));
  const shortcuts = user && known.length > 0 && <label className="workspace-picker">Workspace<select value={current.workspace} onChange={event => navigate(href(current.area, event.target.value))}>
    <option value="">Choose a workspace</option>
    {known.map(item => <option key={item} value={item}>{item.slice(0, 8)}…</option>)}
  </select></label>;
  return <Shell current={current} allowed={allowed} actions={<>{shortcuts}{user && current.workspace && <Link to={href(current.area)}>Switch workspace</Link>}
      {user && current.area === 'workspace' && <Link to={href('engineer', current.workspace)}>Engineering portal</Link>}
      {user && current.area === 'engineer' && activeGrant?.workspace === current.workspace && activeGrant?.admin &&
        <Link to={href('workspace', current.workspace)}>Workspace administration</Link>}
      {!user && <Link to={href('platform')}>Platform console</Link>}
      {user && <button type="button" className="quiet" onClick={() => logout()}>Sign out</button>}</>}>
    {!user ? <div className="sign-in"><Heading title={areas[current.area]} description="Sign in with your configured identity provider to open a workspace." />
      <Panel title="Workspace sign-in"><Feedback error={login.error} pending={login.busy} /><button className="primary" type="button" disabled={login.busy} onClick={() => void authenticate()}>Sign in</button>
        {login.busy && <button type="button" onClick={() => logout()}>Cancel sign-in</button>}</Panel>
    </div> : !current.workspace ? <><Heading title="Choose a workspace" description="Follow a workspace link from your administrator or enter its ID once to open it in this session." />
      <Panel title="Open workspace"><form className="stack narrow" onSubmit={event => { event.preventDefault(); if (uuid(target.trim())) navigate(href(current.area, id(target.trim()))); }}>
        <label>Workspace ID<input value={target} onChange={event => setTarget(event.target.value)} required maxLength={36} autoComplete="off" spellCheck={false}/></label>
        <button className="primary" disabled={!uuid(target.trim())}>Open workspace</button>
      </form></Panel></> :
      <MembershipGate key={current.workspace} user={user} current={current} onExpired={() => logout('Session expired or credentials rejected. Sign in again.')} onGrant={grant => {
        setActiveGrant(grant.active ? { workspace: grant.workspace, admin: grant.administrator } : null);
        setKnown(previous => previous.includes(grant.workspace) ? previous : [...previous, grant.workspace]);
      }} onDenied={() => {
        setActiveGrant(null);
        setKnown(previous => previous.filter(item => item !== current.workspace));
      }} />}
  </Shell>;
}

function MembershipGate({ user, current, onExpired, onGrant, onDenied }: { user: User; current: Route; onExpired: () => void; onGrant: (grant: Membership) => void; onDenied: () => void }) {
  const [authority, setAuthority] = useState<Membership | null>(null);
  const [boundary, setBoundary] = useState<ReturnType<typeof createScope> | null>(null);
  const [error, setError] = useState<Error>();
  const [reload, setReload] = useState(0);
  const callbacks = useRef({ onExpired, onGrant, onDenied });
  useEffect(() => { callbacks.current = { onExpired, onGrant, onDenied }; }, [onExpired, onGrant, onDenied]);
  const workspace = current.workspace;
  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, user.life.signal]);
    const read = scopedRequest(user.secret, signal, () => callbacks.current.onExpired());
    let existing: Membership | null = null;
    let active: ReturnType<typeof createScope> | null = null;
    let pending: Promise<void> | null = null;
    const verify = (): Promise<void> => {
      if (pending) return pending;
      pending = (async () => {
        try {
          const grant = await read(workspacePath(workspace) + '/membership', value => {
            const member = record(value);
            const verifiedPrincipal = user.principal ?? principal({ principalId: member.principal ?? null });
            const grant = membership(member, workspace, verifiedPrincipal);
            user.principal = grant.principal;
            return grant;
          });
          signal.throwIfAborted();
          if (existing?.revision === grant.revision && existing.active === grant.active && existing.administrator === grant.administrator) return;
          active?.dispose();
          active = createScope(user.secret, workspace, () => callbacks.current.onExpired(), signal);
          active.scope.verify = verify;
          existing = grant;
          setAuthority(grant);
          setBoundary(active);
          setError(undefined);
          callbacks.current.onGrant(grant);
        } catch (reason) {
          if (!signal.aborted) {
            active?.dispose();
            active = existing = null;
            setBoundary(null);
            setAuthority(null);
            setError(reason instanceof Error ? reason : new Error('Membership could not be revalidated.'));
            callbacks.current.onDenied();
          }
          throw reason;
        } finally { pending = null; }
      })();
      return pending;
    };
    const revalidate = () => { if (!document.hidden) void verify().catch(() => undefined); };
    const interval = setInterval(revalidate, 60_000);
    window.addEventListener('focus', revalidate);
    document.addEventListener('visibilitychange', revalidate);
    revalidate();
    return () => {
      controller.abort();
      active?.dispose();
      clearInterval(interval);
      window.removeEventListener('focus', revalidate);
      document.removeEventListener('visibilitychange', revalidate);
    };
  }, [workspace, user, reload]);

  if (error) return <><Heading title="Workspace unavailable" /><Feedback error={error} /><button type="button" onClick={() => { setError(undefined); setReload(count => count + 1); }}>Recheck membership</button></>;
  if (!authority || !boundary) return <Feedback pending />;
  if (!authority.active) return <><Heading title="Workspace invitation" /><Panel title="Accept membership">
    <p>Current invitation revision {authority.revision}</p><button type="button" className="primary" onClick={async event => {
      event.currentTarget.disabled = true;
      try {
        await boundary.scope.request(workspacePath(workspace) + '/invitations/accept?revision=' + authority.revision, () => null, { method: 'POST' });
        await boundary.scope.verify?.();
      } catch (reason) { setError(reason instanceof Error ? reason : new ApiError(0)); }
    }}>Accept invitation</button></Panel></>;
  if (current.area === 'workspace' && !authority.administrator)
    return <><Heading title="Workspace administration denied" description="The current membership does not have workspace administrator access." /><Link to={href('engineer', workspace)}>Open engineering portal</Link></>;
  return <DataScope key={boundary.scope.generation} scope={boundary.scope}><Suspense fallback={<Feedback pending />}>
    {current.area === 'workspace' ? <Workspace route={current} /> : <Engineer route={current} principal={authority.principal} />}
  </Suspense></DataScope>;
}

function PlatformApp({ current }: { current: Route }) {
  const [connection, setConnection] = useState<ReturnType<typeof createScope> | null>(null);
  const [error, setError] = useState<Error>();
  const [checking, setChecking] = useState(false);
  const active = useRef<ReturnType<typeof createScope> | null>(null);
  const close = () => { active.current?.dispose(); active.current = null; setConnection(null); setChecking(false); };
  useEffect(() => {
    const discard = () => { active.current?.dispose(); active.current = null; setConnection(null); setChecking(false); };
    window.addEventListener('pagehide', discard);
    return () => { active.current?.dispose(); window.removeEventListener('pagehide', discard); };
  }, []);
  async function connect(form: HTMLFormElement) {
    if (active.current) return;
    const secret = String(new FormData(form).get('credential') ?? '').trim();
    if (!/^[0-9a-f]{64}$/i.test(secret)) { setError(new Error('Enter the 64-character management credential.')); return; }
    form.reset();
    setError(undefined);
    setChecking(true);
    const next = createScope(secret, '', () => { close(); setError(new Error('The instance rejected the management credential.')); }, new AbortController().signal);
    active.current = next;
    try {
      // The queue status endpoint verifies the credential before returning a missing receipt.
      await next.scope.request('/api/v1/tasks/' + crypto.randomUUID(), record);
      if (!next.scope.signal.aborted) setConnection(next);
    } catch (reason) {
      if (next.scope.signal.aborted) return;
      if (reason instanceof ApiError && reason.status === 404) setConnection(next);
      else {
        close();
        setError(reason instanceof Error ? reason : new ApiError(0));
      }
    } finally { if (active.current === next) setChecking(false); }
  }
  return <Shell current={current} allowed={!!connection} actions={<><Link to={href('engineer')}>Engineering portal</Link>
    {connection && <button className="quiet" type="button" onClick={close}>Disconnect</button>}</>}>
    {connection ? <DataScope key={connection.scope.generation} scope={connection.scope}><Suspense fallback={<Feedback pending />}><Platform route={current}/></Suspense></DataScope> :
      <div className="sign-in"><Heading title="Platform administration" description="Connect to this instance with an independently issued management credential."/>
        <Panel title="Instance access"><form className="stack narrow" onSubmit={event => { event.preventDefault(); void connect(event.currentTarget); }}>
          <Feedback error={error} pending={checking}/><label>Management credential<input type="password" name="credential" autoComplete="off" required maxLength={64} spellCheck={false}/></label>
          <button className="primary" disabled={checking}>Connect to instance</button>
          {checking && <button type="button" onClick={close}>Cancel connection</button>}
        </form></Panel></div>}
  </Shell>;
}
export function App() {
  const [current, setCurrent] = useState(() => route(new URL(location.href)));
  useEffect(() => {
    const pop = () => setCurrent(route(new URL(location.href)));
    addEventListener('popstate', pop);
    return () => removeEventListener('popstate', pop);
  }, []);
  function navigate(url: string) {
    if (location.pathname !== url) history.pushState(null, '', url);
    setCurrent(route(new URL(location.href)));
    window.scrollTo(0, 0);
  }
  return <Navigation.Provider value={navigate}>{current.area === 'platform' ? <PlatformApp current={current} /> : <TenantApp current={current} />}</Navigation.Provider>;
}
