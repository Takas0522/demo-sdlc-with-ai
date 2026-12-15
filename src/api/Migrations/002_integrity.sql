CREATE FUNCTION verify_subscription_order() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM sales_order_lines line
        JOIN sales_orders sale ON sale.id = line.order_id
        WHERE line.id = NEW.order_line_id AND sale.tenant_id = NEW.tenant_id
          AND sale.state IN ('Confirmed','Fulfilled')
    ) THEN
        RAISE EXCEPTION 'Subscription must belong to its confirmed order tenant' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER subscription_order_integrity
    BEFORE INSERT OR UPDATE OF tenant_id, order_line_id ON subscriptions
    FOR EACH ROW EXECUTE FUNCTION verify_subscription_order();

CREATE FUNCTION verify_assignment_plan() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM subscriptions contract
        JOIN price_plan_versions plan ON plan.service_id = contract.service_id
        WHERE contract.id = NEW.subscription_id AND plan.id = NEW.price_plan_version_id AND plan.state = 'Published'
    ) THEN
        RAISE EXCEPTION 'Assignment requires a published plan for its service' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER assignment_plan_integrity
    BEFORE INSERT OR UPDATE OF subscription_id, price_plan_version_id ON subscription_price_assignments
    FOR EACH ROW EXECUTE FUNCTION verify_assignment_plan();

CREATE FUNCTION keep_billing_history() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Billing history is immutable' USING ERRCODE = '23514';
END;
$$;
CREATE TRIGGER immutable_usage_event BEFORE UPDATE OR DELETE ON usage_events
    FOR EACH ROW EXECUTE FUNCTION keep_billing_history();
CREATE TRIGGER immutable_invoice BEFORE UPDATE OR DELETE ON invoices
    FOR EACH ROW EXECUTE FUNCTION keep_billing_history();
CREATE TRIGGER immutable_invoice_line BEFORE UPDATE OR DELETE ON invoice_lines
    FOR EACH ROW EXECUTE FUNCTION keep_billing_history();
