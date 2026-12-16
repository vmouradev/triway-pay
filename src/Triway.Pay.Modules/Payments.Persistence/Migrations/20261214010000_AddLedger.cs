using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214010000_AddLedger")]
public sealed class AddLedger : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE ledger_accounts (
                tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
                id text NOT NULL CHECK (btrim(id) <> ''),
                currency text NOT NULL CHECK (currency ~ '^[A-Z][A-Z][A-Z]$'),
                account_type text NOT NULL CHECK (account_type IN ('Asset', 'Revenue', 'Expense')),
                PRIMARY KEY (tenant_id, id),
                UNIQUE (tenant_id, id, currency)
            );

            CREATE TABLE journals (
                tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
                id uuid NOT NULL,
                source_event_id uuid NOT NULL,
                currency text NOT NULL CHECK (currency ~ '^[A-Z][A-Z][A-Z]$'),
                posted_at timestamptz NOT NULL,
                reverses_journal_id uuid CHECK (reverses_journal_id <> id),
                posting_transaction xid8 NOT NULL,
                PRIMARY KEY (tenant_id, id),
                UNIQUE (tenant_id, source_event_id),
                UNIQUE (tenant_id, id, currency),
                FOREIGN KEY (tenant_id, reverses_journal_id, currency)
                    REFERENCES journals (tenant_id, id, currency) ON DELETE RESTRICT
            );

            CREATE TABLE ledger_entries (
                tenant_id uuid NOT NULL,
                journal_id uuid NOT NULL,
                account_id text NOT NULL,
                currency text NOT NULL,
                side text NOT NULL CHECK (side IN ('Debit', 'Credit')),
                amount_minor bigint NOT NULL CHECK (amount_minor > 0),
                PRIMARY KEY (tenant_id, journal_id, account_id, side),
                FOREIGN KEY (tenant_id, journal_id, currency)
                    REFERENCES journals (tenant_id, id, currency) ON DELETE RESTRICT,
                FOREIGN KEY (tenant_id, account_id, currency)
                    REFERENCES ledger_accounts (tenant_id, id, currency) ON DELETE RESTRICT
            );

            CREATE FUNCTION ledger_set_posting_transaction() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                NEW.posting_transaction := pg_current_xact_id();
                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER journals_set_posting_transaction BEFORE INSERT ON journals
                FOR EACH ROW EXECUTE FUNCTION ledger_set_posting_transaction();

            CREATE FUNCTION ledger_validate_posting() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                posted_id uuid;
                debit_total numeric;
                credit_total numeric;
                account_count bigint;
            BEGIN
                IF TG_TABLE_NAME = 'journals' THEN
                    posted_id := NEW.id;
                ELSE
                    posted_id := NEW.journal_id;
                    IF NOT EXISTS (
                        SELECT 1 FROM journals j
                        WHERE (j.tenant_id, j.id) = (NEW.tenant_id, posted_id)
                            AND j.posting_transaction = pg_current_xact_id()
                    ) THEN
                        RAISE EXCEPTION 'Entries can only be added in the journal posting transaction'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;

                SELECT sum(amount_minor) FILTER (WHERE side = 'Debit'),
                       sum(amount_minor) FILTER (WHERE side = 'Credit'), count(DISTINCT account_id)
                INTO debit_total, credit_total, account_count
                FROM ledger_entries
                WHERE (tenant_id, journal_id, currency) = (NEW.tenant_id, posted_id, NEW.currency);

                IF debit_total IS NULL OR credit_total IS NULL OR debit_total <> credit_total
                    OR debit_total > 9223372036854775807 OR account_count < 2 THEN
                    RAISE EXCEPTION 'Journal must balance across at least two accounts within the bigint range'
                        USING ERRCODE = '23514', CONSTRAINT = 'ck_journals_balanced';
                END IF;
                RETURN NULL;
            END;
            $$;

            CREATE CONSTRAINT TRIGGER journals_check_balance AFTER INSERT ON journals
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ledger_validate_posting();
            CREATE CONSTRAINT TRIGGER ledger_entries_check_posting AFTER INSERT ON ledger_entries
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ledger_validate_posting();

            CREATE FUNCTION ledger_reject_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Posted journals and entries are immutable' USING ERRCODE = '23514';
            END;
            $$;

            CREATE TRIGGER journals_immutable BEFORE UPDATE OR DELETE ON journals
                FOR EACH ROW EXECUTE FUNCTION ledger_reject_mutation();
            CREATE TRIGGER ledger_entries_immutable BEFORE UPDATE OR DELETE ON ledger_entries
                FOR EACH ROW EXECUTE FUNCTION ledger_reject_mutation();
            CREATE TRIGGER journals_no_truncate BEFORE TRUNCATE ON journals
                FOR EACH STATEMENT EXECUTE FUNCTION ledger_reject_mutation();
            CREATE TRIGGER ledger_entries_no_truncate BEFORE TRUNCATE ON ledger_entries
                FOR EACH STATEMENT EXECUTE FUNCTION ledger_reject_mutation();
            """);

        // Rebuild canonical postings from recorded captures when upgrading from B08.
        migrationBuilder.Sql("""
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type)
            SELECT DISTINCT p.tenant_id, a.id, p.currency, a.account_type
            FROM payments p
            JOIN payment_transitions t ON (t.tenant_id, t.payment_id) = (p.tenant_id, p.id)
            CROSS JOIN (VALUES ('PspReceivable', 'Asset'), ('SalesClearing', 'Revenue'),
                               ('FeeExpense', 'Expense'), ('MerchantBank', 'Asset')) a(id, account_type)
            WHERE t."to" = 'Captured';

            INSERT INTO journals (tenant_id, id, source_event_id, currency, posted_at)
            SELECT p.tenant_id, t.event_id, t.event_id, p.currency, t.occurred_at
            FROM payments p
            JOIN payment_transitions t ON (t.tenant_id, t.payment_id) = (p.tenant_id, p.id)
            WHERE t."to" = 'Captured';

            INSERT INTO ledger_entries (tenant_id, journal_id, account_id, currency, side, amount_minor)
            SELECT j.tenant_id, j.id, e.account_id, j.currency, e.side, p.amount_minor
            FROM journals j
            JOIN payment_transitions t ON (t.tenant_id, t.event_id) = (j.tenant_id, j.source_event_id)
            JOIN payments p ON (p.tenant_id, p.id) = (t.tenant_id, t.payment_id)
            CROSS JOIN (VALUES ('PspReceivable', 'Debit'), ('SalesClearing', 'Credit')) e(account_id, side);

            INSERT INTO outbox (event_id, tenant_id, type, version, aggregate_id, aggregate_version,
                                causation_id, payload, created_at)
            SELECT gen_random_uuid(), tenant_id, 'JournalPosted', 1, id, 1,
                   replace(source_event_id::text, '-', ''), jsonb_build_object(), posted_at
            FROM journals;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Destructive downgrade is for disposable databases. Use a forward fix after postings are in use.
        migrationBuilder.Sql("""
            DELETE FROM outbox o USING journals j
            WHERE o.type = 'JournalPosted' AND (o.tenant_id, o.aggregate_id) = (j.tenant_id, j.id);
            DROP TABLE ledger_entries, journals, ledger_accounts;
            DROP FUNCTION ledger_set_posting_transaction(), ledger_validate_posting(), ledger_reject_mutation();
            """);
    }
}
