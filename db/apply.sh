#!/usr/bin/env bash
# 로컬에서 마이그레이션을 다시 적용한다. 실제 작업은 compose 의 migrate 서비스(db/migrate.sh)가 한다.
#   ./db/apply.sh                         ShooterStats DB에 적용
#   DB_NAME=ShooterStats_Bench ./db/apply.sh   다른 DB에 적용 (성능 실험용 벤치 DB 등)
# db 서비스가 떠 있어야 한다 (docker compose up -d db).
set -euo pipefail
cd "$(dirname "$0")/.."
docker compose run --rm --no-deps -e DB_NAME="${DB_NAME:-ShooterStats}" migrate
