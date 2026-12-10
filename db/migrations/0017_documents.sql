-- S6: documents attached to journals. Rules and tests: docs/delivery/S6_RULE_MATRIX.md.
-- The file lives in private object storage; this row and the audit chain hold what it must be.

CREATE TABLE gl.attachment (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  legal_entity_id uuid NOT NULL,
  journal_id uuid NOT NULL,
  object_path text NOT NULL UNIQUE,
  file_name text NOT NULL CHECK (btrim(file_name) <> '' AND length(file_name) <= 200),
  content_type text NOT NULL,
  size_bytes bigint NOT NULL CHECK (size_bytes > 0),
  sha256 bytea NOT NULL CHECK (octet_length(sha256) = 32),
  status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'attached')),
  uploaded_by text,
  attached_at timestamptz,
  UNIQUE (journal_id, sha256),
  FOREIGN KEY (legal_entity_id, journal_id) REFERENCES gl.journal (legal_entity_id, id)
);
GRANT SELECT ON gl.attachment TO ledg_app;
CREATE INDEX idx_audit_attachment ON gl.audit_event ((detail->>'attachment')) WHERE action IN ('attach', 'remove_attachment');

-- An attached row never changes, and a posted journal never loses one.
CREATE FUNCTION gl.trg_attachment_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = gl, pg_catalog AS $$
BEGIN
  IF OLD.status = 'attached' AND (TG_OP = 'UPDATE' OR EXISTS (SELECT 1 FROM gl.journal WHERE id = OLD.journal_id AND status = 'posted')) THEN
    RAISE EXCEPTION 'an attached document cannot be changed, or removed from a posted journal' USING ERRCODE = 'P0001';
  END IF;
  IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER attachment_guard BEFORE UPDATE OR DELETE ON gl.attachment
  FOR EACH ROW EXECUTE FUNCTION gl.trg_attachment_guard();
CREATE TRIGGER attachment_no_truncate BEFORE TRUNCATE ON gl.attachment
  FOR EACH STATEMENT EXECUTE FUNCTION gl.trg_block_truncate();

-- What the audit chain records about a document, and what verification compares the row with.
CREATE FUNCTION gl.attachment_detail(a gl.attachment) RETURNS jsonb LANGUAGE sql STABLE AS $$
  SELECT jsonb_build_object('entity', a.legal_entity_id, 'attachment', a.id, 'sha256', encode(a.sha256, 'hex'),
    'size', a.size_bytes, 'name', a.file_name, 'type', a.content_type, 'path', a.object_path)
$$;

-- Lock order everywhere: journal, then attachment, then the audit chain.
CREATE FUNCTION gl.add_attachment(p_entity uuid, p_journal uuid, p_name text, p_type text, p_size bigint, p_sha256 bytea) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE a gl.attachment;
BEGIN
  PERFORM 1 FROM gl.journal WHERE id = p_journal AND legal_entity_id = p_entity FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal not found' USING ERRCODE = 'P0001'; END IF;
  -- PLACEHOLDER limit
  IF (SELECT count(*) FROM gl.attachment WHERE journal_id = p_journal) >= 50 THEN
    RAISE EXCEPTION 'a journal has at most 50 documents' USING ERRCODE = 'P0001';
  END IF;
  a.id := gen_random_uuid();
  INSERT INTO gl.attachment (id, legal_entity_id, journal_id, object_path, file_name, content_type, size_bytes, sha256, uploaded_by)
    VALUES (a.id, p_entity, p_journal, p_entity || '/' || a.id, p_name, p_type, p_size, p_sha256, nullif(current_setting('ledg.actor', true), ''))
    RETURNING * INTO a;
  INSERT INTO gl.audit_event (action, journal_id, detail) VALUES ('declare_attachment', p_journal, gl.attachment_detail(a));
  RETURN a.id;
END $$;

-- Called by the API only after it has read the stored file and matched its size and hash.
CREATE FUNCTION gl.complete_attachment(p_attachment uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE a gl.attachment; j gl.journal;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = (SELECT journal_id FROM gl.attachment WHERE id = p_attachment) FOR UPDATE;
  SELECT * INTO a FROM gl.attachment WHERE id = p_attachment FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'document not found' USING ERRCODE = 'P0001'; END IF;
  IF a.status = 'attached' THEN RETURN; END IF;
  UPDATE gl.attachment SET status = 'attached', attached_at = clock_timestamp() WHERE id = a.id;
  -- evidence on a draft changed: an approver must post the version that includes it
  IF j.status = 'draft' THEN UPDATE gl.journal SET version = version + 1 WHERE id = j.id; END IF;
  INSERT INTO gl.audit_event (action, journal_id, detail) VALUES ('attach', a.journal_id, gl.attachment_detail(a));
END $$;

CREATE FUNCTION gl.remove_attachment(p_attachment uuid) RETURNS text
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE a gl.attachment; j gl.journal;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = (SELECT journal_id FROM gl.attachment WHERE id = p_attachment) FOR UPDATE;
  SELECT * INTO a FROM gl.attachment WHERE id = p_attachment FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'document not found' USING ERRCODE = 'P0001'; END IF;
  DELETE FROM gl.attachment WHERE id = a.id;   -- the guard refuses a posted journal's evidence
  IF a.status = 'attached' THEN UPDATE gl.journal SET version = version + 1 WHERE id = j.id; END IF;
  INSERT INTO gl.audit_event (action, journal_id, detail) VALUES ('remove_attachment', a.journal_id, gl.attachment_detail(a));
  RETURN a.object_path;
END $$;

-- A discarded draft takes its documents with it, each removal on the record.
CREATE OR REPLACE FUNCTION gl.discard_draft(p_journal_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE j gl.journal;
BEGIN
  SELECT * INTO j FROM gl.journal WHERE id = p_journal_id FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'journal not found'; END IF;
  IF j.status <> 'draft' THEN RAISE EXCEPTION 'posted journal % is immutable', j.id USING ERRCODE = 'P0001'; END IF;
  INSERT INTO gl.audit_event (action, journal_id, detail)
    SELECT 'remove_attachment', j.id, gl.attachment_detail(a) FROM gl.attachment a WHERE a.journal_id = j.id ORDER BY a.id;
  DELETE FROM gl.attachment WHERE journal_id = j.id;
  DELETE FROM gl.journal_line WHERE journal_id = j.id;
  DELETE FROM gl.journal_reference WHERE journal_id = j.id;
  DELETE FROM gl.journal WHERE id = j.id;
  INSERT INTO gl.audit_event (action, journal_id, detail)
    VALUES ('discard_draft', j.id, jsonb_build_object('entity', j.legal_entity_id, 'source_system', j.source_system, 'source_id', j.source_id));
END $$;

-- 'OK', or the first document whose row and audit record disagree. Run gl.verify_audit too: it protects the record.
CREATE FUNCTION gl.verify_attachments(p_entity uuid) RETURNS text
LANGUAGE plpgsql STABLE SET search_path = gl, pg_catalog AS $$
DECLARE bad text;
BEGIN
  SELECT a.id::text INTO bad FROM gl.attachment a
   WHERE a.legal_entity_id = p_entity AND a.status = 'attached' AND NOT EXISTS (
     SELECT 1 FROM gl.audit_event v WHERE v.action = 'attach' AND v.detail->>'attachment' = a.id::text
        AND v.journal_id = a.journal_id AND v.detail = gl.attachment_detail(a))
   LIMIT 1;
  IF FOUND THEN RETURN format('ATTACHMENT_ALTERED (attachment %s)', bad); END IF;
  SELECT v.detail->>'attachment' INTO bad FROM gl.audit_event v
   WHERE v.action = 'attach' AND v.detail->>'entity' = p_entity::text
     AND NOT EXISTS (SELECT 1 FROM gl.audit_event r WHERE r.action = 'remove_attachment'
                      AND r.detail->>'attachment' = v.detail->>'attachment' AND r.chain_seq > v.chain_seq)
     AND NOT EXISTS (SELECT 1 FROM gl.attachment a WHERE a.id::text = v.detail->>'attachment' AND a.status = 'attached')
   LIMIT 1;
  IF FOUND THEN RETURN format('ATTACHMENT_MISSING (attachment %s)', bad); END IF;
  RETURN 'OK';
END $$;

REVOKE EXECUTE ON FUNCTION gl.trg_attachment_guard(), gl.attachment_detail(gl.attachment),
  gl.add_attachment(uuid,uuid,text,text,bigint,bytea), gl.complete_attachment(uuid), gl.remove_attachment(uuid),
  gl.verify_attachments(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.attachment_detail(gl.attachment), gl.add_attachment(uuid,uuid,text,text,bigint,bytea),
  gl.complete_attachment(uuid), gl.remove_attachment(uuid), gl.verify_attachments(uuid) TO ledg_app;
