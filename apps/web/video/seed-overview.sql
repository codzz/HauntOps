-- Adds 18 simulated incidents (DEMO DATA) from the last 14 days, so the overview screenshot has something to show.
-- Only for a throwaway demo stack that you delete afterwards. Run it once, before take-screenshots.mjs.
insert into incidents (id, project_id, title, description, severity, status, source, origin, created_at, resolved_at, resolution_note)
select gen_random_uuid(), p.id, t.title || ' (DEMO DATA)', 'Simulated incident for the overview screenshot. DEMO DATA.', t.severity,
       case when t.resolved_after is null then 'Open' else 'Resolved' end, 'demo', 'Demo',
       now() - make_interval(days => t.days_ago, hours => 2),
       now() - make_interval(days => t.days_ago, hours => 2) + t.resolved_after,
       case when t.resolved_after is not null then 'Resolved in the simulation. DEMO DATA.' end
from (values
  ('Sample e-commerce', 'Checkout latency doubled', 'High', 13, interval '5 hours'),
  ('Inventory service', 'Stock sync job stopped', 'Medium', 13, interval '1 day'),
  ('Sample e-commerce', 'Card payments time out', 'Critical', 12, interval '3 hours'),
  ('Sample e-commerce', 'Order emails sent twice', 'Low', 11, interval '2 days'),
  ('Inventory service', 'Warehouse import rejects files', 'Medium', 10, interval '1 day'),
  ('Sample e-commerce', 'Search returns no products', 'High', 9, interval '6 hours'),
  ('Sample e-commerce', 'Coupons rejected at checkout', 'Medium', 9, interval '1 day'),
  ('Inventory service', 'Low stock alerts missing', 'Low', 8, interval '3 days'),
  ('Sample e-commerce', 'Customer page returns 404', 'Medium', 7, interval '8 hours'),
  ('Sample e-commerce', 'Refund job fails at night', 'High', 6, interval '1 day'),
  ('Inventory service', 'Reservation queue grows', 'High', 5, interval '4 hours'),
  ('Sample e-commerce', 'Product images do not load', 'Low', 5, interval '1 day'),
  ('Inventory service', 'Report export is empty', 'Low', 4, null),
  ('Sample e-commerce', 'Address check is slow', 'Medium', 3, interval '1 day'),
  ('Sample e-commerce', 'Tax missing on some orders', 'High', 3, interval '2 hours'),
  ('Inventory service', 'Barcode lookup fails sometimes', 'Medium', 2, null),
  ('Sample e-commerce', 'Basket empties after sign-in', 'Medium', 1, null),
  ('Sample e-commerce', 'Newsletter form shows an error', 'Low', 1, interval '3 hours')
) as t (project, title, severity, days_ago, resolved_after)
join projects p on p.name = t.project || ' (DEMO DATA)';
