-- DADOS SINTETICOS PARA DESENVOLVIMENTO LOCAL. Nao rodar contra producao nem contra dados reais.
-- Uso (banco descartavel do guia 01-executar-localmente.md, depois de entrar uma vez no app):
--   Get-Content scripts/dev-seed-payments.sql | docker exec -i triway-local psql -U postgres -d triway
-- Cria 14 pagamentos em estados variados para o tenant do login local (issuer urn:triway:localdev).
-- E idempotente: refaz so as linhas com merchant_ref 'DEV-SEED-*'.
BEGIN;

DELETE FROM payment_transitions t USING payments p
 WHERE p.tenant_id = t.tenant_id AND p.id = t.payment_id AND p.merchant_ref LIKE 'DEV-SEED-%';
DELETE FROM payments WHERE merchant_ref LIKE 'DEV-SEED-%';

INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version, merchant_ref, created_at)
SELECT m.tenant_id, gen_random_uuid(), v.amount, 'BRL', v.state, 1, 'DEV-SEED-' || lpad(v.n::text, 3, '0'),
       now() - (v.n * interval '37 minutes')
FROM (SELECT DISTINCT tenant_id FROM user_membership WHERE issuer = 'urn:triway:localdev') m
CROSS JOIN (VALUES
  (1,  15990, 'Captured'),  (2,   4900, 'Captured'),  (3,  120000, 'Captured'),
  (4,   2590, 'Pending'),   (5,   8800, 'Pending'),
  (6,  33000, 'Unknown'),   (7,    990, 'Unknown'),
  (8,   7500, 'Declined'),  (9,  21000, 'Expired'),   (10,  5000, 'Authorized'),
  (11, 64000, 'Refunded'),  (12, 18000, 'PartiallyRefunded'),
  (13,  3200, 'Created'),   (14,  9900, 'Cancelled')
) AS v(n, amount, state);

COMMIT;
