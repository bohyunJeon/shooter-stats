-- 성능 실험 Before 측정용: V005의 보조 인덱스를 지운다.
-- 사용: docker compose exec -T db /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -I -d ShooterStats -i /db/perf/drop_perf_indexes.sql
DROP INDEX IF EXISTS IX_MatchParticipant_Player_Match ON dbo.MatchParticipant;
DROP INDEX IF EXISTS IX_PlayerSeasonStat_Rank ON dbo.PlayerSeasonStat;
DROP INDEX IF EXISTS IX_KillEvent_Killer_Match ON dbo.KillEvent;
