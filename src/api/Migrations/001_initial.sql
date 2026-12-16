CREATE EXTENSION IF NOT EXISTS btree_gist;

CREATE TABLE customers (
    id uuid PRIMARY KEY,
    code text NOT NULL UNIQUE,
    name text NOT NULL,
    version integer NOT NULL DEFAULT 1
);
CREATE TABLE tenants (
    id uuid PRIMARY KEY,
    customer_id uuid NOT NULL REFERENCES customers(id),
    code text NOT NULL UNIQUE,
    name text NOT NULL,
    state text NOT NULL CHECK (state IN ('Provisioned','Active','Suspended')),
    version integer NOT NULL DEFAULT 1,
    UNIQUE (id, customer_id)
);
CREATE TABLE tenant_state_history (
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    state text NOT NULL CHECK (state IN ('Provisioned','Active','Suspended')),
    started_at timestamptz NOT NULL,
    ended_at timestamptz CHECK (ended_at >= started_at),
    EXCLUDE USING gist (tenant_id WITH =, tstzrange(started_at, ended_at, '[)') WITH &&)
);
CREATE UNIQUE INDEX one_open_tenant_state ON tenant_state_history(tenant_id) WHERE ended_at IS NULL;
CREATE TABLE tenant_administrators (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    name text NOT NULL,
    email text NOT NULL,
    active boolean NOT NULL DEFAULT true
);
CREATE UNIQUE INDEX active_tenant_admin_email ON tenant_administrators(tenant_id, lower(email)) WHERE active;
CREATE TABLE services (
    id uuid PRIMARY KEY,
    code text NOT NULL UNIQUE,
    name text NOT NULL,
    metric text CHECK (metric IN ('workflow_execution','active_user','processed_page')),
    offered boolean NOT NULL DEFAULT true
);
CREATE TABLE price_plan_versions (
    id uuid PRIMARY KEY,
    service_id uuid NOT NULL REFERENCES services(id),
    version integer NOT NULL CHECK (version > 0),
    state text NOT NULL CHECK (state IN ('Draft','Published')),
    available_month date NOT NULL CHECK (extract(day FROM available_month) = 1),
    definition jsonb NOT NULL,
    name text NOT NULL,
    unit_label text NOT NULL,
    UNIQUE (service_id, version),
    UNIQUE (id, service_id)
);
CREATE FUNCTION keep_published_plan() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.state = 'Published' THEN
        RAISE EXCEPTION 'Published price plan is immutable' USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER immutable_published_plan BEFORE UPDATE OR DELETE ON price_plan_versions
    FOR EACH ROW EXECUTE FUNCTION keep_published_plan();

CREATE TABLE sales_orders (
    id uuid PRIMARY KEY,
    customer_id uuid NOT NULL REFERENCES customers(id),
    tenant_id uuid,
    number text NOT NULL UNIQUE,
    state text NOT NULL CHECK (state IN ('Draft','Confirmed','Fulfilled','Cancelled')),
    version integer NOT NULL DEFAULT 1,
    FOREIGN KEY (tenant_id, customer_id) REFERENCES tenants(id, customer_id),
    UNIQUE (id, tenant_id)
);
CREATE TABLE sales_order_lines (
    id uuid PRIMARY KEY,
    order_id uuid NOT NULL REFERENCES sales_orders(id),
    service_id uuid NOT NULL REFERENCES services(id),
    price_plan_version_id uuid NOT NULL,
    desired_start date NOT NULL,
    FOREIGN KEY (price_plan_version_id, service_id) REFERENCES price_plan_versions(id, service_id),
    UNIQUE (order_id, service_id),
    UNIQUE (id, service_id)
);
CREATE TABLE subscriptions (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    order_line_id uuid NOT NULL UNIQUE,
    service_id uuid NOT NULL REFERENCES services(id),
    started_at timestamptz NOT NULL,
    ends_at timestamptz CHECK (ends_at > started_at),
    version integer NOT NULL DEFAULT 1,
    FOREIGN KEY (order_line_id, service_id) REFERENCES sales_order_lines(id, service_id),
    EXCLUDE USING gist (tenant_id WITH =, service_id WITH =, tstzrange(started_at, ends_at, '[)') WITH &&)
);
CREATE TABLE subscription_price_assignments (
    subscription_id uuid NOT NULL REFERENCES subscriptions(id),
    price_plan_version_id uuid NOT NULL REFERENCES price_plan_versions(id),
    starts_at timestamptz NOT NULL,
    ends_at timestamptz CHECK (ends_at > starts_at),
    PRIMARY KEY (subscription_id, starts_at),
    EXCLUDE USING gist (subscription_id WITH =, tstzrange(starts_at, ends_at, '[)') WITH &&)
);
CREATE TABLE usage_generation_batches (
    id uuid PRIMARY KEY,
    subscription_id uuid NOT NULL REFERENCES subscriptions(id),
    idempotency_key uuid NOT NULL UNIQUE,
    request_hash text NOT NULL,
    conditions jsonb NOT NULL,
    result jsonb NOT NULL,
    UNIQUE (id, subscription_id)
);
CREATE TABLE usage_events (
    id uuid PRIMARY KEY,
    batch_id uuid NOT NULL,
    subscription_id uuid NOT NULL REFERENCES subscriptions(id),
    external_id text NOT NULL,
    occurred_at timestamptz NOT NULL,
    metric text NOT NULL CHECK (metric IN ('workflow_execution','active_user','processed_page')),
    quantity integer NOT NULL CHECK (quantity > 0),
    user_id text,
    CHECK ((metric = 'active_user') = (user_id IS NOT NULL)),
    CHECK (metric = 'processed_page' OR quantity = 1),
    FOREIGN KEY (batch_id, subscription_id) REFERENCES usage_generation_batches(id, subscription_id),
    UNIQUE (subscription_id, external_id)
);
CREATE INDEX usage_events_by_period ON usage_events(subscription_id, occurred_at);
CREATE TABLE billing_periods (
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    month date NOT NULL CHECK (extract(day FROM month) = 1),
    state text NOT NULL CHECK (state IN ('Open','Closed')),
    PRIMARY KEY (tenant_id, month)
);
CREATE TABLE invoices (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    month date NOT NULL,
    subtotal bigint NOT NULL CHECK (subtotal >= 0),
    tax bigint NOT NULL CHECK (tax >= 0),
    total bigint NOT NULL CHECK (total = subtotal + tax),
    closed_at timestamptz NOT NULL,
    tax_rate numeric(4,2) NOT NULL DEFAULT 0.10 CHECK (tax_rate = 0.10),
    FOREIGN KEY (tenant_id, month) REFERENCES billing_periods(tenant_id, month),
    UNIQUE (tenant_id, month)
);
CREATE TABLE invoice_lines (
    id uuid PRIMARY KEY,
    invoice_id uuid NOT NULL REFERENCES invoices(id),
    subscription_id uuid NOT NULL REFERENCES subscriptions(id),
    price_plan_version_id uuid NOT NULL REFERENCES price_plan_versions(id),
    snapshot jsonb NOT NULL,
    UNIQUE (invoice_id, subscription_id)
);
CREATE TABLE audit_logs (
    id uuid PRIMARY KEY,
    actor text NOT NULL,
    operation text NOT NULL,
    entity text NOT NULL,
    entity_id uuid NOT NULL,
    occurred_at timestamptz NOT NULL,
    before_data jsonb,
    after_data jsonb,
    correlation_id text NOT NULL
);
CREATE INDEX audit_logs_recent ON audit_logs(occurred_at DESC, id);
