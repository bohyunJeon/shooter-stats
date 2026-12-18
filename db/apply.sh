#!/usr/bin/env bash
# db/migrations/*.sql 을 파일 이름 순서대로 적용합니다.
# 모든 마이그레이션은 여러 번 실행해도 안전하게(idempotent) 작성되어 있습니다.
set -euo pipefail

cd "$(dirname "$0")/.."
if [[ -f .env ]]; then set -a; source .env; set +a; fi
: "${MSSQL_SA_PASSWORD:?.env 파일에 MSSQL_SA_PASSWORD를 설정하세요}"

# -I: QUOTED_IDENTIFIER ON (계산 열 인덱스·MERGE에 필요)
sql() {
  docker compose exec -T db /opt/mssql-tools18/bin/sqlcmd \
    -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -I -b "$@"
}

echo "▶ 데이터베이스 생성 (없을 때만)"
sql -d master -Q "IF DB_ID('ShooterStats') IS NULL CREATE DATABASE ShooterStats;"

for f in db/migrations/*.sql; do
  echo "▶ $f"
  sql -d ShooterStats -i "/$f"
done

echo "✔ 마이그레이션 완료"
