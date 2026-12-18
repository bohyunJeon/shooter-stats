#!/usr/bin/env bash
# 컨테이너 안에서 db/migrations/*.sql 을 파일 이름 순서대로 적용한다.
# compose 의 migrate 서비스가 실행하고, 로컬에서는 db/apply.sh 가 이 서비스를 부른다.
# 모든 마이그레이션은 여러 번 실행해도 안전하게(idempotent) 작성되어 있다.
set -euo pipefail
: "${MSSQL_SA_PASSWORD:?MSSQL_SA_PASSWORD 가 필요합니다}"
DB="${DB_NAME:-ShooterStats}"
HOST="${DB_HOST:-db}"

# -I: QUOTED_IDENTIFIER ON (계산 열 인덱스·MERGE에 필요)
sql() { /opt/mssql-tools18/bin/sqlcmd -S "$HOST" -U sa -P "$MSSQL_SA_PASSWORD" -C -I -b "$@"; }

echo "▶ 데이터베이스 $DB 생성 (없을 때만)"
sql -d master -Q "IF DB_ID('$DB') IS NULL CREATE DATABASE [$DB];"

for f in /db/migrations/*.sql; do
  echo "▶ ${f#/}"
  sql -d "$DB" -i "$f"
done

echo "✔ 마이그레이션 완료"
