// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { SessionContext } from './api';
import { Billing } from './billing';
import type { Invoice, Role, Tenant } from './model';

const tenant: Tenant = { id: 'tenant-1', customerId: 'customer-1', code: 'test-tenant', name: '検証テナント', state: 'Active', version: 1 };
const closeButton = '月次締めを実行';

function renderBilling(role: Role, preview: Pick<Invoice, 'state' | 'canClose' | 'closeReason'>) {
  const fetchMock = vi.fn(async (path: string, init?: RequestInit) => {
    const url = new URL(path, 'http://localhost');
    switch (url.pathname) {
      case '/api/tenants':
        return Response.json([tenant]);
      case `/api/tenants/${tenant.id}/invoices`:
        return Response.json([]);
      case `/api/tenants/${tenant.id}/billing-preview`:
        return Response.json({
          tenantId: tenant.id, month: url.searchParams.get('month'), subtotal: 12000, tax: 1200, total: 13200,
          lines: [], ...preview,
        });
      default:
        if (init?.method === 'POST' && url.pathname.endsWith('/close')) {
          return Response.json({ code: 'version_conflict', correlationId: 'billing-test' }, { status: 409 });
        }
        throw new Error(`Unexpected request: ${init?.method ?? 'GET'} ${path}`);
    }
  });
  vi.stubGlobal('fetch', fetchMock);
  render(<SessionContext.Provider value={{ role, csrfToken: 'test-token' }}>
    <Billing tenantId={tenant.id} />
  </SessionContext.Provider>);
  return fetchMock;
}

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

test('allows Sales to review a closable preview but does not show the close action', async () => {
  renderBilling('Sales', { state: 'Open', canClose: true });

  expect(await screen.findByText('13,200 円')).toBeTruthy();
  expect(screen.queryByRole('button', { name: closeButton })).toBeNull();
});

test('explains why Operations cannot close an open month', async () => {
  const closeReason = '対象月が終了していません。';
  renderBilling('Operations', { state: 'Open', canClose: false, closeReason });

  expect(await screen.findByText(closeReason)).toBeTruthy();
  expect(screen.queryByRole('button', { name: closeButton })).toBeNull();
});

test('directs Operations to finalized invoices instead of offering to close an already closed month', async () => {
  renderBilling('Operations', { state: 'Closed', canClose: false });

  expect(await screen.findByText('確定時点の金額と明細は確定請求一覧から確認できます。')).toBeTruthy();
  expect(screen.queryByRole('button', { name: closeButton })).toBeNull();
});

test('shows a conflict and reloads the preview without retrying the close', async () => {
  const fetchMock = renderBilling('Operations', { state: 'Open', canClose: true });
  const close = await screen.findByRole('button', { name: closeButton });
  fireEvent.click(screen.getByRole('checkbox', { name: '内容を確認し、この月の請求を確定する' }));
  fireEvent.click(close);

  const alert = await screen.findByRole('alert');
  expect(alert.textContent).toContain('version_conflict');
  expect(alert.textContent).toContain('billing-test');
  fireEvent.click(within(alert).getByRole('button', { name: '再読み込み' }));

  expect(await screen.findByText('13,200 円')).toBeTruthy();
  expect(fetchMock.mock.calls.filter(([path]) => path.includes('/billing-preview?'))).toHaveLength(2);
  expect(fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1);
});
