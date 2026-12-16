CREATE TABLE customers (
    id TEXT PRIMARY KEY NOT NULL, code TEXT NOT NULL UNIQUE, name TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE tenants (
    id TEXT PRIMARY KEY NOT NULL, customer_id TEXT NOT NULL REFERENCES customers(id),
    code TEXT NOT NULL UNIQUE, name TEXT NOT NULL, state TEXT NOT NULL CHECK (state IN ('Provisioned','Active','Suspended')),
    version INTEGER NOT NULL DEFAULT 1, UNIQUE (id, customer_id)
);
CREATE TABLE tenant_state_history (
    tenant_id TEXT NOT NULL REFERENCES tenants(id), state TEXT NOT NULL CHECK (state IN ('Provisioned','Active','Suspended')),
    started_at TEXT NOT NULL, ended_at TEXT CHECK (ended_at >= started_at)
);
CREATE UNIQUE INDEX one_open_tenant_state ON tenant_state_history(tenant_id) WHERE ended_at IS NULL;
CREATE INDEX tenant_state_period ON tenant_state_history(tenant_id, started_at);
CREATE TRIGGER tenant_state_overlap_insert BEFORE INSERT ON tenant_state_history
WHEN NEW.ended_at IS NULL OR NEW.ended_at > NEW.started_at
BEGIN
    SELECT RAISE(ABORT, 'tenant_state_overlap') WHERE EXISTS (
        SELECT 1 FROM tenant_state_history h WHERE h.tenant_id = NEW.tenant_id
        AND (NEW.ended_at IS NULL OR h.started_at < NEW.ended_at)
        AND (h.ended_at IS NULL OR (h.ended_at > NEW.started_at AND h.ended_at > h.started_at))
    );
END;
CREATE TRIGGER tenant_state_overlap_update BEFORE UPDATE ON tenant_state_history
WHEN NEW.ended_at IS NULL OR NEW.ended_at > NEW.started_at
BEGIN
    SELECT RAISE(ABORT, 'tenant_state_overlap') WHERE EXISTS (
        SELECT 1 FROM tenant_state_history h WHERE h.tenant_id = NEW.tenant_id AND h.rowid <> OLD.rowid
        AND (NEW.ended_at IS NULL OR h.started_at < NEW.ended_at)
        AND (h.ended_at IS NULL OR (h.ended_at > NEW.started_at AND h.ended_at > h.started_at))
    );
END;
CREATE TABLE tenant_administrators (
    id TEXT PRIMARY KEY NOT NULL, tenant_id TEXT NOT NULL REFERENCES tenants(id),
    name TEXT NOT NULL, email TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1))
);
CREATE UNIQUE INDEX active_tenant_admin_email ON tenant_administrators(tenant_id, lower(email)) WHERE active;
CREATE TABLE services (
    id TEXT PRIMARY KEY NOT NULL, code TEXT NOT NULL UNIQUE, name TEXT NOT NULL,
    metric TEXT CHECK (metric IN ('workflow_execution','active_user','processed_page')),
    offered INTEGER NOT NULL DEFAULT 1 CHECK (offered IN (0,1))
);
CREATE TABLE price_plan_versions (
    id TEXT PRIMARY KEY NOT NULL, service_id TEXT NOT NULL REFERENCES services(id),
    version INTEGER NOT NULL CHECK (version > 0), state TEXT NOT NULL CHECK (state IN ('Draft','Published')),
    available_month TEXT NOT NULL CHECK (substr(available_month, 9) = '01'),
    definition TEXT NOT NULL CHECK (json_valid(definition)), name TEXT NOT NULL, unit_label TEXT NOT NULL,
    UNIQUE (service_id, version), UNIQUE (id, service_id)
);
CREATE TRIGGER immutable_published_plan_update BEFORE UPDATE ON price_plan_versions WHEN OLD.state = 'Published'
BEGIN SELECT RAISE(ABORT, 'Published price plan is immutable'); END;
CREATE TRIGGER immutable_published_plan_delete BEFORE DELETE ON price_plan_versions WHEN OLD.state = 'Published'
BEGIN SELECT RAISE(ABORT, 'Published price plan is immutable'); END;
CREATE TABLE sales_orders (
    id TEXT PRIMARY KEY NOT NULL, customer_id TEXT NOT NULL REFERENCES customers(id), tenant_id TEXT,
    number TEXT NOT NULL UNIQUE, state TEXT NOT NULL CHECK (state IN ('Draft','Confirmed','Fulfilled','Cancelled')),
    version INTEGER NOT NULL DEFAULT 1, FOREIGN KEY (tenant_id, customer_id) REFERENCES tenants(id, customer_id),
    UNIQUE (id, tenant_id)
);
CREATE TABLE sales_order_lines (
    id TEXT PRIMARY KEY NOT NULL, order_id TEXT NOT NULL REFERENCES sales_orders(id), service_id TEXT NOT NULL REFERENCES services(id),
    price_plan_version_id TEXT NOT NULL, desired_start TEXT NOT NULL,
    FOREIGN KEY (price_plan_version_id, service_id) REFERENCES price_plan_versions(id, service_id),
    UNIQUE (order_id, service_id), UNIQUE (id, service_id)
);
CREATE TABLE subscriptions (
    id TEXT PRIMARY KEY NOT NULL, tenant_id TEXT NOT NULL REFERENCES tenants(id), order_line_id TEXT NOT NULL UNIQUE,
    service_id TEXT NOT NULL REFERENCES services(id), started_at TEXT NOT NULL, ends_at TEXT CHECK (ends_at > started_at),
    version INTEGER NOT NULL DEFAULT 1, FOREIGN KEY (order_line_id, service_id) REFERENCES sales_order_lines(id, service_id)
);
CREATE INDEX subscriptions_by_tenant_service ON subscriptions(tenant_id, service_id, started_at);
CREATE TRIGGER subscription_integrity BEFORE INSERT ON subscriptions
BEGIN
    SELECT RAISE(ABORT, 'subscription_order_integrity') WHERE NOT EXISTS (
        SELECT 1 FROM sales_order_lines l JOIN sales_orders o ON o.id = l.order_id
        WHERE l.id = NEW.order_line_id AND o.tenant_id = NEW.tenant_id AND o.state IN ('Confirmed','Fulfilled')
    );
    SELECT RAISE(ABORT, 'subscription_overlap') WHERE EXISTS (
        SELECT 1 FROM subscriptions s WHERE s.tenant_id = NEW.tenant_id AND s.service_id = NEW.service_id
        AND (NEW.ends_at IS NULL OR s.started_at < NEW.ends_at) AND (s.ends_at IS NULL OR NEW.started_at < s.ends_at)
    );
END;
CREATE TRIGGER subscription_order_update BEFORE UPDATE OF tenant_id, order_line_id ON subscriptions
BEGIN
    SELECT RAISE(ABORT, 'subscription_order_integrity') WHERE NOT EXISTS (
        SELECT 1 FROM sales_order_lines l JOIN sales_orders o ON o.id = l.order_id
        WHERE l.id = NEW.order_line_id AND o.tenant_id = NEW.tenant_id AND o.state IN ('Confirmed','Fulfilled')
    );
END;
CREATE TRIGGER subscription_overlap_update BEFORE UPDATE OF tenant_id, service_id, started_at, ends_at ON subscriptions
BEGIN
    SELECT RAISE(ABORT, 'subscription_overlap') WHERE EXISTS (
        SELECT 1 FROM subscriptions s WHERE s.tenant_id = NEW.tenant_id AND s.service_id = NEW.service_id AND s.id <> OLD.id
        AND (NEW.ends_at IS NULL OR s.started_at < NEW.ends_at) AND (s.ends_at IS NULL OR NEW.started_at < s.ends_at)
    );
END;
CREATE TABLE subscription_price_assignments (
    subscription_id TEXT NOT NULL REFERENCES subscriptions(id), price_plan_version_id TEXT NOT NULL REFERENCES price_plan_versions(id),
    starts_at TEXT NOT NULL, ends_at TEXT CHECK (ends_at > starts_at), PRIMARY KEY (subscription_id, starts_at)
);
CREATE TRIGGER assignment_integrity BEFORE INSERT ON subscription_price_assignments
BEGIN
    SELECT RAISE(ABORT, 'assignment_plan_integrity') WHERE NOT EXISTS (
        SELECT 1 FROM subscriptions s JOIN price_plan_versions p ON p.service_id = s.service_id
        WHERE s.id = NEW.subscription_id AND p.id = NEW.price_plan_version_id AND p.state = 'Published'
    );
    SELECT RAISE(ABORT, 'assignment_overlap') WHERE EXISTS (
        SELECT 1 FROM subscription_price_assignments p WHERE p.subscription_id = NEW.subscription_id
        AND (NEW.ends_at IS NULL OR p.starts_at < NEW.ends_at) AND (p.ends_at IS NULL OR NEW.starts_at < p.ends_at)
    );
END;
CREATE TRIGGER assignment_plan_update BEFORE UPDATE OF subscription_id, price_plan_version_id ON subscription_price_assignments
BEGIN
    SELECT RAISE(ABORT, 'assignment_plan_integrity') WHERE NOT EXISTS (
        SELECT 1 FROM subscriptions s JOIN price_plan_versions p ON p.service_id = s.service_id
        WHERE s.id = NEW.subscription_id AND p.id = NEW.price_plan_version_id AND p.state = 'Published'
    );
END;
CREATE TRIGGER assignment_overlap_update BEFORE UPDATE OF subscription_id, starts_at, ends_at ON subscription_price_assignments
BEGIN
    SELECT RAISE(ABORT, 'assignment_overlap') WHERE EXISTS (
        SELECT 1 FROM subscription_price_assignments p WHERE p.subscription_id = NEW.subscription_id AND p.rowid <> OLD.rowid
        AND (NEW.ends_at IS NULL OR p.starts_at < NEW.ends_at) AND (p.ends_at IS NULL OR NEW.starts_at < p.ends_at)
    );
END;
CREATE TABLE usage_generation_batches (
    id TEXT PRIMARY KEY NOT NULL, subscription_id TEXT NOT NULL REFERENCES subscriptions(id),
    idempotency_key TEXT NOT NULL UNIQUE, request_hash TEXT NOT NULL,
    conditions TEXT NOT NULL CHECK (json_valid(conditions)), result TEXT NOT NULL CHECK (json_valid(result)),
    UNIQUE (id, subscription_id)
);
CREATE TABLE usage_events (
    id TEXT PRIMARY KEY NOT NULL, batch_id TEXT NOT NULL, subscription_id TEXT NOT NULL REFERENCES subscriptions(id),
    external_id TEXT NOT NULL, occurred_at TEXT NOT NULL,
    metric TEXT NOT NULL CHECK (metric IN ('workflow_execution','active_user','processed_page')),
    quantity INTEGER NOT NULL CHECK (quantity > 0), user_id TEXT,
    CHECK ((metric = 'active_user') = (user_id IS NOT NULL)), CHECK (metric = 'processed_page' OR quantity = 1),
    FOREIGN KEY (batch_id, subscription_id) REFERENCES usage_generation_batches(id, subscription_id),
    UNIQUE (subscription_id, external_id)
);
CREATE INDEX usage_events_by_period ON usage_events(subscription_id, occurred_at);
CREATE TABLE billing_periods (
    tenant_id TEXT NOT NULL REFERENCES tenants(id), month TEXT NOT NULL CHECK (substr(month, 9) = '01'),
    state TEXT NOT NULL CHECK (state IN ('Open','Closed')), PRIMARY KEY (tenant_id, month)
);
CREATE TABLE invoices (
    id TEXT PRIMARY KEY NOT NULL, tenant_id TEXT NOT NULL, month TEXT NOT NULL,
    subtotal INTEGER NOT NULL CHECK (subtotal >= 0), tax INTEGER NOT NULL CHECK (tax >= 0),
    total INTEGER NOT NULL CHECK (total = subtotal + tax), closed_at TEXT NOT NULL,
    tax_rate TEXT NOT NULL DEFAULT '0.10' CHECK (tax_rate = '0.10'),
    FOREIGN KEY (tenant_id, month) REFERENCES billing_periods(tenant_id, month), UNIQUE (tenant_id, month)
);
CREATE TABLE invoice_lines (
    id TEXT PRIMARY KEY NOT NULL, invoice_id TEXT NOT NULL REFERENCES invoices(id),
    subscription_id TEXT NOT NULL REFERENCES subscriptions(id), price_plan_version_id TEXT NOT NULL REFERENCES price_plan_versions(id),
    snapshot TEXT NOT NULL CHECK (json_valid(snapshot)), UNIQUE (invoice_id, subscription_id)
);
CREATE TRIGGER immutable_usage_update BEFORE UPDATE ON usage_events
BEGIN SELECT RAISE(ABORT, 'Billing history is immutable'); END;
CREATE TRIGGER immutable_usage_delete BEFORE DELETE ON usage_events
BEGIN SELECT RAISE(ABORT, 'Billing history is immutable'); END;
CREATE TRIGGER immutable_invoice_update BEFORE UPDATE ON invoices
BEGIN SELECT RAISE(ABORT, 'Billing history is immutable'); END;
CREATE TRIGGER immutable_invoice_delete BEFORE DELETE ON invoices
BEGIN SELECT RAISE(ABORT, 'Billing history is immutable'); END;
CREATE TRIGGER immutable_invoice_line_update BEFORE UPDATE ON invoice_lines
BEGIN SELECT RAISE(ABORT, 'Billing history is immutable'); END;
CREATE TRIGGER immutable_invoice_line_delete BEFORE DELETE ON invoice_lines
BEGIN SELECT RAISE(ABORT, 'Billing history is immutable'); END;
CREATE TABLE audit_logs (
    id TEXT PRIMARY KEY NOT NULL, actor TEXT NOT NULL, operation TEXT NOT NULL, entity TEXT NOT NULL, entity_id TEXT NOT NULL,
    occurred_at TEXT NOT NULL, before_data TEXT, after_data TEXT, correlation_id TEXT NOT NULL
);
CREATE INDEX audit_logs_recent ON audit_logs(occurred_at DESC, id);
