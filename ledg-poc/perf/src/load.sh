#!/bin/sh
# usage: load.sh <db> <dir>   -- replays *.sql in filename order, continues past errors, logs which file each error came from
db=$1; dir=$2; out=perf/src/$db.sql
docker exec ledg-poc-pg psql -U postgres -c "DROP DATABASE IF EXISTS $db" -c "CREATE DATABASE $db" >/dev/null
docker exec -i ledg-poc-pg psql -U postgres -d $db -q < perf/src/00_supabase_stub.sql >/dev/null 2>perf/src/$db.stub.err
: > $out
for f in $(ls $dir/*.sql | sort); do echo "\echo @@FILE $(basename $f)" >> $out; cat $f >> $out; echo >> $out; done
docker exec -i ledg-poc-pg psql -U postgres -d $db -q -v ON_ERROR_STOP=0 < $out > perf/src/$db.log 2>&1
grep -c "ERROR" perf/src/$db.log
