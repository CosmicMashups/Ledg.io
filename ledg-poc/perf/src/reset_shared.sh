#!/bin/sh
docker exec ledg-poc-pg psql -U postgres -c "DROP DATABASE IF EXISTS src_shared" -c "CREATE DATABASE src_shared TEMPLATE src_expensio" >/dev/null 2>&1
docker exec -i ledg-poc-pg psql -U postgres -d src_shared -q -v ON_ERROR_STOP=0 < perf/src/src_hris.sql > perf/src/src_shared_hris.log 2>&1
grep -c ERROR perf/src/src_shared_hris.log
