-- POC-4: durable inbox/outbox (ADR-013). At-least-once delivery, idempotent effects.
CREATE TABLE gl.inbox_event (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  legal_entity_id uuid NOT NULL REFERENCES gl.legal_entity(id),
  source_system text NOT NULL, source_id text NOT NULL, event_type text NOT NULL,
  source_version text NOT NULL,                       -- content hash of the source snapshot
  payload jsonb NOT NULL,
  state text NOT NULL DEFAULT 'received' CHECK (state IN
    ('received','processing','pending_approval','posted','superseded','needs_review','dead')),
  attempts int NOT NULL DEFAULT 0, max_attempts int NOT NULL DEFAULT 3,
  lease_owner text, lease_expires_at timestamptz,
  available_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  journal_id uuid REFERENCES gl.journal(id),
  last_error text,
  received_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
-- duplicate delivery of the same snapshot is a no-op
CREATE UNIQUE INDEX uq_inbox_identity ON gl.inbox_event (legal_entity_id, source_system, source_id, event_type, source_version);
CREATE INDEX ix_inbox_claim ON gl.inbox_event (state, available_at, lease_expires_at) WHERE state IN ('received','processing');

CREATE TABLE gl.outbox_event (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  inbox_event_id bigint NOT NULL UNIQUE REFERENCES gl.inbox_event(id),   -- at most one outbox row per accounting effect
  legal_entity_id uuid NOT NULL,
  payload jsonb NOT NULL,
  state text NOT NULL DEFAULT 'pending' CHECK (state IN ('pending','delivering','delivered')),
  attempts int NOT NULL DEFAULT 0,
  lease_expires_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT clock_timestamp()
);

-- Receive: idempotent insert; a new version supersedes older versions that have produced no accounting effect yet.
CREATE FUNCTION gl.receive_event(p_entity uuid, p_system text, p_id text, p_type text, p_version text, p_payload jsonb)
RETURNS bigint LANGUAGE plpgsql SECURITY DEFINER SET search_path = gl, pg_catalog AS $$
DECLARE new_id bigint; effect_exists boolean;
BEGIN
  INSERT INTO gl.inbox_event(legal_entity_id, source_system, source_id, event_type, source_version, payload)
    VALUES (p_entity, p_system, p_id, p_type, p_version, p_payload)
    ON CONFLICT (legal_entity_id, source_system, source_id, event_type, source_version) DO NOTHING
    RETURNING id INTO new_id;
  IF new_id IS NULL THEN RETURN NULL; END IF;                          -- duplicate delivery
  SELECT EXISTS (SELECT 1 FROM gl.inbox_event WHERE legal_entity_id = p_entity AND source_system = p_system
                   AND source_id = p_id AND event_type = p_type AND id <> new_id AND state IN ('posted','pending_approval'))
    INTO effect_exists;
  IF effect_exists THEN
    UPDATE gl.inbox_event SET state = 'needs_review', last_error = 'source changed after accounting effect' WHERE id = new_id;
  ELSE
    UPDATE gl.inbox_event SET state = 'superseded', last_error = 'superseded by id ' || new_id
     WHERE legal_entity_id = p_entity AND source_system = p_system AND source_id = p_id AND event_type = p_type
       AND id <> new_id AND state IN ('received','processing');
  END IF;
  RETURN new_id;
END $$;
REVOKE EXECUTE ON FUNCTION gl.receive_event(uuid,text,text,text,text,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION gl.receive_event(uuid,text,text,text,text,jsonb) TO ledg_app;
GRANT SELECT, UPDATE ON gl.inbox_event TO ledg_app;
GRANT SELECT, INSERT, UPDATE ON gl.outbox_event TO ledg_app;
