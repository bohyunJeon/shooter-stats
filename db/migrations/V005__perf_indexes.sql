-- V005: 조회 성능용 보조 인덱스
-- 성능 실험의 Before를 잴 때는 db/perf/drop_perf_indexes.sql 로 지운 뒤 측정하고,
-- After는 이 파일을 다시 적용해 측정한다(db/apply.sh 재실행).
SET NOCOUNT ON;

-- 최근 매치 조회: (PlayerId, MatchId DESC) + 성적 컬럼 INCLUDE → Key Lookup 없이 읽는다.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_MatchParticipant_Player_Match')
    CREATE INDEX IX_MatchParticipant_Player_Match
        ON dbo.MatchParticipant (PlayerId, MatchId DESC)
        INCLUDE (Team, Kills, Deaths, Assists, Headshots, ShotsFired, ShotsHit, DamageDealt, IsWin);

-- 시즌 랭킹: 계산 열 RankPoint로 정렬된 순서대로 읽는다. (V006에서 키에 PlayerId를 추가해 다시 만든다)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PlayerSeasonStat_Rank')
    CREATE INDEX IX_PlayerSeasonStat_Rank
        ON dbo.PlayerSeasonStat (SeasonId, RankPoint DESC)
        INCLUDE (Matches, Wins, Kills, Deaths, Assists, Headshots);

-- 무기별 통계·원거리 헤드샷 탐지: 킬러 기준 조회.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_KillEvent_Killer_Match')
    CREATE INDEX IX_KillEvent_Killer_Match
        ON dbo.KillEvent (KillerId, MatchId)
        INCLUDE (Weapon, IsHeadshot, DistanceM);
