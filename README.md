# Shooter Stats

[![CI](https://github.com/bohyunJeon/shooter-stats/actions/workflows/ci.yml/badge.svg)](https://github.com/bohyunJeon/shooter-stats/actions/workflows/ci.yml)

가상의 슈팅 게임 매치 로그로 **플레이어 전적·시즌 랭킹**을 제공하고, **규칙 기반으로 이상 플레이를 탐지**하는 웹 서비스입니다.
ASP.NET Core(C#) + MSSQL Stored Procedure + Next.js(SSR)로 만듭니다.

> 실제 게임과 무관한 가상 데이터입니다. 모든 데이터는 `ShooterStats.Generator`가 만듭니다.

## 구조

```
db/
  migrations/      V001 스키마 · V002 기준 데이터 · V003 집계·조회 SP · V004 탐지·검토 SP · V005 성능 인덱스
  perf/            성능 실험용 SQL (Before 쿼리, 인덱스 제거)
  apply.sh         마이그레이션 적용 (여러 번 실행해도 안전)
src/
  ShooterStats.Api/        ASP.NET Core Minimal API (EF Core: 단건 조회·CRUD / Dapper: SP 호출)
  ShooterStats.Generator/  가상 매치·킬 로그 생성 → SqlBulkCopy 적재 → 시즌 전적 증분 갱신
web/                       Next.js (App Router, SSR) 전적 검색·랭킹 화면
```

| 흐름 | 경로 |
| --- | --- |
| 조회 | 브라우저 → Next.js(SSR) → `/api/v1` → MSSQL |
| 적재 | 생성기 → SqlBulkCopy → `usp_RefreshSeasonStats` → (`--detect`) `usp_DetectSuspiciousPlayers` |

## 준비물

- .NET SDK 11 (프로젝트 대상: net11.0)
- Docker Desktop — Apple Silicon이면 Settings → General → **Use Rosetta for x86_64/amd64 emulation** 을 켜 주세요 (SQL Server 이미지는 amd64 전용).
- Node.js + pnpm

## 실행

```bash
# 1) DB
cp .env.example .env            # 비밀번호를 바꾸고 싶으면 .env 수정
docker compose up -d            # SQL Server 2022 (Developer)
./db/apply.sh                   # 스키마·SP 적용

# 2) 데이터 생성·적재 (플레이어 1만 / 매치 10만 / 이상 플레이어 30명, 탐지까지)
export ConnectionStrings__Default="Server=localhost,1433;Database=ShooterStats;User Id=sa;Password=<.env의 비밀번호>;TrustServerCertificate=True"
dotnet run --project src/ShooterStats.Generator -- --players 10000 --matches 100000 --cheaters 30 --detect

# 3) API (http://localhost:5080, OpenAPI: /openapi/v1.json)
export Admin__ApiKey="<아무 긴 문자열>"
dotnet run --project src/ShooterStats.Api

# 4) 웹 (http://localhost:3000)
cd web && cp .env.local.example .env.local && pnpm install && pnpm dev
```

생성기 옵션: `--players` `--matches` `--season` `--cheaters` `--seed` `--chunk` `--detect` `--planted-out`
같은 `--seed`로 다시 돌리면 같은 플레이어가 이상 패턴으로 뽑힙니다. 심어 둔 목록은 `data/planted_cheaters.csv`에 남습니다.

## API

| 메서드 | 경로 | 설명 | 처리 |
| --- | --- | --- | --- |
| GET | `/api/v1/players?nickname=` | 닉네임 접두어 검색 | EF Core |
| GET | `/api/v1/players/{id}/summary?season=&recent=` | 시즌 요약 + 최근 매치 | `usp_GetPlayerSummary` |
| GET | `/api/v1/players/{id}/matches?cursor=&size=` | 매치 기록 (커서 페이징) | EF Core |
| GET | `/api/v1/players/{id}/weapons?season=` | 무기별 통계 | `usp_GetPlayerWeaponStats` |
| GET | `/api/v1/matches/{id}` | 매치 상세 | EF Core |
| GET | `/api/v1/seasons/{id}/ranking?page=&size=` | 시즌 랭킹 (30초 캐시) | `usp_GetSeasonRanking` |
| GET | `/api/v1/admin/suspicions?status=&rule=&seasonId=` | 탐지 목록 | EF Core |
| PATCH | `/api/v1/admin/suspicions/{id}` | 확정·오탐 처리 (rowVersion 낙관적 동시성) | `usp_ReviewSuspicion` |
| GET / PUT | `/api/v1/admin/rules`, `/api/v1/admin/rules/{id}` | 탐지 규칙 조회·임계값 변경 | EF Core |
| POST | `/api/v1/admin/detections/run?seasonId=` | 탐지 수동 실행 | `usp_DetectSuspiciousPlayers` |

관리자 API는 `X-Admin-Key` 헤더가 필요합니다. 오류는 RFC 7807 ProblemDetails로 응답하며, SP의 `THROW 504xx`는 HTTP 4xx로 바뀝니다.

## CI

GitHub Actions (`.github/workflows/ci.yml`)가 push·PR마다 세 job을 돌립니다.

| job | 내용 |
| --- | --- |
| .NET 빌드 | Release 빌드, 경고를 오류로 처리 |
| 웹 타입 검사·빌드 | `pnpm typecheck` + `next build` |
| DB 마이그레이션·API 통합 검증 | SQL Server 컨테이너 → 마이그레이션 2회 적용(재실행 안전성) → 소규모 데이터 생성·탐지 → API 실행 → `scripts/smoke.sh` |

`scripts/smoke.sh`는 로컬에서도 쓸 수 있습니다: `ADMIN_KEY=<Admin__ApiKey 값> ./scripts/smoke.sh`

## 이상 플레이 탐지

| 규칙 | 기준 (시작값, `DetectionRule`에서 조정) | 생성기가 심는 패턴 |
| --- | --- | --- |
| `HS_RATIO_OUTLIER` | 헤드샷 비율 z > 3 (킬 100 이상) | Aim |
| `ACCURACY_OUTLIER` | 명중률 z > 3 (발사 1,000 이상) | Aim |
| `KDA_SPIKE` | 최근 10경기 KDA ≥ 직전 50경기 × 2 | Spike (시즌 마지막 10%만) |
| `LONG_RANGE_HS` | 100m 이상 헤드샷 비율 z > 3 | Aim, Spike |
| `WIN_TRADING` | 한 상대 데스의 50% 이상을 한 명이 가져감 | Booster ↔ Feeder |

## 성능 실험 (5일차에 채움)

| 실험 | Before | After | 결과 |
| --- | --- | --- | --- |
| 대량 적재 | 건별 INSERT | SqlBulkCopy | _측정 예정_ |
| 시즌 랭킹 | 원본 GROUP BY (`db/perf/baseline_queries.sql`) | 집계 테이블 + 인덱스 | _측정 예정_ |
| 최근 매치 | 인덱스 없음 (`drop_perf_indexes.sql`) | 커버링 인덱스 | _측정 예정_ |
| 집계 갱신 | `usp_RebuildSeasonStats` | `usp_RefreshSeasonStats` (증분 MERGE) | _측정 예정_ |

## 진행 상황 (1주 계획)

- [x] 1일차: 스키마·마이그레이션, docker compose, 데이터 생성기
- [x] 2일차 코드: SqlBulkCopy 적재, 집계·랭킹 SP, 조회 API
- [x] 3일차 코드: 탐지 SP·규칙, 탐지 검토 API
- [x] 4일차 코드: Next.js 전적 검색·랭킹 페이지
- [x] 로컬에서 빌드·실행 확인 (적재 10만 매치·킬 로그 550만 건 55초)
- [ ] 3일차: SP 통합 테스트 (xUnit + Testcontainers)
- [x] 4일차: GitHub Actions CI (빌드·웹 빌드·DB 통합 스모크 테스트)
- [ ] 5일차: 성능 전후 측정, 탐지 재현율·정밀도, README 수치 정리 (여유 시 Azure 배포)
