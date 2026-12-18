# Shooter Stats

[![CI](https://github.com/bohyunJeon/shooter-stats/actions/workflows/ci.yml/badge.svg)](https://github.com/bohyunJeon/shooter-stats/actions/workflows/ci.yml)

가상의 슈팅 게임 매치 로그로 **플레이어 전적·시즌 랭킹**을 제공하고, **규칙 기반으로 이상 플레이를 탐지**하는 웹 서비스입니다.
ASP.NET Core(C#) + MSSQL Stored Procedure + Next.js(SSR)로 만듭니다.

> 실제 게임과 무관한 가상 데이터입니다. 모든 데이터는 `ShooterStats.Generator`가 만듭니다.

## 구조

```
db/
  migrations/      V001 스키마 · V002 기준 데이터 · V003 집계·조회 SP · V004 탐지·검토 SP · V005 성능 인덱스 · V006 랭킹 인덱스 키 보강
  perf/            성능 실험용 SQL (Before 쿼리, 인덱스 제거) · results.md (측정 결과)
  apply.sh         마이그레이션 적용 (여러 번 실행해도 안전)
src/
  ShooterStats.Api/        ASP.NET Core Minimal API (EF Core: 단건 조회·CRUD / Dapper: SP 호출)
  ShooterStats.Generator/  가상 매치·킬 로그 생성 → SqlBulkCopy 적재 → 시즌 전적 증분 갱신
  ShooterStats.Perf/       조회·집계 성능 전후 측정 도구 (지연 시간 중앙값·p95, 논리적 읽기)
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

생성기 옵션: `--players` `--matches` `--season` `--cheaters` `--seed` `--chunk` `--detect` `--planted-out` `--insert-mode bulk|row`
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

## 성능 실험

로컬 Docker(Apple Silicon에서 Rosetta로 돌린 SQL Server 2022 Developer)에서 잰 값입니다. 절대값보다 **같은 환경에서의 전후 비율**을 봐 주세요.
데이터: 플레이어 1만 / 매치 10.1만 / 참가 기록 101만 / 킬 로그 556만. 조회 지연 시간은 워밍업 후 반복 실행한 클라이언트 왕복 시간의 중앙값입니다.

| 실험 | Before | After | 결과 |
| --- | --- | --- | --- |
| 대량 적재 (6.6만 행) | 건별 INSERT: 30.7초, 2,169 rows/s | SqlBulkCopy: 0.5초, 121,504 rows/s | **약 56배** |
| 시즌 랭킹 1페이지 | 원본 GROUP BY: 49.4ms, 읽기 5,999 | 집계 테이블 + 정렬 인덱스: 3.3ms, 읽기 120 | **15배**, 읽기 98% 감소 |
| 시즌 랭킹 100페이지 | 원본 GROUP BY: 46.6ms, 읽기 5,999 | 집계 테이블 + 정렬 인덱스: 4.7ms, 읽기 148 | **10배** |
| 최근 매치 20건 | 인덱스 없음: 6.12ms, 읽기 968 | `(PlayerId, MatchId DESC)` 커버링 인덱스: 0.30ms, 읽기 45 | **20배** |
| 시즌 전적 갱신 (1,000매치 배치) | 전체 재계산: 246.0ms, 읽기 111,169 | 증분 MERGE: 138.8ms, 읽기 57,953 | 1.8배 |

해석:
- **대량 적재:** 건별 INSERT는 행마다 왕복과 커밋이 생깁니다. 같은 속도라면 전체 데이터(650만 행) 적재에 약 50분이 걸릴 것을 SqlBulkCopy는 54초에 끝냈습니다 (50분은 측정한 처리량으로 계산한 추정치).
- **랭킹 뒤쪽 페이지 개선:** 처음 측정에서 `usp_GetSeasonRanking`은 1페이지 8.2ms, 100페이지 20.6ms로, 뒤쪽 페이지에서 정렬 인덱스 효과가 없었습니다. 실행 계획을 보니 `RANK()` 계산 후 `ORDER BY RankNo, PlayerId`를 맞추려고 **시즌 전체 행(1만 건)을 매번 Sort** 하고 있었습니다.
  인덱스 키를 `(SeasonId, RankPoint DESC, PlayerId)`로 바꾸고(V006) 정렬을 같은 순서 `RankPoint DESC, PlayerId`로 맞춰, 인덱스를 순서대로 읽다가 OFFSET만큼 건너뛰게 했습니다. Player 조인도 페이지 50행에만 합니다.
  결과: 1페이지 8.2 → 3.3ms, 100페이지 20.6 → 4.7ms. 1·100·200페이지 응답은 동점 1,737그룹을 포함해 수정 전과 같은 것을 대조했습니다.
- **집계 갱신:** 이 데이터에서는 1,000매치 배치가 플레이어의 63%(6,338명)를 건드려 차이가 작습니다. 증분 비용은 배치 크기에, 전체 재계산 비용은 시즌 누적 데이터 크기에 비례하므로 시즌이 길어질수록 차이가 커집니다.

다시 재기:
```bash
# 조회·집계 (결과는 db/perf/results.md). 집계 갱신 실험에는 두 번째 배치가 필요: 생성기를 --matches 1000 으로 한 번 더 실행
dotnet run -c Release --project src/ShooterStats.Perf

# 대량 적재: 빈 벤치 DB를 만들고 모드별로 같은 데이터를 적재
DB_NAME=ShooterStatsBench ./db/apply.sh
ConnectionStrings__Default="...Database=ShooterStatsBench;..." dotnet run -c Release --project src/ShooterStats.Generator -- \
  --players 1000 --matches 1000 --insert-mode row   # 또는 bulk (모드마다 새 DB에서)
```

## 진행 상황 (1주 계획)

- [x] 1일차: 스키마·마이그레이션, docker compose, 데이터 생성기
- [x] 2일차 코드: SqlBulkCopy 적재, 집계·랭킹 SP, 조회 API
- [x] 3일차 코드: 탐지 SP·규칙, 탐지 검토 API
- [x] 4일차 코드: Next.js 전적 검색·랭킹 페이지
- [x] 로컬에서 빌드·실행 확인 (적재 10만 매치·킬 로그 550만 건 55초)
- [ ] 3일차: SP 통합 테스트 (xUnit + Testcontainers)
- [x] 4일차: GitHub Actions CI (빌드·웹 빌드·DB 통합 스모크 테스트)
- [x] 5일차: 성능 전후 측정, README 수치 정리
- [x] 랭킹 뒤쪽 페이지 개선 (전체 행 Sort 제거, 100페이지 20.6 → 4.7ms)
- [ ] 탐지 재현율·정밀도 정리, (여유 시) Azure 배포
