// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { SessionContext } from './api';
import { Audit } from './billing';
import type { AuditEntry } from './model';

const entry: AuditEntry = {
  id: 'audit-1', occurredAt: '2026-12-16T00:00:00Z', actor: 'テスト操作者', operation: 'updated',
  entity: 'customer', entityId: 'customer-1', correlationId: 'test-correlation',
};
const emptyMessage = '該当する監査ログはありません';
const pageOne = { page: '1', pageSize: '50' };

function renderAudit(respond: (params: URLSearchParams) => Response = () => Response.json([entry])) {
  const fetchMock = vi.fn(async (path: string) => {
    const url = new URL(path, 'http://localhost');
    if (url.pathname !== '/api/audit-logs') throw new Error(`Unexpected request: ${path}`);
    return respond(url.searchParams);
  });
  vi.stubGlobal('fetch', fetchMock);
  render(<SessionContext.Provider value={{ role: 'Admin', csrfToken: 'test-token' }}>
    <Audit />
  </SessionContext.Provider>);
  return fetchMock;
}

function requests(fetchMock: ReturnType<typeof renderAudit>) {
  return fetchMock.mock.calls.map(([path]) => Object.fromEntries(new URL(path, 'http://localhost').searchParams));
}

function edit(name: string, value: string) {
  fireEvent.change(screen.getByRole('textbox', { name }), { target: { value } });
}

function click(name: string) {
  fireEvent.click(screen.getByRole('button', { name }));
}

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

test.each([
  ['2026/12/16', '', '開始日は YYYY-MM-DD 形式の実在する日付を入力してください。'],
  ['', '2026-02-30', '終了日は YYYY-MM-DD 形式の実在する日付を入力してください。'],
  ['2026-12-17', '2026-12-16', '終了日は開始日以降にしてください。'],
])('does not request or replace the applied results for invalid dates (%s, %s)', async (startDate, endDate, message) => {
  const fetchMock = renderAudit(params => Response.json([{ ...entry, correlationId: params.get('actor') ?? entry.correlationId }]));
  await screen.findByText(entry.correlationId);
  edit('操作者', '検索済みの結果');
  click('検索');
  await screen.findByText('検索済みの結果');

  edit('操作者', '未適用の条件');
  edit('開始日', startDate);
  edit('終了日', endDate);
  click('検索');

  expect(screen.getByRole('alert').textContent).toBe(message);
  expect(screen.getByText('検索済みの結果')).toBeTruthy();
  expect(screen.queryByText(emptyMessage)).toBeNull();
  expect(requests(fetchMock)).toEqual([pageOne, { ...pageOne, actor: '検索済みの結果' }]);
});

test('applies exact filters on page one, keeps them while paging, and clears back to the unfiltered first page', async () => {
  const fetchMock = renderAudit(params => {
    const page = params.get('page');
    const marker = `${params.has('actor') ? '検索結果' : '未絞り込み'} ${page}`;
    return Response.json(Array.from({ length: page === '1' ? 50 : 1 }, (_, index) => ({
      ...entry, id: `audit-${index}`, correlationId: index === 0 ? marker : `test-correlation-${index}`,
    })));
  });
  await screen.findByText('未絞り込み 1');
  click('次のページ');
  await screen.findByText('未絞り込み 2');

  const filters = { correlationId: 'request+case/1', actor: ' テスト 操作者 ', startDate: '2024-02-29', endDate: '2024-02-29' };
  edit('相関 ID', filters.correlationId);
  edit('操作者', filters.actor);
  edit('開始日', filters.startDate);
  edit('終了日', filters.endDate);
  expect(requests(fetchMock)).toHaveLength(2);
  click('検索');
  await screen.findByText('検索結果 1');

  edit('操作者', '未適用の条件');
  click('次のページ');
  await screen.findByText('検索結果 2');
  click('クリア');
  await screen.findByText('未絞り込み 1');

  expect(requests(fetchMock)).toEqual([
    pageOne, { ...pageOne, page: '2' }, { ...pageOne, ...filters }, { ...pageOne, ...filters, page: '2' }, pageOne,
  ]);
  expect(screen.getAllByRole<HTMLInputElement>('textbox').map(input => input.value)).toEqual(['', '', '', '']);
});

test('omits blank dates and reloads for repeated searches or clear on an already unfiltered page', async () => {
  let response = 0;
  const fetchMock = renderAudit(() => Response.json([{ ...entry, correlationId: `test-correlation-${++response}` }]));
  await screen.findByText('test-correlation-1');
  edit('終了日', '2026-12-16');
  click('検索');
  await screen.findByText('test-correlation-2');
  click('検索');
  await screen.findByText('test-correlation-3');

  edit('終了日', '');
  click('検索');
  await screen.findByText('test-correlation-4');
  click('クリア');
  await screen.findByText('test-correlation-5');

  const filtered = { ...pageOne, endDate: '2026-12-16' };
  expect(requests(fetchMock)).toEqual([pageOne, filtered, filtered, pageOne, pageOne]);
  expect(screen.queryByRole('alert')).toBeNull();
});

test('distinguishes no matches from an API failure', async () => {
  renderAudit(params => {
    const actor = params.get('actor');
    if (actor === 'not-found') return Response.json([]);
    if (actor === 'error') return Response.json({ code: 'audit_test_error' }, { status: 500 });
    return Response.json([entry]);
  });
  await screen.findByText(entry.correlationId);
  edit('操作者', 'not-found');
  click('検索');
  expect(await screen.findByText(emptyMessage)).toBeTruthy();
  expect(screen.getByText('失敗した操作は監査ログに残らない場合があります')).toBeTruthy();
  expect(screen.queryByRole('alert')).toBeNull();

  edit('操作者', 'error');
  click('検索');
  expect((await screen.findByRole('alert')).textContent).toContain('audit_test_error');
  expect(screen.queryByText(emptyMessage)).toBeNull();
});
