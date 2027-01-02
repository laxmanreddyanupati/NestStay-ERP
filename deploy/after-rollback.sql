-- Run once after you went back to version 6 and then upgraded again. Version 6 does not note which property money belongs to,
-- so the rows it wrote are filled in here. Rows that already have a property are not changed, and it is safe to run twice.
DO $$
DECLARE t record;
BEGIN
  FOR t IN SELECT * FROM (VALUES ('Invoices', 'PeriodStart'), ('Receipts', 'ReceivedOn'), ('Ledger', 'OccurredOn'), ('Refunds', NULL)) AS x(name, day) LOOP
    EXECUTE format('UPDATE %I m SET "PropertyId" = COALESCE(
      (SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" AND o."FromDate" <= %s ORDER BY o."FromDate" DESC, o."Id" DESC LIMIT 1),
      (SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" ORDER BY o."FromDate", o."Id" LIMIT 1),
      (SELECT r."PropertyId" FROM "Residents" p JOIN "Rooms" r ON r."Id" = p."RoomId" WHERE p."Id" = m."ResidentId")) WHERE m."PropertyId" IS NULL',
      t.name, CASE WHEN t.day IS NULL THEN 'CAST(m."CreatedAt" AS date)' ELSE format('COALESCE(m.%I, CAST(m."CreatedAt" AS date))', t.day) END);
  END LOOP;
END $$;
