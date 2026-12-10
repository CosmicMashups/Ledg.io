-- Competitive analysis, items applying to S0-S3 (E1 audit tamper-evidence, E5 source-key hole).

-- A source key is all or nothing: PostgreSQL treats NULLs as distinct, so a missing event_type allowed duplicates.
ALTER TABLE gl.journal ADD CONSTRAINT chk_source_key_complete CHECK (
  (source_system IS NULL AND source_id IS NULL AND event_type IS NULL)
  OR (btrim(coalesce(source_system,'')) <> '' AND btrim(coalesce(source_id,'')) <> '' AND btrim(coalesce(event_type,'')) <> ''));

-- One hash chain over all audit events of the deployment.
ALTER TABLE gl.audit_event ADD COLUMN chain_seq bigint, ADD COLUMN prev_hash bytea, ADD COLUMN row_hash bytea;

CREATE TABLE gl.audit_chain (
  only_row boolean PRIMARY KEY DEFAULT true CHECK (only_row),
  head_seq bigint NOT NULL DEFAULT 0,
  head_hash bytea
);
INSERT INTO gl.audit_chain DEFAULT VALUES;
GRANT SELECT ON gl.audit_chain TO ledg_app;

CREATE FUNCTION gl.audit_hash(e gl.audit_event, p_prev bytea) RETURNS bytea LANGUAGE sql STABLE AS $$
  SELECT sha256(convert_to(encode(coalesce(p_prev, '\x00'::bytea), 'hex') || '#' ||
    jsonb_build_array(e.chain_seq, (extract(epoch from e.at) * 1000000)::bigint, e.action, e.journal_id, e.detail, e.actor)::text, 'UTF8'))
$$;

-- Chain the rows that already exist, in insertion order.
ALTER TABLE gl.audit_event DISABLE TRIGGER audit_append_only;
DO $$
DECLARE e gl.audit_event; prev bytea := NULL; seq bigint := 0;
BEGIN
  FOR e IN SELECT * FROM gl.audit_event ORDER BY id LOOP
    seq := seq + 1;
    e.chain_seq := seq;
    UPDATE gl.audit_event SET chain_seq = seq, prev_hash = prev, row_hash = gl.audit_hash(e, prev) WHERE id = e.id;
    prev := gl.audit_hash(e, prev);
  END LOOP;
  UPDATE gl.audit_chain SET head_seq = seq, head_hash = prev;
END $$;
ALTER TABLE gl.audit_event ENABLE TRIGGER audit_append_only;
ALTER TABLE gl.audit_event ALTER COLUMN chain_seq SET NOT NULL, ALTER COLUMN row_hash SET NOT NULL;
CREATE UNIQUE INDEX uq_audit_chain_seq ON gl.audit_event (chain_seq);

CREATE FUNCTION gl.trg_audit_chain() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE head gl.audit_chain;
BEGIN
  SELECT * INTO head FROM gl.audit_chain FOR UPDATE;   -- held to commit: one chain, one writer at a time
  NEW.chain_seq := head.head_seq + 1;
  NEW.prev_hash := head.head_hash;
  NEW.row_hash := gl.audit_hash(NEW, head.head_hash);
  UPDATE gl.audit_chain SET head_seq = NEW.chain_seq, head_hash = NEW.row_hash;
  RETURN NEW;
END $$;
CREATE TRIGGER audit_chain BEFORE INSERT ON gl.audit_event FOR EACH ROW EXECUTE FUNCTION gl.trg_audit_chain();

-- Store this pair OUTSIDE the database; only it can reveal removal of the newest events.
CREATE FUNCTION gl.audit_digest() RETURNS TABLE(head_seq bigint, head_hash bytea) LANGUAGE sql STABLE AS
  $$ SELECT head_seq, head_hash FROM gl.audit_chain $$;

CREATE FUNCTION gl.verify_audit(p_expected_seq bigint DEFAULT NULL, p_expected_hash bytea DEFAULT NULL) RETURNS text
LANGUAGE plpgsql STABLE SET search_path = gl, pg_catalog AS $$
DECLARE e gl.audit_event; prev bytea := NULL; seq bigint := 0; head gl.audit_chain; known bytea;
BEGIN
  FOR e IN SELECT * FROM gl.audit_event ORDER BY chain_seq LOOP
    IF e.chain_seq <> seq + 1 THEN RETURN format('GAP before audit chain_seq %s', e.chain_seq); END IF;
    IF e.prev_hash IS DISTINCT FROM prev OR gl.audit_hash(e, prev) <> e.row_hash THEN
      RETURN format('ROW_MODIFIED at audit chain_seq %s', e.chain_seq);
    END IF;
    prev := e.row_hash; seq := e.chain_seq;
  END LOOP;
  SELECT * INTO head FROM gl.audit_chain;
  IF head.head_seq <> seq OR head.head_hash IS DISTINCT FROM prev THEN
    RETURN format('HEAD_MISMATCH: audit head %s vs events %s', head.head_seq, seq);
  END IF;
  IF p_expected_seq IS NOT NULL THEN
    SELECT row_hash INTO known FROM gl.audit_event WHERE chain_seq = p_expected_seq;
    IF known IS NULL OR known IS DISTINCT FROM p_expected_hash THEN
      RETURN format('DIGEST_MISMATCH: external audit digest at seq %s not reproduced', p_expected_seq);
    END IF;
  END IF;
  RETURN 'OK';
END $$;

REVOKE EXECUTE ON FUNCTION gl.audit_hash(gl.audit_event, bytea), gl.trg_audit_chain(), gl.audit_digest(), gl.verify_audit(bigint, bytea) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.audit_hash(gl.audit_event, bytea), gl.audit_digest(), gl.verify_audit(bigint, bytea) TO ledg_app;
