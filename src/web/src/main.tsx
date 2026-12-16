import { StrictMode, useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { Activity, ArrowRightLeft, Boxes, Building2, CircleGauge, ClipboardList, CreditCard,
  FileClock, Layers3, LayoutDashboard, LockKeyhole, Network, UsersRound } from 'lucide-react';
import { request, SessionContext } from './api';
import type { Role, Session } from './model';
import { ErrorNotice } from './ui';
import { CustomerDetail, Customers, DashboardPage, OrderCreate, OrderDetail, Orders, TenantDetail, Tenants } from './sales';
import { Audit, Catalog, InvoiceDetailPage, Billing, Usage } from './billing';
import './styles.css';

const roleNames: Record<Role, string> = { Sales: '営業', Operations: '運用', Admin: 'システム管理者' };
const nav = [
  { path: '/dashboard', label: 'ダッシュボード', icon: LayoutDashboard },
  { path: '/customers', label: '顧客', icon: Building2 },
  { path: '/orders', label: '受注', icon: ClipboardList },
  { path: '/tenants', label: 'テナント', icon: Network },
  { path: '/services', label: 'サービス・料金管理', icon: Boxes },
  { path: '/usage', label: '利用実績', icon: Activity },
  { path: '/billing', label: '請求', icon: CreditCard },
  { path: '/audit', label: '監査ログ', icon: FileClock },
];

function readRoute() {
  const hash = location.hash.startsWith('#/') ? location.hash.slice(1) : '/dashboard';
  const [path, search] = hash.split('?');
  return { path, params: new URLSearchParams(search), hash };
}

function App() {
  const [route, setRoute] = useState(readRoute);
  const [session, setSession] = useState<Session>();
  const [role, setRole] = useState<Role>('Sales');
  const [error, setError] = useState<unknown>();
  const [pending, setPending] = useState(false);
  const [loadKey, reload] = useState(0);
  const [switching, setSwitching] = useState(false);
  const main = useRef<HTMLElement>(null);
  const workspace = useRef<HTMLDivElement>(null);

  useEffect(() => {
    function update() { setRoute(readRoute()); }
    window.addEventListener('hashchange', update);
    return () => window.removeEventListener('hashchange', update);
  }, []);

  useEffect(() => {
    const abort = new AbortController();
    request<Session>('/session', null, { signal: abort.signal }).then(
      data => { if (!abort.signal.aborted) { setSession(data); setError(undefined); } },
      failure => { if (!abort.signal.aborted) setError(failure); },
    );
    return () => abort.abort();
  }, [loadKey]);

  useEffect(() => {
    workspace.current?.scrollTo(0, 0);
    window.scrollTo(0, 0);
    main.current?.focus({ preventScroll: true });
  }, [route.hash, session?.role]);

  async function login() {
    if (pending) return;
    setPending(true);
    setError(undefined);
    try {
      setSession(await request<Session>('/dev/session', null, { method: 'POST', body: { role } }));
      setSwitching(false);
    } catch (failure) { setError(failure); }
    finally { setPending(false); }
  }

  const [, area, id] = route.path.split('/');
  let title = 'ダッシュボード';
  let screen = <DashboardPage />;
  switch (area) {
    case 'customers':
      title = id ? '顧客詳細' : '顧客一覧';
      screen = id ? <CustomerDetail id={id} /> : <Customers />;
      break;
    case 'orders':
      title = id === 'new' ? '受注作成' : id ? '受注詳細' : '受注一覧';
      screen = id === 'new' ? <OrderCreate customerId={route.params.get('customerId') ?? ''} /> : id ? <OrderDetail id={id} /> : <Orders customerId={route.params.get('customerId') ?? ''} />;
      break;
    case 'tenants':
      title = id ? 'テナント詳細' : 'テナント一覧';
      screen = id ? <TenantDetail id={id} /> : <Tenants customerId={route.params.get('customerId') ?? ''} />;
      break;
    case 'services': title = 'サービス・料金管理'; screen = <Catalog />; break;
    case 'usage': title = '利用実績'; screen = <Usage tenantId={route.params.get('tenantId') ?? ''} />; break;
    case 'billing': title = '請求'; screen = <Billing tenantId={route.params.get('tenantId') ?? ''} />; break;
    case 'invoices': title = '確定請求詳細'; screen = id ? <InvoiceDetailPage id={id} /> : <Billing tenantId="" />; break;
    case 'audit':
      title = '監査ログ';
      screen = session?.role === 'Admin' ? <Audit /> : <p>監査ログを参照する権限がありません。</p>;
      break;
  }

  return <SessionContext.Provider value={session ?? { role: null, csrfToken: null }}>
    <button className="skip" onClick={() => main.current?.focus()}>本文へ移動</button>
    <div className="app-shell">
      <aside className="sidebar">
        <a className="brand" href="#/dashboard" aria-label="Aoba 業務管理">
          <span className="brand-mark"><Layers3 size={21} aria-hidden="true" /></span>
          <span className="brand-text"><strong>Aoba</strong><small>OPERATIONS</small></span>
        </a>
        {session?.role && <nav className="site-nav" aria-label="メインメニュー">
          <span className="nav-heading">WORKSPACE</span>
          {nav.filter(item => item.path !== '/audit' || session.role === 'Admin').map(({ path, label, icon: Icon }) =>
            <a key={path} href={`#${path}`} aria-current={path === `/${area}` || (path === '/billing' && area === 'invoices') ? 'page' : undefined}>
              <Icon size={18} strokeWidth={1.8} aria-hidden="true" /><span>{label}</span>
            </a>)}
        </nav>}
        <div className="sidebar-footer"><CircleGauge size={16} aria-hidden="true" /><span>運用ワークスペース</span></div>
      </aside>
      <div className="app-body">
        <header className="site-header">
          <div className="header-context"><span className="workspace-name">WORKSPACE</span><span className="header-divider">/</span><strong>{session?.role ? title : 'ログイン'}</strong></div>
          <div className="header-actions">
            <span className="environment-tag"><span aria-hidden="true" />開発環境</span>
            {session?.role && <div className="role-control">
              <span className="role-avatar" aria-hidden="true"><UsersRound size={17} /></span>
              <span className="role-label"><small>ログイン中</small><strong>{roleNames[session.role]}</strong></span>
              <button type="button" className="header-button" aria-expanded={switching} onClick={() => {
                setRole(session.role ?? 'Sales'); setSwitching(!switching); setError(undefined);
              }}><ArrowRightLeft size={15} aria-hidden="true" />ロール変更</button>
            </div>}
          </div>
        </header>
        {/* Do not carry an in-flight keyboard scroll into the next route. */}
        <div className="workspace" key={route.hash} ref={workspace}>
          <main className="content" ref={main} tabIndex={-1}>
            {!session && !error && <p role="status">セッションを確認中…</p>}
            {!session && Boolean(error) && <ErrorNotice error={error} retry={() => { setError(undefined); reload(key => key + 1); }} />}
            {session && (!session.role || switching) && <section className="panel login">
              <span className="login-icon"><LockKeyhole size={22} aria-hidden="true" /></span>
              <span className="eyebrow">AOBA OPERATIONS</span>
              {session.role ? <h2>模擬ログイン</h2> : <h1>模擬ログイン</h1>}
              <p>開発用のロールを選択してください。実在する個人情報は使用しないでください。</p>
              <ErrorNotice error={error} />
              <form className="toolbar" onSubmit={event => { event.preventDefault(); void login(); }}>
                <label>ロール<select value={role} onChange={event => setRole(event.target.value as Role)}>
                  <option value="Sales">営業</option><option value="Operations">運用</option><option value="Admin">システム管理者</option>
                </select></label>
                <button disabled={pending}>{pending ? 'ログイン中…' : 'ログイン'}</button>
              </form>
            </section>}
            {session?.role && <><div className="page-heading"><span className="eyebrow">OVERVIEW</span><h1>{title}</h1></div>
              <div key={`${session.role}:${route.hash}`}>{screen}</div></>}
          </main>
          <footer className="site-footer">Aoba Operations <span>·</span> 日時は日本時間（JST）</footer>
        </div>
      </div>
    </div>
  </SessionContext.Provider>;
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>);
