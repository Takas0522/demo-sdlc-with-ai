import { useState } from 'react';
import { list, query, useAction, useData } from './api';
import type { Customer, Dashboard, Order, Service, Subscription, Tenant } from './model';
import {
  ActionNotice, Badge, dateInput, dateTime, ErrorNotice, Link, Loaded, navigate, OptionsSelect,
  Pager, Panel, RefName, SearchLink, Table, TenantSelect, tokyoMonth, usePermissions, values,
} from './ui';

function useRefresh() {
  const [revision, setRevision] = useState(0);
  return { revision, refresh: () => setRevision(value => value + 1) };
}

function CustomerTable({ rows }: { rows: Customer[] }) {
  return <Table caption="顧客" headings={['顧客コード', '顧客名']} count={rows.length}>{rows.map(row =>
    <tr key={row.id}><td>{row.code}</td><td><Link to={`/customers/${row.id}`}>{row.name}</Link></td></tr>)}</Table>;
}

function TenantTable({ rows, customers }: { rows: Tenant[]; customers?: Customer[] }) {
  return <Table caption="テナント" headings={['テナントコード', 'テナント名', '顧客', '状態']} count={rows.length}>{rows.map(row =>
    <tr key={row.id}><td>{row.code}</td><td><Link to={`/tenants/${row.id}`}>{row.name}</Link></td>
      <td><Link to={`/customers/${row.customerId}`}><RefName id={row.customerId} items={customers} /></Link></td>
      <td><Badge state={row.state} /></td></tr>)}</Table>;
}

function OrderTable({ rows, customers }: { rows: Order[]; customers?: Customer[] }) {
  return <Table caption="受注" headings={['受注番号', '顧客', '状態', 'テナント']} count={rows.length}>{rows.map(row =>
    <tr key={row.id}><td><Link to={`/orders/${row.id}`}>{row.number}</Link></td>
      <td><Link to={`/customers/${row.customerId}`}><RefName id={row.customerId} items={customers} /></Link></td>
      <td><Badge state={row.state} /></td><td>{row.tenantId ? <Link to={`/tenants/${row.tenantId}`}>{row.tenantName ?? 'テナント詳細'}</Link> : '未指定'}</td></tr>)}</Table>;
}

export function DashboardPage() {
  const { revision, refresh } = useRefresh();
  const result = useData<Dashboard>('/dashboard', revision);
  const customers = useData<Customer[]>('/customers', 0, true);
  return <Loaded result={result} retry={refresh}>{dashboard => <>
    <p className="dashboard-intro">確定済み受注の進捗を確認し、次の運用作業に進みます。</p>
    <dl className="metrics dashboard-metrics">
      {([
        ['確定済み未完了受注', dashboard.pendingOrders], ['テナント未開設・未設定', dashboard.unprovisioned],
        ['管理者未設定', dashboard.missingAdministrators], ['サービス有効化待ち', dashboard.awaitingActivation],
      ] as const).map(([name, count]) => <div key={name}><dt>{name}</dt><dd>{count} <span>件</span></dd></div>)}
    </dl>
    <Panel title="作業待ち受注"><OrderTable rows={dashboard.orders} customers={customers.data} />
      <p><Link to="/orders">受注一覧へ</Link></p></Panel>
  </>}</Loaded>;
}

export function Customers() {
  const permissions = usePermissions();
  const [page, setPage] = useState(1);
  const { revision, refresh } = useRefresh();
  const result = useData<Customer[]>(list('/customers', page), revision);
  const action = useAction();
  return <>
    {permissions.sales && <Panel title="顧客登録">
      <ActionNotice action={action} />
      <form className="toolbar" onSubmit={event => {
        const get = values(event);
        const form = event.currentTarget;
        void action.run<Customer>('/customers', { code: get('code'), name: get('name') }, '顧客を登録しました。', () => {
          form.reset(); refresh(); setPage(1);
        });
      }}>
        <label>顧客コード<input name="code" required /></label><label>顧客名<input name="name" required /></label>
        <button disabled={action.pending}>顧客を登録</button>
      </form>
    </Panel>}
    <Panel title="登録済み顧客"><Loaded result={result} retry={refresh}>{rows => <>
      <CustomerTable rows={rows} /><Pager page={page} count={rows.length} onPage={setPage} />
    </>}</Loaded></Panel>
  </>;
}

export function CustomerDetail({ id }: { id: string }) {
  const permissions = usePermissions();
  const { revision, refresh } = useRefresh();
  const result = useData<Customer>(`/customers/${id}`, revision);
  const action = useAction();
  return <>
    <p><Link to="/customers">顧客一覧へ戻る</Link></p>
    <ActionNotice action={action} retry={refresh} />
    <Loaded result={result} retry={refresh}>{customer => <>
      <Panel title={customer.name}>
        <p>顧客コード: <strong>{customer.code}</strong></p>
        {permissions.sales && <form className="toolbar" onSubmit={event => {
          const get = values(event);
          void action.run(`/customers/${id}`, { code: get('code'), name: get('name'), version: customer.version },
            '顧客を更新しました。', refresh, { method: 'PATCH' });
        }}>
          <label>顧客コード<input name="code" defaultValue={customer.code} required /></label>
          <label>顧客名<input name="name" defaultValue={customer.name} required /></label>
          <button disabled={action.pending}>顧客情報を更新</button>
        </form>}
      </Panel>
      <Panel title="所属テナント"><TenantTable rows={customer.tenants ?? []} customers={[customer]} />
        <p><SearchLink path="/tenants" name="customerId" value={id}>この顧客のテナント一覧へ</SearchLink></p></Panel>
      <Panel title="受注履歴"><OrderTable rows={customer.orders ?? []} customers={[customer]} />
        <div className="toolbar"><SearchLink path="/orders" name="customerId" value={id}>この顧客の受注一覧へ</SearchLink>
          {permissions.sales && <SearchLink path="/orders/new" name="customerId" value={id}>この顧客の受注を作成</SearchLink>}</div></Panel>
    </>}</Loaded>
  </>;
}

export function Orders({ customerId }: { customerId: string }) {
  const permissions = usePermissions();
  const [page, setPage] = useState(1);
  const [customer, setCustomer] = useState(customerId);
  const [state, setState] = useState('');
  const { revision, refresh } = useRefresh();
  const customers = useData<Customer[]>('/customers', revision, true);
  const result = useData<Order[]>(list('/orders', page, { customerId: customer, state }), revision);
  return <>
    {permissions.sales && <p><Link to={query('/orders/new', { customerId: customer })}>受注を作成</Link></p>}
    <Panel title="受注を検索">
      <div className="toolbar">
        <OptionsSelect label="顧客" empty="すべての顧客" value={customer} onChange={event => {
          setCustomer(event.target.value); setPage(1);
        }} options={(customers.data ?? []).map(item => ({ value: item.id, label: item.name }))} />
        <OptionsSelect label="受注状態" empty="すべての状態" value={state} onChange={event => { setState(event.target.value); setPage(1); }}
          options={[{ value: 'Draft', label: '下書き' }, { value: 'Confirmed', label: '確定済み' },
            { value: 'Fulfilled', label: '完了' }, { value: 'Cancelled', label: '取消済み' }]} />
      </div>
      <ErrorNotice error={customers.error} retry={refresh} />
      <Loaded result={result} retry={refresh}>{rows => <>
        <OrderTable rows={rows} customers={customers.data} /><Pager page={page} count={rows.length} onPage={setPage} />
      </>}</Loaded>
    </Panel>
  </>;
}

type DraftLine = { key: number; serviceId: string; pricePlanVersionId: string; desiredStart: string };
const newLine = (key: number): DraftLine => ({ key, serviceId: '', pricePlanVersionId: '', desiredStart: '' });

export function OrderCreate({ customerId }: { customerId: string }) {
  const permissions = usePermissions();
  const [customer, setCustomer] = useState(customerId);
  const [tenant, setTenant] = useState('');
  const [lines, setLines] = useState<DraftLine[]>([newLine(1)]);
  const [nextKey, setNextKey] = useState(2);
  const { revision, refresh } = useRefresh();
  const customers = useData<Customer[]>(permissions.sales ? '/customers' : null, revision, true);
  const tenants = useData<Tenant[]>(customer && permissions.sales ? query('/tenants', { customerId: customer }) : null, revision, true);
  const services = useData<Service[]>(permissions.sales ? '/services' : null, revision);
  const action = useAction();
  const updateLine = (key: number, patch: Partial<DraftLine>) => setLines(previous => previous.map(line => line.key === key ? { ...line, ...patch } : line));
  if (!permissions.sales) return <p>受注を作成する権限がありません。</p>;
  return <>
    <p><Link to="/orders">受注一覧へ戻る</Link></p>
    <Panel title="受注情報">
      <ErrorNotice error={customers.error || tenants.error || services.error} retry={refresh} />
      <ActionNotice action={action} retry={refresh} />
      <form className="stack" onSubmit={event => {
        const get = values(event);
        void action.run<Order>('/orders', {
          number: get('number'), customerId: customer, tenantId: tenant || null,
          lines: lines.map(({ serviceId, pricePlanVersionId, desiredStart }) => ({ serviceId, pricePlanVersionId, desiredStart })),
        }, '受注を作成しました。', order => navigate(`/orders/${order.id}`));
      }}>
        <fieldset disabled={action.pending}>
          <legend>受注の基本情報</legend>
          <div className="toolbar">
            <label>受注番号<input name="number" required /></label>
            <OptionsSelect label="顧客" required value={customer} onChange={event => {
              setCustomer(event.target.value); setTenant('');
            }} options={(customers.data ?? []).map(item => ({ value: item.id, label: `${item.name} (${item.code})` }))} />
            <TenantSelect tenants={tenants.data ?? []} disabled={!customer || tenants.loading} value={tenant} onChange={event => setTenant(event.target.value)} />
          </div>
          <p>新規テナントでの利用は、テナントを未選択のまま受注できます。</p>
        </fieldset>
        {lines.map((line, index) => {
          const selected = services.data?.find(service => service.id === line.serviceId);
          const plans = (selected?.pricePlanVersions ?? []).filter(plan =>
            plan.state === 'Published' && (!line.desiredStart || plan.availableMonth <= line.desiredStart.slice(0, 7)));
          return <fieldset key={line.key} disabled={action.pending}>
            <legend>受注明細 {index + 1}</legend>
            <div className="toolbar">
              <OptionsSelect label="サービス" required value={line.serviceId} onChange={event =>
                updateLine(line.key, { serviceId: event.target.value, pricePlanVersionId: '' })}
                options={(services.data ?? []).filter(service => service.offered && !lines.some(other => other.key !== line.key && other.serviceId === service.id))
                  .map(service => ({ value: service.id, label: `${service.name} (${service.code})` }))} />
              <label>希望開始日<input type="date" required value={line.desiredStart} onChange={event =>
                updateLine(line.key, { desiredStart: event.target.value, pricePlanVersionId: '' })} /></label>
              <OptionsSelect label="料金プラン版" required value={line.pricePlanVersionId} onChange={event =>
                updateLine(line.key, { pricePlanVersionId: event.target.value })}
                options={plans.map(plan => ({ value: plan.id, label: `${plan.name} v${plan.version} (${plan.availableMonth}〜)` }))} />
              {lines.length > 1 && <button className="secondary" type="button" onClick={() => setLines(previous => previous.filter(item => item.key !== line.key))}>明細 {index + 1} を削除</button>}
            </div>
            {selected && plans.length === 0 && <p>希望開始月に選択できる公開済み料金プラン版がありません。</p>}
          </fieldset>;
        })}
        <div className="toolbar"><button className="secondary" type="button" disabled={action.pending} onClick={() => {
          setLines(previous => [...previous, newLine(nextKey)]); setNextKey(key => key + 1);
        }}>明細を追加</button>
        <button disabled={action.pending || customers.loading || services.loading}>受注を登録</button></div>
      </form>
    </Panel>
  </>;
}

export function OrderDetail({ id }: { id: string }) {
  const permissions = usePermissions();
  const { revision, refresh } = useRefresh();
  const result = useData<Order>(`/orders/${id}`, revision);
  const order = result.data;
  const customer = useData<Customer>(order ? `/customers/${order.customerId}` : null, revision);
  const tenant = useData<Tenant>(order?.tenantId ? `/tenants/${order.tenantId}` : null, revision);
  const tenants = useData<Tenant[]>(permissions.operations && order && !order.tenantId
    ? query('/tenants', { customerId: order.customerId }) : null, revision, true);
  const services = useData<Service[]>('/services', revision);
  const action = useAction();
  return <>
    <p><Link to="/orders">受注一覧へ戻る</Link></p>
    <ActionNotice action={action} retry={refresh} />
    <ErrorNotice error={customer.error || tenant.error || tenants.error || services.error} retry={refresh} />
    <Loaded result={result} retry={refresh}>{data => {
      const activeLines = data.lines.filter(line => line.subscriptionId).length;
      const canCancel = data.state === 'Draft' || (data.state === 'Confirmed' && !activeLines);
      return <>
        <Panel title={`受注 ${data.number}`}>
          <dl className="facts">
            <dt>顧客</dt><dd><Link to={`/customers/${data.customerId}`}>{customer.data?.name ?? data.customerId}</Link></dd>
            <dt>状態</dt><dd><Badge state={data.state} /></dd>
            <dt>対象テナント</dt><dd>{data.tenantId ? <Link to={`/tenants/${data.tenantId}`}>{tenant.data?.name ?? 'テナント詳細'}</Link> : '未指定'}</dd>
            <dt>有効化済み</dt><dd>{activeLines} / {data.lines.length} 件</dd>
          </dl>
          {permissions.sales && data.state === 'Draft' && <button type="button" disabled={action.pending || !data.lines.length} onClick={() =>
            void action.run(`/orders/${id}/confirm`, { version: data.version }, '受注を確定しました。', refresh)}>受注を確定</button>}
          {permissions.sales && canCancel && <form className="toolbar" onSubmit={event => {
            const get = values(event);
            void action.run(`/orders/${id}/cancel`, { version: data.version, reason: get('reason') }, '受注を取り消しました。', refresh);
          }}><label>取消理由<input name="reason" required /></label>
            <button className="danger" disabled={action.pending}>受注を取消</button>
          </form>}
          {permissions.sales && activeLines > 0 && <p>有効化済み明細があるため取消できません。利用を終了する場合は契約の終了を予約してください。</p>}
        </Panel>
        {permissions.operations && data.state === 'Confirmed' && !data.tenantId && <Panel title="対象テナントの紐付け">
          <p>同じ顧客のテナントだけを紐付けできます。</p>
          <p><SearchLink path="/tenants" name="customerId" value={data.customerId}>同じ顧客のテナントを作成</SearchLink></p>
          <form className="toolbar" onSubmit={event => {
            const get = values(event);
            void action.run(`/orders/${id}/tenant`, { tenantId: get('tenantId'), version: data.version }, 'テナントを紐付けました。', refresh);
          }}>
            <TenantSelect tenants={(tenants.data ?? []).filter(item => item.customerId === data.customerId)} name="tenantId" required />
            <button disabled={action.pending || tenants.loading}>テナントを紐付け</button>
          </form>
        </Panel>}
        <Panel title="受注明細">
          <Table caption="受注明細" headings={['サービス', '料金プラン版', '希望開始日', '進捗', '操作']} count={data.lines.length}>{data.lines.map(line => {
            const service = services.data?.find(item => item.id === line.serviceId);
            const plan = service?.pricePlanVersions.find(item => item.id === line.pricePlanVersionId);
            const reasons = line.blockingReasons ?? [];
            return <tr key={line.id}><td>{service?.name ?? line.serviceId}</td>
              <td>{plan ? `${plan.name} v${plan.version}` : line.pricePlanVersionId}</td><td>{dateInput(line.desiredStart)}</td>
              <td>{line.subscriptionId ? '有効化済み' : data.state === 'Cancelled' ? '取消済み' : '有効化待ち'}
                {!line.subscriptionId && reasons.length > 0 && <ul>{reasons.map((reason, index) =>
                  <li key={index}>{typeof reason === 'string' ? reason : reason.message || reason.code}</li>)}</ul>}</td>
              <td>{permissions.operations && !line.subscriptionId && data.state === 'Confirmed'
                ? <button type="button" disabled={action.pending || reasons.length > 0 || !data.tenantId} onClick={() =>
                  void action.run(`/order-lines/${line.id}/activate`, {}, 'サービスを有効化しました。', refresh)
                }>サービスを有効化</button> : '—'}</td>
            </tr>;
          })}</Table>
        </Panel>
      </>;
    }}</Loaded>
  </>;
}

export function Tenants({ customerId }: { customerId: string }) {
  const permissions = usePermissions();
  const [customer, setCustomer] = useState(customerId);
  const [createCustomer, setCreateCustomer] = useState(customerId);
  const [page, setPage] = useState(1);
  const { revision, refresh } = useRefresh();
  const customers = useData<Customer[]>('/customers', revision, true);
  const result = useData<Tenant[]>(list('/tenants', page, { customerId: customer }), revision);
  const action = useAction();
  const customerOptions = (customers.data ?? []).map(item => ({ value: item.id, label: `${item.name} (${item.code})` }));
  return <>
    <ErrorNotice error={customers.error} retry={refresh} />
    {permissions.operations && <Panel title="テナント作成">
      <ActionNotice action={action} retry={refresh} />
      <form className="toolbar" onSubmit={event => {
        const get = values(event);
        void action.run<Tenant>('/tenants', { customerId: get('customerId'), code: get('code'), name: get('name') }, 'テナントを作成しました。',
          tenant => navigate(`/tenants/${tenant.id}`));
      }}>
        <OptionsSelect label="所属顧客" name="customerId" value={createCustomer} onChange={event => setCreateCustomer(event.target.value)} required options={customerOptions} />
        <label>テナントコード<input name="code" required /></label>
        <label>テナント名<input name="name" required /></label>
        <button disabled={action.pending || customers.loading}>テナントを作成</button>
      </form>
    </Panel>}
    <Panel title="登録済みテナント">
      <OptionsSelect label="顧客で絞り込み" empty="すべての顧客" value={customer} onChange={event => {
        setCustomer(event.target.value); setPage(1);
      }} options={customerOptions} />
      <Loaded result={result} retry={refresh}>{rows => <>
        <TenantTable rows={rows} customers={customers.data} /><Pager page={page} count={rows.length} onPage={setPage} />
      </>}</Loaded>
    </Panel>
  </>;
}

function SubscriptionActions({ subscription, service, action, refresh }: {
  subscription: Subscription; service?: Service; action: ReturnType<typeof useAction>; refresh: () => void;
}) {
  const permissions = usePermissions();
  const currentMonth = tokyoMonth();
  const [month, setMonth] = useState('');
  if (subscription.state !== 'Active' || !permissions.operations) return <>—</>;
  const options = (service?.pricePlanVersions ?? []).filter(plan => plan.state === 'Published' && (!month || plan.availableMonth <= month))
    .map(plan => ({ value: plan.id, label: `${plan.name} v${plan.version}` }));
  return <div className="stack">
    {!subscription.endsAt && <form className="toolbar" onSubmit={event => {
      const get = values(event);
      void action.run(`/subscriptions/${subscription.id}/termination`, { month: get('month') }, 'サービスの終了を予約しました。', refresh);
    }}>
      <label>終了月<input name="month" type="month" placeholder="YYYY-MM" required
        pattern="[0-9]{4}-(0[1-9]|1[0-2])" onChange={event =>
          event.target.setCustomValidity(event.target.value && event.target.value <= currentMonth ? '翌月以降を選択してください。' : '')} /></label>
      <button className="danger" disabled={action.pending}>終了を予約</button>
    </form>}
    {permissions.admin && <form className="toolbar" onSubmit={event => {
      const get = values(event);
      void action.run(`/subscriptions/${subscription.id}/price-changes`, { pricePlanVersionId: get('planId'), month: get('month') },
        '料金変更を予約しました。', refresh);
    }}>
      <label>料金適用月<input name="month" type="month" placeholder="YYYY-MM" required pattern="[0-9]{4}-(0[1-9]|1[0-2])"
        value={month} onChange={event => {
          setMonth(event.target.value);
          event.target.setCustomValidity(event.target.value && event.target.value <= currentMonth ? '翌月以降を選択してください。' : '');
        }} /></label>
      <OptionsSelect label="変更先の料金プラン版" name="planId" required options={options} />
      <button disabled={action.pending || options.length === 0}>料金変更を予約</button>
    </form>}
  </div>;
}

export function TenantDetail({ id }: { id: string }) {
  const permissions = usePermissions();
  const { revision, refresh } = useRefresh();
  const result = useData<Tenant>(`/tenants/${id}`, revision);
  const customer = useData<Customer>(result.data ? `/customers/${result.data.customerId}` : null, revision);
  const services = useData<Service[]>(permissions.admin ? '/services' : null, revision);
  const action = useAction();
  return <>
    <p><Link to="/tenants">テナント一覧へ戻る</Link></p>
    <ActionNotice action={action} retry={refresh} />
    <ErrorNotice error={customer.error || services.error} retry={refresh} />
    <Loaded result={result} retry={refresh}>{tenant => {
      const admins = tenant.administrators ?? [];
      const subscriptions = tenant.subscriptions ?? [];
      const activeAdmins = admins.filter(admin => admin.active).length;
      return <>
        <Panel title={tenant.name}>
          <dl className="facts">
            <dt>テナントコード</dt><dd>{tenant.code}</dd>
            <dt>顧客</dt><dd><Link to={`/customers/${tenant.customerId}`}>{customer.data?.name ?? tenant.customerId}</Link></dd>
            <dt>状態</dt><dd><Badge state={tenant.state} /></dd>
          </dl>
          {tenant.state === 'Provisioned' && <p>管理者の設定やサービス有効化の前にアクティベーションが必要です。</p>}
          {tenant.state === 'Active' && !activeAdmins && <p>管理者設定待ち: サービス有効化には有効な管理者が必要です。</p>}
          {tenant.state === 'Suspended' && !activeAdmins && <p>再開する前に、有効な管理者を設定してください。</p>}
          {permissions.operations && tenant.state === 'Provisioned' && <button type="button" disabled={action.pending} onClick={() =>
            void action.run(`/tenants/${id}/activate`, { version: tenant.version }, 'テナントをアクティベーションしました。', refresh)
          }>テナントをアクティベーション</button>}
          {permissions.operations && tenant.state === 'Active' && <form className="toolbar" onSubmit={event => {
            const get = values(event);
            void action.run(`/tenants/${id}/suspend`, { version: tenant.version, reason: get('reason') }, 'テナントを停止しました。', refresh);
          }}>
            <label>停止理由<input name="reason" required /></label><button className="danger" disabled={action.pending}>テナントを停止</button>
          </form>}
          {permissions.operations && tenant.state === 'Suspended' && <button type="button" disabled={action.pending || activeAdmins === 0} onClick={() =>
            void action.run(`/tenants/${id}/resume`, { version: tenant.version }, 'テナントを再開しました。', refresh)
          }>テナントを再開</button>}
          <div className="toolbar">
            <SearchLink path="/usage" name="tenantId" value={id}>このテナントの利用実績</SearchLink>
            <SearchLink path="/billing" name="tenantId" value={id}>このテナントの請求</SearchLink>
          </div>
        </Panel>
        <Panel title="テナント管理者">
          <Table caption="テナント管理者" headings={['氏名', 'メールアドレス', '状態', '操作']} count={admins.length}>{admins.map(admin => {
            const last = activeAdmins === 1 && subscriptions.some(subscription => subscription.state === 'Active');
            return <tr key={admin.id}><td>{admin.name}</td><td>{admin.email}</td><td>{admin.active ? '有効' : '無効'}</td>
              <td>{permissions.operations && admin.active ? last ? '契約中の最後の管理者は無効化できません。' :
                <button className="secondary" type="button" disabled={action.pending} onClick={() =>
                  void action.run(`/tenants/${id}/administrators/${admin.id}/deactivate`, {}, '管理者を無効化しました。', refresh)
                }>管理者を無効化<span className="sr-only">: {admin.name}</span></button> : '—'}</td></tr>;
          })}</Table>
          {permissions.operations && tenant.state !== 'Provisioned' && <form className="toolbar" onSubmit={event => {
            const get = values(event);
            void action.run(`/tenants/${id}/administrators`, { name: get('name'), email: get('email') }, '管理者を設定しました。', refresh);
          }}>
            <label>管理者氏名<input name="name" required /></label>
            <label>管理者メールアドレス<input name="email" type="email" required /></label>
            <button disabled={action.pending}>管理者を設定</button>
          </form>}
        </Panel>
        <Panel title="サービス契約">
          <Table caption="サービス契約" headings={['サービス', '状態', '開始日時', '終了予定日時', '契約操作']} count={subscriptions.length}>
            {subscriptions.map(subscription => <tr key={subscription.id}><td>{subscription.serviceName}</td>
              <td><Badge state={subscription.state} /></td><td>{dateTime(subscription.startedAt)}</td><td>{dateTime(subscription.endsAt)}</td>
              <td><SubscriptionActions subscription={subscription} service={services.data?.find(service => service.id === subscription.serviceId)}
                action={action} refresh={refresh} /></td></tr>)}
          </Table>
        </Panel>
      </>;
    }}</Loaded>
  </>;
}
