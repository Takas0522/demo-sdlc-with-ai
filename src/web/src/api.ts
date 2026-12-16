import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import type { Session } from './model';

const errorLabels: Record<number, string> = {
  400: '入力内容を確認してください。',
  401: 'セッションがありません。模擬ログインしてください。',
  403: 'この操作を行う権限がありません。',
  404: '対象のデータが見つかりません。',
  409: '状態が変わったか、条件が満たされていません。最新情報を再読み込みして確認してください。',
  500: 'サーバーで問題が発生しました。',
};

type Problem = {
  title?: string; detail?: string; code?: string; correlationId?: string; traceId?: string;
  errors?: Record<string, string[]>; extensions?: { code?: string; correlationId?: string };
};

export class ApiError extends Error {
  constructor(public status: number, public problem: Problem, public correlationId?: string) {
    super(errorLabels[status] || `API リクエストに失敗しました（HTTP ${status}）。`);
  }
}

type Options = { method?: 'POST' | 'PATCH'; body?: object; idempotencyKey?: string; signal?: AbortSignal };
export async function request<T>(path: string, token: string | null, options: Options = {}): Promise<T> {
  const headers = new Headers({ Accept: 'application/json' });
  if (options.body !== undefined) headers.set('Content-Type', 'application/json');
  if (options.method && path !== '/dev/session' && token) headers.set('X-CSRF-Token', token);
  if (options.idempotencyKey) headers.set('Idempotency-Key', options.idempotencyKey);
  const response = await fetch(`/api${path}`, {
    method: options.method, credentials: 'same-origin', headers,
    body: options.body === undefined ? undefined : JSON.stringify(options.body), signal: options.signal,
  });
  if (!response.ok) {
    const problem: Problem = (await response.json().catch(() => null)) ?? {};
    throw new ApiError(response.status, problem, response.headers.get('X-Correlation-ID') ?? undefined);
  }
  if (response.status === 204) return undefined as T;
  const content = await response.text();
  return content ? JSON.parse(content) as T : undefined as T;
}

export const SessionContext = createContext<Session>({ role: null, csrfToken: null });
export const useSession = () => useContext(SessionContext);
export function useApi() {
  const { csrfToken } = useSession();
  return useCallback(<T,>(path: string, options?: Options) => request<T>(path, csrfToken, options), [csrfToken]);
}

export function query(path: string, parameters: Record<string, string | number | undefined> = {}) {
  const [base, search] = path.split('?');
  const values = new URLSearchParams(search);
  for (const [key, value] of Object.entries(parameters)) if (value !== undefined && value !== '') values.set(key, String(value));
  return values.size ? `${base}?${values}` : base;
}

export const PAGE_SIZE = 50;
export const list = (path: string, page = 1, filters: Record<string, string> = {}) => query(path, { ...filters, page, pageSize: PAGE_SIZE });

export async function allPages<T>(api: ReturnType<typeof useApi>, path: string, signal: AbortSignal) {
  const all: T[] = [];
  for (let page = 1; ; page++) {
    const rows = await api<T[]>(list(path, page), { signal });
    all.push(...rows);
    if (rows.length < PAGE_SIZE) return all;
  }
}

export function useData<T>(path: string | null, refresh = 0, all = false) {
  const api = useApi();
  const [result, setResult] = useState<{ path: string; refresh: number; data?: T; error?: unknown }>();
  const current = result?.path === path && result.refresh === refresh ? result : undefined;
  useEffect(() => {
    if (!path) return;
    const abort = new AbortController();
    const pending = all ? allPages(api, path, abort.signal) as Promise<T> : api<T>(path, { signal: abort.signal });
    pending.then(
      data => { if (!abort.signal.aborted) setResult({ path, refresh, data }); },
      error => { if (!abort.signal.aborted) setResult({ path, refresh, error }); },
    );
    return () => abort.abort();
  }, [api, path, refresh, all]);
  return { data: current?.data, error: current?.error, loading: Boolean(path && !current) };
}

export function useAction() {
  const api = useApi();
  const busy = useRef(false);
  const [state, setState] = useState<{ pending: boolean; error?: unknown; message?: string }>({ pending: false });
  async function run<T>(
    path: string, body: object, message: string, onSuccess?: (result: T) => void,
    options: Pick<Options, 'method' | 'idempotencyKey'> = {},
  ) {
    if (busy.current) return;
    busy.current = true;
    setState({ pending: true });
    try {
      const result = await api<T>(path, { method: 'POST', ...options, body });
      setState({ pending: false, message });
      onSuccess?.(result);
    } catch (error) {
      setState({ pending: false, error });
    } finally {
      busy.current = false;
    }
  }
  return { ...state, run };
}
