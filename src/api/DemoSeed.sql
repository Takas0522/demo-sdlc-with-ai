SELECT pg_advisory_xact_lock(8081202602);

INSERT INTO services(id,code,name,metric)
VALUES (md5('service-TEAM')::uuid,'TEAM','Aoba TeamHub',NULL),
       (md5('service-FLOW')::uuid,'FLOW','Aoba Flow','workflow_execution'),
       (md5('service-INSIGHT')::uuid,'INSIGHT','Aoba Insight','active_user'),
       (md5('service-DOC')::uuid,'DOC','Aoba DocScan','processed_page')
ON CONFLICT (id) DO NOTHING;

INSERT INTO price_plan_versions(id,service_id,version,state,available_month,definition,name,unit_label)
SELECT md5('price-' || code)::uuid,md5('service-' || code)::uuid,1,'Published','2026-01-01',definition::jsonb,name,unit
FROM (VALUES
    ('TEAM','TeamHub 標準','月',
     '{"kind":"Fixed","baseAmount":12000,"unitPrice":0,"blockSize":null,"tiers":[]}'),
    ('FLOW','Flow 標準','回',
     '{"kind":"Tiered","baseAmount":0,"unitPrice":0,"blockSize":null,"tiers":[{"upTo":1000,"unitPrice":0},{"upTo":10000,"unitPrice":2},{"upTo":null,"unitPrice":1.50}]}'),
    ('INSIGHT','Insight 標準','人',
     '{"kind":"UniqueUser","baseAmount":0,"unitPrice":800,"blockSize":null,"tiers":[]}'),
    ('DOC','DocScan 標準','ページ',
     '{"kind":"Block","baseAmount":0,"unitPrice":200,"blockSize":100,"tiers":[]}'))
AS initial(code,name,unit,definition)
ON CONFLICT (id) DO NOTHING;

DO $$
DECLARE
    customer_id uuid := md5('demo-hokusei-customer')::uuid;
    tenant_id uuid := md5('demo-hokusei-tenant')::uuid;
    order_id uuid := md5('demo-hokusei-order')::uuid;
    begins timestamptz := '2026-11-01 09:00:00+09';
    service_code text;
    line_id uuid;
    contract_id uuid;
    batch_id uuid;
    batch_index integer;
    event_count integer;
    metric_name text;
BEGIN
    IF EXISTS (SELECT 1 FROM customers WHERE id = customer_id) THEN RETURN; END IF;

    INSERT INTO customers(id,code,name) VALUES (customer_id,'HOKUSEI','北星商事');
    INSERT INTO tenants(id,customer_id,code,name,state) VALUES (tenant_id,customer_id,'hokusei-hq','北星商事 本社','Active');
    INSERT INTO tenant_state_history(tenant_id,state,started_at,ended_at)
    VALUES (tenant_id,'Provisioned',begins - interval '1 minute',begins),(tenant_id,'Active',begins,NULL);
    INSERT INTO tenant_administrators(id,tenant_id,name,email)
    VALUES (md5('demo-hokusei-admin')::uuid,tenant_id,'北星 管理担当','hokusei@example.test');
    INSERT INTO sales_orders(id,customer_id,tenant_id,number,state)
    VALUES (order_id,customer_id,tenant_id,'ORD-HOKUSEI-001','Fulfilled');

    FOREACH service_code IN ARRAY ARRAY['TEAM','FLOW','INSIGHT','DOC'] LOOP
        line_id := md5('demo-line-' || service_code)::uuid;
        contract_id := md5('demo-contract-' || service_code)::uuid;
        INSERT INTO sales_order_lines(id,order_id,service_id,price_plan_version_id,desired_start)
        VALUES (line_id,order_id,md5('service-' || service_code)::uuid,md5('price-' || service_code)::uuid,'2026-11-01');
        INSERT INTO subscriptions(id,tenant_id,order_line_id,service_id,started_at)
        VALUES (contract_id,tenant_id,line_id,md5('service-' || service_code)::uuid,begins);
        INSERT INTO subscription_price_assignments(subscription_id,price_plan_version_id,starts_at)
        VALUES (contract_id,md5('price-' || service_code)::uuid,begins);

        IF service_code = 'TEAM' THEN CONTINUE; END IF;
        SELECT metric INTO metric_name FROM services WHERE code = service_code;
        FOR batch_index IN 1..(CASE WHEN service_code = 'FLOW' THEN 2 ELSE 1 END) LOOP
            batch_id := md5('demo-batch-' || service_code || batch_index)::uuid;
            event_count := CASE service_code
                WHEN 'FLOW' THEN CASE batch_index WHEN 1 THEN 10000 ELSE 2500 END
                WHEN 'INSIGHT' THEN 10 ELSE 1 END;
            INSERT INTO usage_generation_batches(id,subscription_id,idempotency_key,request_hash,conditions,result)
            VALUES (batch_id,contract_id,batch_id,'demo-seed','{}',jsonb_build_object('batchId',batch_id,'eventCount',event_count));
            INSERT INTO usage_events(id,batch_id,subscription_id,external_id,occurred_at,metric,quantity,user_id)
            SELECT md5(batch_id::text || ':' || n)::uuid,batch_id,contract_id,batch_id::text || ':' || n,
                begins + interval '1 day' + n * interval '1 second',metric_name,
                CASE service_code WHEN 'DOC' THEN 250 ELSE 1 END,
                CASE service_code WHEN 'INSIGHT' THEN 'demo-user-' || (n % 3) ELSE NULL END
            FROM generate_series(1,event_count) n;
        END LOOP;
    END LOOP;
END;
$$;
