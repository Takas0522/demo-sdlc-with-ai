DO $$
DECLARE
    profile record;
    old_prefix text;
    new_code text;
    old_code text;
    tenant_key uuid;
    admin_key uuid;
    old_email text;
    new_email text;
    new_name text;
    suffix text;
    branch integer;
BEGIN
    FOR profile IN SELECT * FROM (VALUES
        (1,'kohaku'), (2,'nagi'), (3,'komorebi'), (4,'sango'),
        (5,'hisui'), (6,'tsumugi'), (7,'shizuku'), (8,'akatsuki'),
        (9,'seiran'), (10,'hinata'), (11,'ayame'), (12,'meguru')
    ) AS profiles(num, slug)
    LOOP
        old_prefix := 'sample-' || profile.slug;
        old_code := upper(old_prefix);
        new_code := 'C' || lpad(profile.num::text, 4, '0');
        UPDATE customers c SET code = new_code, version = version + 1
        WHERE c.id = md5(old_prefix || ':customer')::uuid AND c.code = old_code
          AND NOT EXISTS (SELECT 1 FROM customers other WHERE other.code = new_code AND other.id <> c.id);

        FOR branch IN 1..(CASE WHEN profile.num <= 8 THEN 2 ELSE 1 END) LOOP
            suffix := CASE branch WHEN 1 THEN '-hq' ELSE '-branch' END;
            tenant_key := md5(old_prefix || ':tenant:' || branch)::uuid;
            new_code := profile.slug || suffix;
            UPDATE tenants t SET code = new_code, version = version + 1
            WHERE t.id = tenant_key AND t.code = old_prefix || suffix
              AND NOT EXISTS (SELECT 1 FROM tenants other WHERE other.code = new_code AND other.id <> t.id);

            old_email := old_prefix || '-' || branch || '@example.test';
            new_email := 'admin-' || profile.slug || '-' || branch || '@example.test';
            new_name := CASE (profile.num + branch) % 6
                WHEN 0 THEN '山吹 直人' WHEN 1 THEN '水森 さやか'
                WHEN 2 THEN '柊木 亮介' WHEN 3 THEN '花園 真央'
                WHEN 4 THEN '朝凪 悠' ELSE '小春 智也' END;
            admin_key := md5(tenant_key::text || ':admin')::uuid;
            UPDATE tenant_administrators a SET name = new_name
            WHERE a.id = admin_key AND a.name = 'デモ運用担当';
            UPDATE tenant_administrators a SET email = new_email
            WHERE a.id = admin_key AND a.email = old_email
              AND NOT EXISTS (SELECT 1 FROM tenant_administrators other
                  WHERE other.tenant_id = a.tenant_id AND other.active AND a.active
                    AND lower(other.email) = lower(new_email) AND other.id <> a.id);

            new_code := 'ORD-' || lpad(profile.num::text, 4, '0') || '-' || branch;
            UPDATE sales_orders o SET number = new_code, version = version + 1
            WHERE o.id = md5(old_prefix || ':order:' || branch)::uuid AND o.number = upper(old_prefix) || '-' || branch
              AND NOT EXISTS (SELECT 1 FROM sales_orders other WHERE other.number = new_code AND other.id <> o.id);
        END LOOP;
        FOREACH suffix IN ARRAY ARRAY['DRAFT','CANCEL','OPEN','ADD'] LOOP
            new_code := 'ORD-' || lpad(profile.num::text, 4, '0') || '-' || suffix;
            UPDATE sales_orders o SET number = new_code, version = version + 1
            WHERE o.id = md5(old_prefix || ':order:' || suffix)::uuid AND o.number = upper(old_prefix) || '-' || suffix
              AND NOT EXISTS (SELECT 1 FROM sales_orders other WHERE other.number = new_code AND other.id <> o.id);
        END LOOP;
    END LOOP;

    UPDATE tenants t SET code = 'hokusei-hq', version = version + 1
    WHERE t.id = md5('demo-hokusei-tenant')::uuid AND t.code = 'hokusei-demo'
      AND NOT EXISTS (SELECT 1 FROM tenants other WHERE other.code = 'hokusei-hq' AND other.id <> t.id);
    UPDATE tenants SET name = '北星商事 本社', version = version + 1
    WHERE id = md5('demo-hokusei-tenant')::uuid AND name = '北星商事 デモ';
    UPDATE tenant_administrators SET name = '北星 管理担当'
    WHERE id = md5('demo-hokusei-admin')::uuid AND name = '北星 デモ管理者';
    UPDATE sales_orders o SET number = 'ORD-HOKUSEI-001', version = version + 1
    WHERE o.id = md5('demo-hokusei-order')::uuid AND o.number = 'DEMO-2026-11'
      AND NOT EXISTS (SELECT 1 FROM sales_orders other WHERE other.number = 'ORD-HOKUSEI-001' AND other.id <> o.id);
END;
$$;
