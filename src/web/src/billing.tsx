import { useId, useState } from 'react';
import type { FormEvent } from 'react';
import { list, query, useAction, useData } from './api';
import type { AuditEntry, Invoice, Plan, PlanKind, Service, Tenant, UsageBatch, UsageRequest, UsageSummary } from './model';
import {
  ActionNotice, Badge, dateTime, isMetered, label, Link, Loaded, money,
  OptionsSelect, Pager, Panel, Table, TenantSelect, tokyoMonth, usePermissions, values,
} from './ui';

const MONTH_PATTERN = '[0-9]{4}-(0[1-9]|1[0-2])';
const MONEY_PATTERN = '[0-9]+([.][0-9]{1,2})?';

function PlanForm({ service, action, refresh }: { service: Service; action: ReturnType<typeof useAction>; refresh: () => void }) {
  const [tierCount, setTierCount] = useState(2);
  const inferred: Record<string, PlanKind> = {
    TEAM: 'Fixed', FLOW: 'Tiered', INSIGHT: 'UniqueUser', DOC: 'Block',
    workflow_execution: 'Tiered', active_user: 'UniqueUser', processed_page: 'Block',
  };
  const kind = service.pricePlanVersions[0]?.definition.kind ?? inferred[service.metric ?? ''] ?? inferred[service.code] ?? 'Fixed';
  return <form className="stack" onSubmit={event => {
    const get = values(event);
    const form = event.currentTarget;
    const tiers = kind === 'Tiered' ? Array.from({ length: tierCount }, (_, index) => ({
      upTo: index === tierCount - 1 ? null : Number(get(`upTo-${index}`)), unitPrice: get(`tierPrice-${index}`),
    })) : [];
    void action.run(`/services/${service.id}/price-plan-versions`, {
      name: get('name'), unitLabel: get('unitLabel'), availableMonth: get('availableMonth'),
      definition: {
        kind, baseAmount: get('baseAmount'), unitPrice: get('unitPrice') || '0',
        blockSize: kind === 'Block' ? Number(get('blockSize')) : null, tiers,
      },
    }, '料金プラン版を作成しました。', () => { form.reset(); refresh(); });
  }}>
    <div className="toolbar">
      <label>プラン名<input name="name" required /></label>
      <label>単位ラベル<input name="unitLabel" required /></label>
      <label>提供開始月<input name="availableMonth" type="month" placeholder="YYYY-MM" pattern={MONTH_PATTERN} required /></label>
      <label>基本月額（円）<input name="baseAmount" inputMode="decimal" pattern={MONEY_PATTERN} defaultValue="0" required /></label>
      {(kind === 'Block' || kind === 'UniqueUser') &&
        <label>単価（円）<input name="unitPrice" inputMode="decimal" pattern={MONEY_PATTERN} required /></label>}
      {kind === 'Block' && <label>ブロックサイズ<input name="blockSize" type="number" min="1" step="1" required /></label>}
    </div>
    {kind === 'Tiered' && <fieldset><legend>段階料金（累積上限の昇順）</legend>
      {Array.from({ length: tierCount }, (_, index) => <div className="toolbar" key={index}>
        {index === tierCount - 1 ? <span>最終段階: 上限なし</span> : <label>段階 {index + 1} の累積上限
          <input name={`upTo-${index}`} type="number" required min="1" step="1" /></label>}
        <label>段階 {index + 1} の単価（円）
          <input name={`tierPrice-${index}`} required inputMode="decimal" pattern={MONEY_PATTERN} /></label>
      </div>)}
      <div className="toolbar">
        <button type="button" className="secondary" disabled={action.pending} onClick={() => setTierCount(count => count + 1)}>段階を追加</button>
        <button type="button" className="secondary" disabled={tierCount === 1 || action.pending} onClick={() => setTierCount(count => count - 1)}>段階を削除</button>
      </div>
    </fieldset>}
    <div><button disabled={action.pending}>料金プラン版を作成</button></div>
  </form>;
}

function PlanDescription({ plan }: { plan: Plan }) {
  const { kind, baseAmount, unitPrice, blockSize, tiers } = plan.definition;
  return <>
    <div>{label(kind)} / {plan.unitLabel}</div>
    <div>基本月額: {money(baseAmount)}</div>
    {(kind === 'Block' || kind === 'UniqueUser') && <div>単価: {money(unitPrice)}{kind === 'Block' && ` / ${blockSize} 単位`}</div>}
    {kind === 'Tiered' && <ol>{tiers.map((tier, index) => <li key={index}>
      {tier.upTo == null ? '上限なし' : `累積 ${tier.upTo} まで`}: {money(tier.unitPrice)}</li>)}</ol>}
  </>;
}

export function Catalog() {
  const permissions = usePermissions();
  const [revision, setRevision] = useState(0);
  const refresh = () => setRevision(value => value + 1);
  const result = useData<Service[]>('/services', revision);
  const action = useAction();
  return <>
    <p>提供サービスと料金プラン版を確認できます。公開済みの版は変更できません。</p>
    <ActionNotice action={action} retry={refresh} />
    <Loaded result={result} retry={refresh}>{services => services.length === 0 ? <p>サービスはありません。</p> : services.map(service =>
      <Panel key={service.id} title={`${service.name} (${service.code})`}>
        <p>提供状況: {service.offered ? '提供中' : '提供停止'} / 計測メトリクス: {label(service.metric)}</p>
        <Table caption={`${service.name} の料金プラン版`} headings={['プラン名・版', '状態', '提供開始月', '課金設定', '操作']} count={service.pricePlanVersions.length}>
          {service.pricePlanVersions.map(plan => <tr key={plan.id}><td>{plan.name} v{plan.version}</td>
            <td><Badge state={plan.state} /></td><td>{plan.availableMonth}</td><td><PlanDescription plan={plan} /></td>
            <td>{permissions.admin && plan.state === 'Draft' ? <button type="button" disabled={action.pending} onClick={() =>
              void action.run(`/price-plan-versions/${plan.id}/publish`, {}, '料金プラン版を公開しました。', refresh)
            }>公開<span className="sr-only">: {plan.name} v{plan.version}</span></button> : '—'}</td></tr>)}
        </Table>
        {permissions.admin && <details><summary>新しい料金プラン版を追加</summary>
          <p>公開は翌月以降に適用できます。既存の契約に適用するには明示的に料金変更を予約してください。</p>
          <PlanForm service={service} action={action} refresh={refresh} />
        </details>}
      </Panel>)}</Loaded>
  </>;
}

function TenantMonth({ tenants, initialTenant, onSearch, button }: {
  tenants: Tenant[]; initialTenant: string; onSearch: (tenant: string, month: string) => void; button: string;
}) {
  return <form className="toolbar" onSubmit={event => {
    const get = values(event);
    onSearch(get('tenant'), get('month'));
  }}>
    <TenantSelect tenants={tenants} name="tenant" required defaultValue={initialTenant} />
    <label>対象月<input name="month" type="month" placeholder="YYYY-MM" pattern={MONTH_PATTERN} required defaultValue={tokyoMonth()} /></label>
    <button>{button}</button>
  </form>;
}

function uuid() {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 15) | 64;
  bytes[8] = (bytes[8] & 63) | 128;
  const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

function UsageGenerator({ tenant, services, refresh }: { tenant: Tenant; services: Service[]; refresh: () => void }) {
  const [subscriptionId, setSubscriptionId] = useState('');
  const [previous, setPrevious] = useState<{ key: string; payload: UsageRequest }>();
  const [result, setResult] = useState<UsageBatch>();
  const [invalid, setInvalid] = useState('');
  const action = useAction();
  const subscriptions = (tenant.subscriptions ?? []).filter(subscription =>
    isMetered(services.find(service => service.id === subscription.serviceId)));
  const subscription = subscriptions.find(item => item.id === subscriptionId);
  const hasPages = subscription?.serviceCode === 'DOC' ||
    ['processed_page', 'ProcessedPage'].includes(services.find(service => service.id === subscription?.serviceId)?.metric ?? '');

  function submit(batch: { key: string; payload: UsageRequest }, retry: boolean) {
    setInvalid('');
    setResult(undefined);
    void action.run<UsageBatch>('/dev/usage-batches', batch.payload, retry
      ? '同じ条件とキーで再送しました。新たなバッチは追加されません。' : '利用実績を生成しました。', data => {
      setResult(data); refresh();
    }, { idempotencyKey: batch.key });
  }
  return <Panel title="疑似利用実績の生成">
    <p>日時は日本時間で入力します。1回の生成は同じ契約・同じ月の最大10,000イベントです。開始と終了に同じ日時を指定できます。</p>
    <ActionNotice action={action} />
    {invalid && <p role="alert" className="notice error">{invalid}</p>}
    {subscriptions.length === 0 ? <p>利用実績を生成できる従量制のサービス契約はありません。</p> : <form className="stack" onSubmit={event => {
      const get = values(event);
      const from = get('from');
      const to = get('to');
      const eventCount = Number(get('eventCount'));
      const userCount = Number(get('userCount'));
      if (from > to || from.slice(0, 7) !== to.slice(0, 7) || userCount > eventCount) {
        setInvalid('開始から終了までを同じ月の期間にし、疑似ユーザー数をイベント数以下にしてください。');
        return;
      }
      const jst = (value: string) => `${value.length === 16 ? `${value}:00` : value}+09:00`;
      const batch = {
        key: uuid(),
        payload: {
          subscriptionId, from: jst(from), to: jst(to), seed: Number(get('seed')), eventCount, userCount,
          ...(hasPages ? { pageCount: Number(get('pageCount')) } : {}),
        },
      };
      setPrevious(batch);
      submit(batch, false);
    }}>
      <div className="toolbar">
        <OptionsSelect label="対象サービス契約" required value={subscriptionId} onChange={event => setSubscriptionId(event.target.value)}
          options={subscriptions.map(item => ({ value: item.id, label: `${item.serviceName} (${dateTime(item.startedAt)} 開始)` }))} />
        <label>開始日時<input name="from" type="datetime-local" step="1" required /></label>
        <label>終了日時<input name="to" type="datetime-local" step="1" required /></label>
      </div>
      <div className="toolbar">
        <label>シード値<input name="seed" type="number" min="-2147483648" max="2147483647" step="1" defaultValue="1" required /></label>
        <label>イベント数<input name="eventCount" type="number" min="1" max="10000" step="1" defaultValue="1" required /></label>
        <label>疑似ユーザー数<input name="userCount" type="number" min="1" max="10000" step="1" defaultValue="1" required /></label>
        {hasPages && <label>1イベントあたりのページ数<input name="pageCount" type="number" min="1" step="1" defaultValue="1" required /></label>}
      </div>
      <div className="toolbar"><button disabled={action.pending}>{previous ? '追加生成（新しいキー）' : '利用実績を生成'}</button>
        <button className="secondary" type="button" disabled={!previous || action.pending} onClick={() => {
          if (previous) submit(previous, true);
        }}>前回の条件で再送</button></div>
    </form>}
    {previous && <p>再送では入力中の内容にかかわらず、前回の生成条件を使います。前回のキー: <code>{previous.key}</code></p>}
    {result && <dl className="facts">
      <dt>バッチ ID</dt><dd>{result.id}</dd><dt>イベント数</dt><dd>{result.eventCount}</dd>
      <dt>生成数量</dt><dd>{result.quantity}</dd><dt>疑似ユーザー数</dt><dd>{result.userCount}</dd>
    </dl>}
  </Panel>;
}

export function Usage({ tenantId }: { tenantId: string }) {
  const permissions = usePermissions();
  const [selection, setSelection] = useState({ tenant: tenantId, month: tokyoMonth() });
  const [revision, setRevision] = useState(0);
  const [service, setService] = useState('');
  const tenants = useData<Tenant[]>('/tenants', 0, true);
  const tenant = useData<Tenant>(selection.tenant && permissions.operations ? `/tenants/${selection.tenant}` : null);
  const services = useData<Service[]>(permissions.operations ? '/services' : null);
  const result = useData<UsageSummary>(selection.tenant ? query(`/tenants/${selection.tenant}/usage`, { month: selection.month }) : null, revision);
  const refresh = () => setRevision(value => value + 1);
  return <>
    <Panel title="利用実績の検索">
      <Loaded result={tenants}>{rows => <TenantMonth tenants={rows} initialTenant={tenantId} button="利用実績を検索" onSearch={(tenant, month) => {
        setSelection({ tenant, month }); setService(''); refresh();
      }} />}</Loaded>
    </Panel>
    {selection.tenant && <Panel title={`${selection.month} の利用実績`}>
      <Loaded result={result} retry={refresh}>{summary => {
        const services = [...new Map(summary.lines.map(row => [row.serviceCode ?? row.subscriptionId, row.serviceName ?? row.subscriptionId]))];
        const rows = summary.lines.filter(row => !service || (row.serviceCode ?? row.subscriptionId) === service);
        return <>
          <p>請求月の状態: <Badge state={summary.state} /></p>
          <OptionsSelect label="サービスで絞り込み" empty="すべてのサービス" value={service}
            onChange={event => setService(event.target.value)} options={services.map(([value, name]) => ({ value, label: name }))} />
          <Table caption="月次利用実績" headings={['サービス', 'メトリクス', 'イベント数', '課金に使用する集計数量']} count={rows.length}>
            {rows.map(row => <tr key={row.subscriptionId}><td>{row.serviceName ?? row.serviceCode ?? row.subscriptionId}</td>
              <td>{label(row.metric)}</td><td>{row.eventCount}</td><td>{row.quantity}</td></tr>)}
          </Table>
        </>;
      }}</Loaded>
    </Panel>}
    {permissions.operations && <Loaded result={tenant}>{data =>
      <Loaded result={services}>{catalog => <UsageGenerator key={data.id} tenant={data} services={catalog} refresh={refresh} />}</Loaded>
    }</Loaded>}
  </>;
}

function InvoiceDetails({ invoice }: { invoice: Invoice }) {
  const lines = invoice.lines ?? [];
  return <>
    <dl className="metrics">
      <div><dt>税抜合計</dt><dd>{money(invoice.subtotal)}</dd></div>
      <div><dt>消費税</dt><dd>{money(invoice.tax)}</dd></div>
      <div><dt>税込合計</dt><dd>{money(invoice.total)}</dd></div>
    </dl>
    {(invoice.closedAt || invoice.finalizedAt) && <p>確定日時: {dateTime(invoice.closedAt ?? invoice.finalizedAt)}</p>}
    <Table caption="請求明細" headings={['サービス', '料金プラン版', '集計数量', '課金内訳', '税抜金額']} count={lines.length}>
      {lines.map((line, index) => <tr key={line.subscriptionId ?? index}><td>{line.serviceName}</td>
        <td>{[line.pricePlanName, line.pricePlanVersion != null ? `v${line.pricePlanVersion}` : line.pricePlanVersionId].filter(Boolean).join(' ') || '—'}</td>
        <td>{line.quantity} {line.unitLabel}</td>
        <td>
          {line.method && <div>{label(line.method)}</div>}
          {line.baseAmount != null && <div>基本月額: {money(line.baseAmount)}</div>}
          {line.unitPrice != null && <div>単価: {money(line.unitPrice)}</div>}
          {line.blockSize != null && <div>ブロックサイズ: {line.blockSize} / ブロック数: {line.blockCount ?? '—'}</div>}
          {Boolean(line.tiers?.length) && <ol>{line.tiers?.map((tier, index) =>
            <li key={index}>{tier.upTo == null ? '上限なし' : `累積 ${tier.upTo} まで`}: {tier.quantity} × {money(tier.unitPrice)}
              {tier.amount != null && ` → ${money(tier.amount)}`}</li>)}</ol>}
        </td><td>{money(line.amount)}</td>
      </tr>)}
    </Table>
  </>;
}

export function Billing({ tenantId }: { tenantId: string }) {
  const permissions = usePermissions();
  const [selection, setSelection] = useState({ tenant: tenantId, month: tokyoMonth() });
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [saved, setSaved] = useState<Invoice>();
  const [submitted, setSubmitted] = useState<{ tenant: string; month: string }>();
  const tenants = useData<Tenant[]>('/tenants', 0, true);
  const preview = useData<Invoice>(selection.tenant ? query(`/tenants/${selection.tenant}/billing-preview`, { month: selection.month }) : null, revision);
  const invoices = useData<Invoice[]>(selection.tenant ? list(`/tenants/${selection.tenant}/invoices`, page) : null, revision);
  const action = useAction();
  const refresh = () => setRevision(value => value + 1);
  return <>
    <Panel title="請求の検索">
      <Loaded result={tenants}>{rows => <TenantMonth tenants={rows} initialTenant={tenantId} button="請求プレビューを表示" onSearch={(tenant, month) => {
        setSelection({ tenant, month }); setPage(1); setSaved(undefined); refresh();
      }} />}</Loaded>
    </Panel>
    {selection.tenant && <>
      <Panel title={`${selection.month} の請求プレビュー`}>
        {submitted?.tenant === selection.tenant && submitted.month === selection.month && <ActionNotice action={action} retry={refresh} />}
        {saved?.id && saved.tenantId === selection.tenant && saved.month === selection.month &&
          <p><Link to={`/invoices/${saved.id}`}>確定請求を表示</Link></p>}
        <Loaded result={preview} retry={refresh}>{invoice => <>
          {invoice.state && <p>請求月の状態: <Badge state={invoice.state} /></p>}
          {invoice.state === 'Closed' ? <p>確定時点の金額と明細は確定請求一覧から確認できます。</p> : <>
            <p>暫定額です。確定までは利用実績などにより変動します。</p>
            <InvoiceDetails invoice={invoice} />
          </>}
          {invoice.closeReason && <p>{invoice.closeReason}</p>}
          {permissions.operations && (invoice.canClose === false || invoice.state === 'Closed') && !invoice.closeReason &&
            <p>{invoice.state === 'Closed' ? 'この月は締め済みです。' : 'この月はまだ締めることができません。'}</p>}
          {permissions.operations && invoice.state !== 'Closed' && invoice.canClose === true &&
            <form className="stack" onSubmit={event => {
              event.preventDefault();
              setSubmitted(selection);
              void action.run<Invoice>(`/tenants/${selection.tenant}/billing-periods/${selection.month}/close`, {}, '月次締めを完了しました。', data => {
                setSaved(data); setPage(1); refresh();
              });
            }}>
              <label className="check"><input type="checkbox" required /> 内容を確認し、この月の請求を確定する</label>
              <div><button disabled={action.pending}>月次締めを実行</button></div>
            </form>}
        </>}</Loaded>
      </Panel>
      <Panel title="確定請求一覧"><Loaded result={invoices} retry={refresh}>{rows => <>
        <Table caption="確定請求" headings={['対象月', '税抜合計', '消費税', '税込合計', '確定日時']} count={rows.length}>
          {rows.map(invoice => <tr key={invoice.id ?? invoice.month}>
            <td>{invoice.id ? <Link to={`/invoices/${invoice.id}`}>{invoice.month}</Link> : invoice.month}</td>
            <td>{money(invoice.subtotal)}</td><td>{money(invoice.tax)}</td><td>{money(invoice.total)}</td><td>{dateTime(invoice.closedAt)}</td>
          </tr>)}
        </Table><Pager page={page} count={rows.length} onPage={setPage} />
      </>}</Loaded></Panel>
    </>}
  </>;
}

export function InvoiceDetailPage({ id }: { id: string }) {
  const [revision, setRevision] = useState(0);
  const data = useData<Invoice>(`/invoices/${id}`, revision);
  return <Loaded result={data} retry={() => setRevision(value => value + 1)}>{invoice => <>
    <p><Link to={query('/billing', { tenantId: invoice.tenantId })}>請求一覧へ戻る</Link></p>
    <Panel title={`${invoice.month} の確定請求`}><InvoiceDetails invoice={invoice} /></Panel>
  </>}</Loaded>;
}

type AuditFilters = Partial<Record<'correlationId' | 'actor' | 'startDate' | 'endDate', string>>;

function isAuditDate(value: string) {
  if (value.length !== 10 || !/^\d{4}-\d{2}-\d{2}$/.test(value) || value.startsWith('0000-')) return false;
  const date = new Date(`${value}T00:00:00Z`);
  return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 10) === value;
}

export function Audit() {
  const [filters, setFilters] = useState<AuditFilters>({});
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [inputError, setInputError] = useState<{ field: 'startDate' | 'endDate'; message: string }>();
  const dateHintId = useId();
  const errorId = useId();
  const data = useData<AuditEntry[]>(list('/audit-logs', page, filters), revision);

  function applyFilters(next: AuditFilters) {
    setFilters(next);
    setPage(1);
    setInputError(undefined);
    setRevision(value => value + 1);
  }

  function search(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const startDate = String(form.get('startDate') ?? '');
    const endDate = String(form.get('endDate') ?? '');
    for (const [field, date, dateLabel] of [
      ['startDate', startDate, '開始日'], ['endDate', endDate, '終了日'],
    ] as const) {
      if (date !== '' && !isAuditDate(date)) {
        setInputError({ field, message: `${dateLabel}は YYYY-MM-DD 形式の実在する日付を入力してください。` });
        return;
      }
    }
    if (startDate && endDate && startDate > endDate) {
      setInputError({ field: 'endDate', message: '終了日は開始日以降にしてください。' });
      return;
    }
    applyFilters({
      correlationId: String(form.get('correlationId') ?? ''),
      actor: String(form.get('actor') ?? ''),
      startDate, endDate,
    });
  }

  return <Panel title="操作履歴">
    <p id={dateHintId}>日付は日本時間（JST）の YYYY-MM-DD 形式で入力してください。</p>
    <form className="toolbar" aria-label="監査ログを検索" onSubmit={search} onReset={() => applyFilters({})}>
      <label>相関 ID<input name="correlationId" type="text" /></label>
      <label>操作者<input name="actor" type="text" /></label>
      <label>開始日<input name="startDate" type="text" aria-invalid={inputError?.field === 'startDate'}
        aria-describedby={inputError?.field === 'startDate' ? `${dateHintId} ${errorId}` : dateHintId} /></label>
      <label>終了日<input name="endDate" type="text" aria-invalid={inputError?.field === 'endDate'}
        aria-describedby={inputError?.field === 'endDate' ? `${dateHintId} ${errorId}` : dateHintId} /></label>
      <button type="submit">検索</button>
      <button type="reset" className="secondary">クリア</button>
    </form>
    {inputError && <p id={errorId} className="notice error" role="alert">{inputError.message}</p>}
    <Loaded result={data} retry={() => setRevision(value => value + 1)}>{rows => <>
      {rows.length === 0 ? <div className="empty" role="status">
        <p>該当する監査ログはありません</p>
        <p>失敗した操作は監査ログに残らない場合があります</p>
      </div> : <Table caption="監査ログ" headings={['日時（JST）', '操作者', '対象', '操作', '変更前後', '相関 ID']} count={rows.length}>
        {rows.map(entry => <tr key={entry.id}><td>{dateTime(entry.occurredAt)}</td>
          <td>{entry.actor}</td><td>{entry.entity}<br />{entry.entityId}</td>
          <td>{entry.operation}</td><td><details><summary>変更前後を表示</summary>
            <p>変更前</p><pre>{JSON.stringify(entry.before ?? null, null, 2)}</pre>
            <p>変更後</p><pre>{JSON.stringify(entry.after ?? null, null, 2)}</pre>
          </details></td><td><code>{entry.correlationId ?? '—'}</code></td></tr>)}
      </Table>}
      <Pager page={page} count={rows.length} onPage={setPage} />
    </>}</Loaded>
  </Panel>;
}
