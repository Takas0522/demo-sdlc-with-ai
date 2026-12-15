import { useId } from 'react';
import type { FormEvent, ReactNode, SelectHTMLAttributes } from 'react';
import { ApiError, PAGE_SIZE, useSession } from './api';
import type { Decimal, Service, Tenant } from './model';

export const statusLabels: Record<string, string> = {
  Draft: '下書き', Confirmed: '確定済み', Cancelled: '取消済み', Fulfilled: '完了',
  Provisioned: '作成済み（未アクティベーション）', Active: '有効', Suspended: '停止中',
  Ended: '終了済み', Published: '公開済み', Open: '未締め', Closed: '締め済み',
  Fixed: '月額固定', Tiered: '段階従量', UniqueUser: '月間ユニーク利用者', Block: 'ブロック従量',
  workflow_execution: 'ワークフロー実行', active_user: 'ユニーク利用者', processed_page: '処理ページ',
  WorkflowExecution: 'ワークフロー実行', ActiveUser: 'ユニーク利用者', ProcessedPage: '処理ページ', None: 'なし',
};
export const label = (value?: string | null) => value ? statusLabels[value] ?? value : '—';
export const money = (value?: Decimal | null) => {
  if (value == null) return '—';
  const [whole, fraction] = String(value).split('.');
  return `${whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',')}${fraction === undefined ? '' : `.${fraction}`} 円`;
};
export const dateTime = (value?: string | null) => {
  if (!value) return '—';
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : new Intl.DateTimeFormat('ja-JP', {
    dateStyle: 'medium', timeStyle: 'medium', timeZone: 'Asia/Tokyo',
  }).format(date);
};
export function tokyoMonth(date = new Date()) {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit' }).format(date);
}
export const dateInput = (date: string) => date.slice(0, 10);
export const isMetered = (service?: Service) => Boolean(service?.metric && service.metric.toLowerCase() !== 'none');

export function usePermissions() {
  const { role } = useSession();
  return { sales: role === 'Sales' || role === 'Admin', operations: role === 'Operations' || role === 'Admin', admin: role === 'Admin' };
}

export function navigate(path: string) { location.hash = `#${path}`; }
export function Link({ to, children }: { to: string; children: ReactNode }) { return <a href={`#${to}`}>{children}</a>; }
export function Badge({ state }: { state?: string }) { return <span className="badge" data-state={state}>{label(state)}</span>; }
export function SearchLink({ path, name, value, children }: { path: string; name: string; value: string; children: ReactNode }) {
  return <Link to={`${path}?${new URLSearchParams({ [name]: value })}`}>{children}</Link>;
}

export function ErrorNotice({ error, retry }: { error: unknown; retry?: () => void }) {
  if (!error) return null;
  const apiError = error instanceof ApiError ? error : undefined;
  const problem = apiError?.problem;
  const corr = problem?.correlationId ?? problem?.extensions?.correlationId ?? apiError?.correlationId ?? problem?.traceId;
  const code = problem?.code ?? problem?.extensions?.code;
  return <div className="notice error" role="alert">
    <strong>{apiError?.message ?? '通信に失敗しました。接続を確認して、もう一度お試しください。'}</strong>
    {(problem?.detail || problem?.title) && <p>{problem.detail ?? problem.title}</p>}
    {problem?.errors && <ul>{Object.entries(problem.errors).flatMap(([field, messages]) =>
      (Array.isArray(messages) ? messages : [messages]).map((message, index) => <li key={`${field}-${index}`}>{field}: {message}</li>))}</ul>}
    {code && <p>エラーコード: <code>{code}</code></p>}
    {corr && <p>相関 ID: <code>{corr}</code></p>}
    {retry && <button type="button" className="secondary" onClick={retry}>再読み込み</button>}
  </div>;
}

export function ActionNotice({ action, retry }: { action: { error?: unknown; message?: string }; retry?: () => void }) {
  return <><ErrorNotice error={action.error} retry={action.error instanceof ApiError && action.error.status === 409 ? retry : undefined} />
    <div role="status">{action.message && <p className="notice success">{action.message}</p>}</div></>;
}

export function Loaded<T>({ result, children, retry }: {
  result: { data?: T; loading: boolean; error?: unknown }; children: (data: T) => ReactNode; retry?: () => void;
}) {
  if (result.loading) return <p role="status">読み込み中…</p>;
  if (result.error) return <ErrorNotice error={result.error} retry={retry} />;
  return result.data === undefined ? null : children(result.data);
}

export function Panel({ title, children }: { title: string; children: ReactNode }) {
  const id = useId();
  return <section className="panel" aria-labelledby={id}><h2 id={id}>{title}</h2>{children}</section>;
}

export function Table({ caption, headings, children, count }: {
  caption: string; headings: string[]; children: ReactNode; count: number;
}) {
  if (!count) return <p className="empty">{caption}はありません。</p>;
  return <div className="table-scroll" tabIndex={0} role="region" aria-label={caption}><table>
    <caption className="sr-only">{caption}</caption><thead><tr>{headings.map(heading => <th key={heading} scope="col">{heading}</th>)}</tr></thead>
    <tbody>{children}</tbody>
  </table></div>;
}

export function Pager({ page, count, onPage }: { page: number; count: number; onPage: (page: number) => void }) {
  return <nav className="toolbar pager" aria-label="ページ移動">
    <button className="secondary" type="button" disabled={page === 1} onClick={() => onPage(page - 1)}>前のページ</button>
    <span>{page} ページ</span>
    <button className="secondary" type="button" disabled={count < PAGE_SIZE} onClick={() => onPage(page + 1)}>次のページ</button>
  </nav>;
}

export function OptionsSelect({ label: text, options, empty = '選択してください', ...props }: SelectHTMLAttributes<HTMLSelectElement> & {
  label: string; options: { value: string; label: string }[]; empty?: string;
}) {
  return <label>{text}<select {...props}><option value="">{empty}</option>
    {options.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}
  </select></label>;
}

export function TenantSelect({ tenants, ...props }: SelectHTMLAttributes<HTMLSelectElement> & { tenants: Tenant[] }) {
  return <OptionsSelect {...props} label="テナント" options={tenants.map(tenant => ({ value: tenant.id, label: `${tenant.name} (${tenant.code})` }))} />;
}

export function values(event: FormEvent<HTMLFormElement>) {
  event.preventDefault();
  const form = new FormData(event.currentTarget);
  return (key: string) => String(form.get(key) ?? '').trim();
}

export function RefName({ id, items }: { id?: string | null; items?: { id: string; name: string }[] }) {
  return id ? items?.find(item => item.id === id)?.name ?? id : '未指定';
}
