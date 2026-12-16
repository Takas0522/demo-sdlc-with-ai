export type Role = 'Sales' | 'Operations' | 'Admin';
export type Session = { role: Role | null; csrfToken: string | null };
export type Customer = { id: string; code: string; name: string; version: number; tenants?: Tenant[]; orders?: Order[] };
export type Tenant = {
  id: string; customerId: string; code: string; name: string; state: string; version: number;
  administrators?: Administrator[]; subscriptions?: Subscription[];
};
export type Administrator = { id: string; name: string; email: string; active: boolean };
export type Subscription = {
  id: string; serviceId: string; serviceCode: string; serviceName: string; state: string;
  startedAt: string; endsAt?: string | null;
};
export type BlockingReason = string | { code: string; message: string };
export type Order = {
  id: string; customerId: string; customerName?: string; tenantId: string | null; tenantName?: string;
  number: string; state: string; version: number; lines: OrderLine[];
};
export type OrderLine = {
  id: string; serviceId: string; pricePlanVersionId: string; desiredStart: string;
  subscriptionId: string | null; blockingReasons: BlockingReason[];
};
export type Dashboard = { pendingOrders: number; unprovisioned: number; missingAdministrators: number; awaitingActivation: number; orders: Order[] };
export type Service = { id: string; code: string; name: string; metric: string | null; offered: boolean; pricePlanVersions: Plan[] };
export type PlanKind = 'Fixed' | 'Tiered' | 'UniqueUser' | 'Block';
export type Decimal = string | number;
export type Tier = { upTo: number | null; unitPrice: Decimal };
export type PlanDefinition = { kind: PlanKind; baseAmount: Decimal; unitPrice: Decimal; blockSize: number | null; tiers: Tier[] };
export type Plan = { id: string; version: number; state: string; availableMonth: string; name: string; unitLabel: string; definition: PlanDefinition };
export type Invoice = {
  id?: string; month: string; tenantId: string; subtotal: Decimal; tax: Decimal; total: Decimal;
  lines: InvoiceLine[]; closedAt?: string; finalizedAt?: string; canClose?: boolean; closeReason?: string | null; state?: string;
};
export type InvoiceLine = {
  subscriptionId?: string; serviceName: string; pricePlanName?: string;
  pricePlanVersion?: string | number; pricePlanVersionId?: string; method?: PlanKind; unitLabel?: string;
  quantity: number; amount: Decimal; baseAmount?: Decimal; usageAmount?: Decimal; unitPrice?: Decimal;
  blockSize?: number; blockCount?: number; tiers?: { upTo?: number | null; quantity: number; unitPrice: Decimal; amount?: Decimal }[];
};
export type UsageRequest = {
  subscriptionId: string; from: string; to: string; seed: number; eventCount: number; userCount: number; pageCount?: number;
};
export type UsageBatch = { id: string; eventCount: number; quantity: number; userCount: number };
export type UsageRow = {
  subscriptionId: string; serviceName?: string; serviceCode?: string; metric?: string;
  eventCount: number; quantity: number; userCount?: number; distinctUserCount?: number;
};
export type UsageSummary = { tenantId: string; month: string; state: string; lines: UsageRow[] };
export type AuditEntry = {
  id: string; occurredAt: string; actor: string; operation: string;
  entity: string; entityId: string; before?: unknown; after?: unknown; correlationId: string;
};
