-- Dedicated Local test database only, migrated through WholeDongWriteSafety. Always rolls back.
BEGIN;
CREATE TEMP TABLE currency_probe(id int, amount numeric(18,2), cost numeric(20,6), note text);
INSERT INTO currency_probe VALUES (1,100.25,16.666667,'legacy');
CREATE TRIGGER whole_vnd_probe BEFORE INSERT OR UPDATE ON currency_probe FOR EACH ROW
EXECUTE FUNCTION agrisage_validate_whole_vnd('amount');
DO $$
BEGIN
  UPDATE currency_probe SET note='history preserved' WHERE id=1;
  BEGIN
    INSERT INTO currency_probe VALUES(2,100.50,16.666667,'must fail');
    RAISE EXCEPTION 'Fractional INSERT was accepted';
  EXCEPTION WHEN check_violation THEN NULL; END;
  BEGIN
    UPDATE currency_probe SET amount=101.25 WHERE id=1;
    RAISE EXCEPTION 'Fractional UPDATE was accepted';
  EXCEPTION WHEN check_violation THEN NULL; END;
  INSERT INTO currency_probe VALUES(3,100,16.666667,'whole dong');
  INSERT INTO currency_probe VALUES(4,9007199254740991,0.000001,'exact client boundary');
  BEGIN
    INSERT INTO currency_probe VALUES(5,9007199254740992,0,'must fail');
    RAISE EXCEPTION 'Inexact client amount was accepted';
  EXCEPTION WHEN check_violation THEN NULL; END;
  BEGIN
    UPDATE currency_probe SET amount=-9007199254740992 WHERE id=3;
    RAISE EXCEPTION 'Inexact client UPDATE was accepted';
  EXCEPTION WHEN check_violation THEN NULL; END;
  IF (SELECT cost FROM currency_probe WHERE id=3) <> 16.666667 THEN
    RAISE EXCEPTION 'Internal cost precision changed'; END IF;
  IF (SELECT amount FROM currency_probe WHERE id=1) <> 100.25 THEN
    RAISE EXCEPTION 'Legacy history changed'; END IF;
END $$;
SELECT 'PASS: fractional writes rejected, whole VND accepted, cost precision and legacy history retained';
ROLLBACK;
