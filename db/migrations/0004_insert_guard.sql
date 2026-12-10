-- POC-2 finding: ledg_app holds INSERT on gl.journal and could insert non-draft rows or forge posting/chain columns.
-- Only gl.post_journal may set status/number/posted_at/chain columns (it UPDATEs a draft; inserts must be pristine drafts).
CREATE FUNCTION gl.trg_journal_insert_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status <> 'draft' OR NEW.journal_number IS NOT NULL OR NEW.posted_at IS NOT NULL
     OR NEW.chain_seq IS NOT NULL OR NEW.prev_hash IS NOT NULL OR NEW.row_hash IS NOT NULL THEN
    RAISE EXCEPTION 'journals must be inserted as plain drafts; posting columns are set only by gl.post_journal' USING ERRCODE = 'P0004';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER journal_insert_guard BEFORE INSERT ON gl.journal FOR EACH ROW EXECUTE FUNCTION gl.trg_journal_insert_guard();
