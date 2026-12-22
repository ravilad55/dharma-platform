#!/bin/bash
# Read-only snapshot of the isolated Test stack. usage: snapshot.sh <before|after> (run in the evidence folder)
q(){ MSYS_NO_PATHCONV=1 docker exec -i -e MYSQL_PWD="$(cat /c/Users/RaviLad/AppData/Local/Temp/claude/s/069130152119/scratchpad/deliver/pw)" "$M" mysql -uroot -N -B --default-character-set=utf8mb4; }
set -u
P=$1; M=dharma-test-mysql-1; RC=dharma-test-redis-1
{ echo "server_uuid|version|hostname|current_user|port-in-container"; echo "SELECT @@server_uuid,@@version,@@hostname,CURRENT_USER(),@@port;" | q; docker port $M; docker port $RC; docker inspect -f '{{.Name}} id={{printf "%.12s" .Id}} project={{index .Config.Labels "com.docker.compose.project"}} started={{.State.StartedAt}} mounts={{range .Mounts}}{{.Name}} {{end}}' $M $RC; } > identity-$P.txt
echo "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT IN ('information_schema','performance_schema') ORDER BY 1;" | q > databases-$P.txt
echo "SELECT user,host,plugin,SHA2(CONCAT_WS('|',authentication_string),256),account_locked FROM mysql.user ORDER BY 1,2;" | q > accounts-$P.txt
echo "SELECT CONCAT('SHOW GRANTS FOR ',QUOTE(user),'@',QUOTE(host),';') FROM mysql.user ORDER BY 1;" | q | q | sort > grants-$P.txt
echo "SELECT 'partial_revokes',@@partial_revokes UNION ALL SELECT 'mandatory_roles',@@mandatory_roles UNION ALL SELECT 'read_only',@@read_only;SELECT variable_name,variable_value FROM performance_schema.persisted_variables;" | q > globals-$P.txt
SYS="('information_schema','performance_schema','mysql','sys')"
echo "SELECT table_schema,table_name,column_name,ordinal_position,column_type,is_nullable,COALESCE(column_default,'~'),extra FROM information_schema.columns WHERE table_schema NOT IN $SYS ORDER BY 1,2,4;SELECT trigger_schema,trigger_name,MD5(action_statement) FROM information_schema.triggers WHERE trigger_schema NOT IN $SYS ORDER BY 1,2;SELECT routine_schema,routine_name,MD5(routine_definition) FROM information_schema.routines WHERE routine_schema NOT IN $SYS ORDER BY 1,2;SELECT table_schema,table_name,index_name,seq_in_index,column_name,non_unique FROM information_schema.statistics WHERE table_schema NOT IN $SYS ORDER BY 1,2,3,4;" | q > schema-$P.txt
echo "SELECT CONCAT('CHECKSUM TABLE \`',table_schema,'\`.\`',table_name,'\`;') FROM information_schema.tables WHERE table_type='BASE TABLE' AND table_schema NOT IN $SYS ORDER BY table_schema,table_name;" | q | q > checksums-$P.txt
MSYS_NO_PATHCONV=1 docker exec $RC redis-cli --scan | sort > redis-keys-$P.txt
MSYS_NO_PATHCONV=1 docker exec $RC redis-cli INFO server | grep -E "run_id|redis_version|tcp_port" | tr -d '\r' > redis-identity-$P.txt
MSYS_NO_PATHCONV=1 docker exec $RC redis-cli INFO keyspace | tr -d '\r' >> redis-identity-$P.txt
# Development: Docker's own counters only, no connection.
docker stats --no-stream --format '{{.Name}} NetIO={{.NetIO}}' dharma-mysql-1 dharma-redis-1 > dev-container-counters-$P.txt
docker inspect -f '{{.Name}} id={{printf "%.12s" .Id}} started={{.State.StartedAt}} project={{index .Config.Labels "com.docker.compose.project"}} mounts={{range .Mounts}}{{.Name}} {{end}}' dharma-mysql-1 dharma-redis-1 >> dev-container-counters-$P.txt
wc -l *-$P.txt
