#!/usr/bin/env bash
# Restore drill on this machine, with the built image: back up one deployment, restore into a fresh Supabase
# PostgreSQL, verify, export, import into a third. Storage and the off-site remote are stand-ins.
#   docker build -t ledg:drill . && bash scripts/drill/restore-drill.sh
set -euo pipefail
export MSYS_NO_PATHCONV=1
cd "$(dirname "$0")/../.."
here=$(pwd -W 2>/dev/null || pwd)
image=${LEDG_IMAGE:-ledg:drill}
pgimage=${LEDG_DRILL_PG:-public.ecr.aws/supabase/postgres:17.12.0.006}
net=ledg-drill
containers=(drill-source drill-fresh drill-import drill-store-a drill-store-b drill-store-c)
password=$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')

cleanup() { docker rm -f "${containers[@]}" >/dev/null 2>&1 || true; docker volume rm -f drill-vault >/dev/null 2>&1 || true; docker network rm $net >/dev/null 2>&1 || true; }
trap cleanup EXIT
cleanup
docker network create $net >/dev/null
docker volume create drill-vault >/dev/null
docker run --rm -u root -v drill-vault:/vault --entrypoint chown "$image" -R app /vault

database() { docker run -d --name "$1" --network $net -e POSTGRES_PASSWORD=$password "$pgimage" >/dev/null; }
storage() { docker run -d --name "$1" --network $net -v "$here/scripts/drill/storage-stand-in.js:/s.js:ro" node:22 node /s.js >/dev/null; }
# the image's first start restarts the server once, so wait for a TCP connection that answers twice
wait_for() { local n=0; for _ in $(seq 90); do if docker exec -e PGPASSWORD=$password "$1" psql -h 127.0.0.1 -U postgres -d postgres -tAc 'select 1' >/dev/null 2>&1; then n=$((n+1)); [ $n -ge 3 ] && return 0; else n=0; fi; sleep 2; done; docker logs "$1" | tail -20; return 1; }
conn() { echo "Host=$1;Port=5432;Database=postgres;Username=$2;Password=$password"; }
sql() { local host=$1 user=$2; shift 2; docker exec -i -e PGPASSWORD=$password "$host" psql -h 127.0.0.1 -U "$user" -d postgres -v ON_ERROR_STOP=1 -qtA "$@"; }

# $1: database host, $2: storage host, rest: the command
ledg() {
  local db=$1 store=$2; shift 2
  docker run --rm -i --network $net -v drill-vault:/vault \
    -e LEDG_MIGRATOR_CONNECTION="$(conn $db postgres)" -e LEDG_RESTORE_CONNECTION="$(conn $db postgres)" \
    -e LEDG_VAULT=offsite:/vault/copies -e RCLONE_CONFIG_OFFSITE_TYPE=local \
    -e LEDG_BACKUP_RECIPIENT="${recipient:-}" -e LEDG_AUTH_ISSUER=https://new.example.test/auth/v1 \
    -e LEDG_STORAGE_URL=http://$store:8000 -e LEDG_STORAGE_SERVICE_KEY=drill-key \
    "$image" "$@"
}
balance() { sql "$1" postgres -c "select a.code, sum(l.func_debit), sum(l.func_credit) from gl.journal_line l join gl.account a on a.id = l.account_id where l.chain_seq is not null group by a.code order by a.code"; }
acl() { sql "$1" postgres -c "select n.nspname, p.proname, p.proacl::text from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname in ('gl','iam','ops') order by 1,2,3
  ; select table_schema, table_name, privilege_type from information_schema.role_table_grants where grantee = 'ledg_app' order by 1,2,3
  ; select table_schema, table_name, column_name, privilege_type from information_schema.column_privileges where grantee = 'ledg_app' order by 1,2,3,4"; }
step() { echo; echo "== $*"; }

step "source deployment: migrate, provision, make books"
database drill-source; storage drill-store-a; storage drill-store-b; storage drill-store-c
wait_for drill-source
docker run --rm --entrypoint age-keygen "$image" > .drill-key 2>/dev/null
trap 'cleanup; rm -f .drill-key' EXIT
recipient=$(sed -n 's/^# public key: //p' .drill-key)
ledg drill-source drill-store-a migrate
sql drill-source postgres -c "ALTER ROLE ledg_app LOGIN PASSWORD '$password'"
sql drill-source postgres -c "INSERT INTO iam.app_user(issuer, subject, email, is_admin) VALUES ('https://old.example.test/auth/v1', 'old-subject', 'admin@example.test', true)"
object=$(sql drill-source ledg_app < scripts/drill/books.sql | sed -n 's/^PATH=//p')
printf 'drill receipt\n' | docker exec -i drill-store-a sh -c "mkdir -p /tmp/objects/${object%/*} && cat > /tmp/objects/$object"

step "nightly job: dump, documents, digests, alarms"
ledg drill-source drill-store-a job nightly
docker run --rm -v drill-vault:/vault --entrypoint find "$image" /vault/copies -type f

step "restore into a fresh project"
database drill-fresh; wait_for drill-fresh
key() { docker run --rm -i --network $net -v drill-vault:/vault -v "$here/.drill-key:/key:ro" \
  -e LEDG_MIGRATOR_CONNECTION="$(conn drill-fresh postgres)" -e LEDG_RESTORE_CONNECTION="$(conn drill-fresh postgres)" \
  -e LEDG_VAULT=offsite:/vault/copies -e RCLONE_CONFIG_OFFSITE_TYPE=local \
  -e LEDG_STORAGE_URL=http://drill-store-b:8000 -e LEDG_STORAGE_SERVICE_KEY=drill-key "$image" "$@"; }
key restore /key
ledg drill-fresh drill-store-b migrate
sql drill-fresh postgres -c "ALTER ROLE ledg_app LOGIN PASSWORD '$password'"
key restore-documents /key
ledg drill-fresh drill-store-b relink-user admin@example.test new-subject
ledg drill-fresh drill-store-b verify

step "compare with the source"
diff <(balance drill-source) <(balance drill-fresh) && echo "trial balance: same"
diff <(acl drill-source) <(acl drill-fresh) && echo "privileges: same"
test "$(docker exec drill-store-b cat /tmp/objects/$object)" = "drill receipt" && echo "document: same"
sql drill-fresh ledg_app -c "select gl.reopen_period((select period_id from gl.period_close limit 1), 'drill')" >/dev/null && echo "application role can work"

step "an alarm fails the job"
if out=$(docker run --rm --network $net -e LEDG_MIGRATOR_CONNECTION="$(conn drill-source postgres)" -e LEDG_DB_SIZE_LIMIT_MB=1 "$image" job check 2>&1); then echo "FAILED: no alarm"; exit 1; fi
grep -q "ALARM database-size" <<<"$out" && echo "alarm raised, exit code not zero"

step "full export, then import into an empty instance"
database drill-import; wait_for drill-import
docker run --rm -i --network $net -v drill-vault:/vault -e LEDG_MIGRATOR_CONNECTION="$(conn drill-source postgres)" \
  -e LEDG_STORAGE_URL=http://drill-store-a:8000 -e LEDG_STORAGE_SERVICE_KEY=drill-key "$image" export /vault/export.zip
ledg drill-import drill-store-c import /vault/export.zip
sql drill-import postgres -c "ALTER ROLE ledg_app LOGIN PASSWORD '$password'"
diff <(balance drill-source) <(balance drill-import) && echo "trial balance: same"
ledg drill-source drill-store-a evidence /vault/evidence.zip && echo "evidence pack written"

step "tampering with the restored books must fail verification"
sql drill-fresh postgres -c "ALTER TABLE gl.journal DISABLE TRIGGER USER; UPDATE gl.journal SET description = 'changed' WHERE status = 'posted'; ALTER TABLE gl.journal ENABLE TRIGGER USER"
if ledg drill-fresh drill-store-b verify; then echo "FAILED: tampering was not found"; exit 1; fi

echo; echo "DRILL PASSED"
