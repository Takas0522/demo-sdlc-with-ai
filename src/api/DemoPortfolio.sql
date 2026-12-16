CREATE TEMP TABLE demo_months_to_close(tenant_id uuid, month date) ON COMMIT DROP;

DO $$
DECLARE
    profile record;
    prefix text;
    customer_key uuid;
    tenant_key uuid;
    order_key uuid;
    line_key uuid;
    contract_key uuid;
    batch_key uuid;
    tenant_state text;
    order_state text;
    blocked_admin boolean;
    service_code text;
    service_codes text[];
    metric_name text;
    order_extra record;
    branch integer;
    month_offset integer;
    usage_month date;
    quantity integer;
    user_count integer;
    observed_at timestamptz := now();
    current_month date := date_trunc('month', observed_at AT TIME ZONE 'Asia/Tokyo')::date;
    activated_at timestamptz;
    started_at timestamptz;
    suspended_at timestamptz;
    usage_start timestamptz;
    usage_end timestamptz;
BEGIN
    FOR profile IN SELECT * FROM (VALUES
        (1, 'kohaku', '琥珀デザイン工房'), (2, 'nagi', '凪浜物流企画'),
        (3, 'komorebi', '木漏れ日教材社'), (4, 'sango', '珊瑚デジタル制作'),
        (5, 'hisui', '翡翠食品ラボ'), (6, 'tsumugi', '紬野アパレル企画'),
        (7, 'shizuku', '雫坂メディア'), (8, 'akatsuki', '暁野設備サービス'),
        (9, 'seiran', '青嵐リサーチ'), (10, 'hinata', '日向森ストア企画'),
        (11, 'ayame', '菖蒲台印刷ラボ'), (12, 'meguru', '巡風モビリティ企画')
    ) AS profiles(num, slug, name)
    LOOP
        prefix := 'sample-' || profile.slug;
        customer_key := md5(prefix || ':customer')::uuid;
        INSERT INTO customers(id,code,name)
        VALUES (customer_key,'C' || lpad(profile.num::text, 4, '0'),profile.name)
        ON CONFLICT (id) DO NOTHING;
        IF NOT FOUND THEN CONTINUE; END IF;

        FOR branch IN 1..(CASE WHEN profile.num <= 8 THEN 2 ELSE 1 END) LOOP
            tenant_key := md5(prefix || ':tenant:' || branch)::uuid;
            order_key := md5(prefix || ':order:' || branch)::uuid;
            tenant_state := CASE
                WHEN branch = 1 AND profile.num % 5 = 0 THEN 'Suspended'
                WHEN branch = 2 AND profile.num % 4 = 1 THEN 'Provisioned'
                ELSE 'Active'
            END;
            blocked_admin := branch = 2 AND profile.num % 4 = 2;
            order_state := CASE WHEN branch = 2 AND profile.num % 4 <> 0 THEN 'Confirmed' ELSE 'Fulfilled' END;
            activated_at := ((current_month - interval '2 months') + profile.num * interval '1 day'
                + interval '9 hours') AT TIME ZONE 'Asia/Tokyo';
            started_at := activated_at + interval '2 hours';
            suspended_at := CASE WHEN tenant_state = 'Suspended' THEN
                ((current_month - interval '1 month') + interval '15 days 10 hours') AT TIME ZONE 'Asia/Tokyo'
            END;
            service_codes := CASE
                WHEN branch = 2 THEN ARRAY['TEAM','FLOW']
                WHEN profile.num % 3 = 0 THEN ARRAY['TEAM','FLOW','INSIGHT']
                WHEN profile.num % 3 = 1 THEN ARRAY['TEAM','FLOW','DOC']
                ELSE ARRAY['TEAM','INSIGHT','DOC']
            END;

            INSERT INTO tenants(id,customer_id,code,name,state) VALUES
                (tenant_key,customer_key,profile.slug || CASE branch WHEN 1 THEN '-hq' ELSE '-branch' END,
                 profile.name || CASE branch WHEN 1 THEN ' 本社' ELSE ' 支店' END,tenant_state);
            INSERT INTO tenant_state_history(tenant_id,state,started_at,ended_at)
            VALUES (tenant_key,'Provisioned',activated_at - interval '1 day',
                CASE WHEN tenant_state <> 'Provisioned' THEN activated_at END);
            IF tenant_state <> 'Provisioned' THEN
                INSERT INTO tenant_state_history(tenant_id,state,started_at,ended_at)
                VALUES (tenant_key,'Active',activated_at,suspended_at);
            END IF;
            IF suspended_at IS NOT NULL THEN
                INSERT INTO tenant_state_history(tenant_id,state,started_at)
                VALUES (tenant_key,'Suspended',suspended_at);
            END IF;
            IF tenant_state <> 'Provisioned' AND NOT blocked_admin THEN
                INSERT INTO tenant_administrators(id,tenant_id,name,email)
                VALUES (md5(tenant_key::text || ':admin')::uuid,tenant_key,
                    CASE (profile.num + branch) % 6
                        WHEN 0 THEN '山吹 直人' WHEN 1 THEN '水森 さやか'
                        WHEN 2 THEN '柊木 亮介' WHEN 3 THEN '花園 真央'
                        WHEN 4 THEN '朝凪 悠' ELSE '小春 智也' END,
                    'admin-' || profile.slug || '-' || branch || '@example.test');
            END IF;

            INSERT INTO sales_orders(id,customer_id,tenant_id,number,state)
            VALUES (order_key,customer_key,tenant_key,'ORD-' || lpad(profile.num::text, 4, '0') || '-' || branch,order_state);
            FOREACH service_code IN ARRAY service_codes LOOP
                line_key := md5(order_key::text || ':' || service_code)::uuid;
                contract_key := md5(line_key::text || ':contract')::uuid;
                INSERT INTO sales_order_lines(id,order_id,service_id,price_plan_version_id,desired_start)
                VALUES (line_key,order_key,md5('service-' || service_code)::uuid,md5('price-' || service_code)::uuid,
                    (started_at AT TIME ZONE 'Asia/Tokyo')::date);
                IF order_state <> 'Fulfilled' AND NOT (profile.num % 4 = 3 AND service_code = 'TEAM') THEN
                    CONTINUE;
                END IF;
                INSERT INTO subscriptions(id,tenant_id,order_line_id,service_id,started_at)
                VALUES (contract_key,tenant_key,line_key,md5('service-' || service_code)::uuid,started_at);
                INSERT INTO subscription_price_assignments(subscription_id,price_plan_version_id,starts_at)
                VALUES (contract_key,md5('price-' || service_code)::uuid,started_at);

                SELECT metric INTO metric_name FROM services WHERE code = service_code;
                IF metric_name IS NULL THEN CONTINUE; END IF;
                FOR month_offset IN 0..2 LOOP
                    usage_month := (current_month - make_interval(months => month_offset))::date;
                    usage_start := greatest(started_at,usage_month::timestamp AT TIME ZONE 'Asia/Tokyo');
                    usage_end := least(observed_at,suspended_at,
                        (usage_month + interval '1 month') AT TIME ZONE 'Asia/Tokyo');
                    IF usage_end - usage_start < interval '1 hour' THEN CONTINUE; END IF;

                    batch_key := md5(contract_key::text || ':' || to_char(usage_month,'YYYY-MM'))::uuid;
                    quantity := CASE service_code
                        WHEN 'FLOW' THEN 300 + 97 * profile.num + 51 * month_offset
                        WHEN 'INSIGHT' THEN 24 + 6 * profile.num + 4 * month_offset
                        ELSE 6 + 2 * profile.num + month_offset
                    END;
                    user_count := CASE WHEN service_code = 'INSIGHT' THEN 4 + profile.num ELSE 0 END;
                    INSERT INTO usage_generation_batches(id,subscription_id,idempotency_key,request_hash,conditions,result)
                    VALUES (batch_key,contract_key,batch_key,'demo-portfolio',
                        jsonb_build_object('source','demo-portfolio','from',usage_start,'to',usage_end),
                        jsonb_build_object('id',batch_key,'eventCount',quantity));
                    INSERT INTO usage_events(id,batch_id,subscription_id,external_id,occurred_at,metric,quantity,user_id)
                    SELECT md5(batch_key::text || ':' || n)::uuid,batch_key,contract_key,batch_key::text || ':' || n,
                        usage_start + (usage_end - usage_start) * (n::double precision / (quantity + 1)),
                        metric_name,CASE WHEN service_code = 'DOC' THEN 5 + (n * 7 + profile.num) % 46 ELSE 1 END,
                        CASE WHEN service_code = 'INSIGHT' THEN 'demo-user-' || (n % user_count) END
                    FROM generate_series(1,quantity) n;
                END LOOP;
            END LOOP;

            IF branch = 1 AND profile.num <= 6 THEN
                INSERT INTO demo_months_to_close(tenant_id,month)
                SELECT tenant_key,(current_month - make_interval(months => n))::date
                FROM generate_series(1,CASE WHEN profile.num <= 3 THEN 2 ELSE 1 END) n;
            END IF;
            INSERT INTO audit_logs(id,actor,operation,entity,entity_id,occurred_at,after_data,correlation_id)
            VALUES (md5(tenant_key::text || ':audit')::uuid,'demo:seed','demo.seed_tenant','Tenant',tenant_key,
                observed_at,jsonb_build_object('state',tenant_state,'orderId',order_key,'orderState',order_state),
                'demo-portfolio');
        END LOOP;

        tenant_key := md5(prefix || ':tenant:1')::uuid;
        FOR order_extra IN SELECT * FROM (VALUES
            ('DRAFT','Draft',profile.num % 3 = 1),
            ('CANCEL','Cancelled',profile.num % 3 = 2),
            ('OPEN','Confirmed',profile.num % 3 = 0),
            ('ADD','Confirmed',profile.num % 5 = 0)
        ) AS orders(suffix,state,enabled) WHERE enabled
        LOOP
            order_key := md5(prefix || ':order:' || order_extra.suffix)::uuid;
            service_code := CASE profile.num % 3 WHEN 0 THEN 'DOC' WHEN 1 THEN 'INSIGHT' ELSE 'FLOW' END;
            INSERT INTO sales_orders(id,customer_id,tenant_id,number,state)
            VALUES (order_key,customer_key,CASE WHEN order_extra.suffix <> 'OPEN' THEN tenant_key END,
                'ORD-' || lpad(profile.num::text, 4, '0') || '-' || order_extra.suffix,order_extra.state);
            INSERT INTO sales_order_lines(id,order_id,service_id,price_plan_version_id,desired_start)
            VALUES (md5(order_key::text || ':' || service_code)::uuid,order_key,md5('service-' || service_code)::uuid,
                md5('price-' || service_code)::uuid,current_month);
            INSERT INTO audit_logs(id,actor,operation,entity,entity_id,occurred_at,after_data,correlation_id)
            VALUES (md5(order_key::text || ':audit')::uuid,'demo:seed','demo.seed_order','SalesOrder',order_key,
                observed_at,jsonb_build_object('state',order_extra.state),'demo-portfolio');
        END LOOP;
    END LOOP;
END;
$$;
