#!/bin/bash
# Runs all four test projects as built. Database suites strictly one after the other. No filter, nothing excluded.
E=$1; cd "$2"
export DHARMA_TEST_MYSQL="Server=127.0.0.1;Port=3307;User=root;Password=<password from docker-compose.test.yml>;" DHARMA_TEST_REDIS="127.0.0.1:6380"
unset DHARMA_TEST_DEV_COPY
( echo "started $(date)"; n=0; while [ ! -f "$E/.stop" ]; do n=$((n+1)); netstat -ano | grep -E "(127\.0\.0\.1|\[::1\]|localhost):(3306|6379) +(ESTABLISHED|SYN_SENT|TIME_WAIT)" | sed "s/^/$(date +%T) /"; sleep 1; done; echo "polls: $n, ended $(date)" ) > "$E/dev-port-watch.txt" 2>&1 &
t(){ local s=$(date +%s); dotnet test tests/Dharma.$1.Tests --no-build --nologo --logger "trx;LogFileName=$E/$1.trx" "${@:2}" > "$E/$1.log" 2>&1; echo "$1 exit=$? seconds=$(( $(date +%s)-s ))" >> "$E/run-summary.txt"; }
t Unit & U=$!; t Architecture & A=$!; wait $U $A
t Admin.Api
t Integration -- xUnit.ParallelizeTestCollections=false
touch "$E/.stop"; wait; rm -f "$E/.stop"; cat "$E/run-summary.txt"
