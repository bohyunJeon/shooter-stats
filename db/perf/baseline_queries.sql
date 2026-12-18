-- 성능 실험 Before 쿼리: 집계 테이블 없이 원본에서 바로 계산하는 방식.
-- After(usp_GetSeasonRanking, usp_GetPlayerSummary)와 같은 결과를 내는지 먼저 확인한 뒤 시간을 비교한다.
-- 측정: SSMS / Azure Data Studio 에서 실행계획 포함 + 아래 SET 옵션으로 논리적 읽기·CPU 시간 기록.
SET STATISTICS IO, TIME ON;

DECLARE @SeasonId INT = 1, @Page INT = 1, @Size INT = 50, @PlayerId INT = 1;

-- (1) 시즌 랭킹: 원본 GROUP BY
WITH agg AS (
    SELECT mp.PlayerId,
           SUM(CAST(mp.IsWin AS INT)) AS Wins,
           SUM(CAST(mp.Kills AS INT)) AS Kills,
           SUM(CAST(mp.Deaths AS INT)) AS Deaths,
           SUM(CAST(mp.Assists AS INT)) AS Assists
    FROM dbo.GameMatch m
    JOIN dbo.MatchParticipant mp ON mp.MatchId = m.MatchId
    WHERE m.SeasonId = @SeasonId
    GROUP BY mp.PlayerId
)
SELECT RANK() OVER (ORDER BY Wins * 25 + Kills * 2 + Assists - Deaths DESC) AS RankNo, a.PlayerId, p.Nickname,
       Wins * 25 + Kills * 2 + Assists - Deaths AS RankPoint
FROM agg a JOIN dbo.Player p ON p.PlayerId = a.PlayerId
ORDER BY RankNo, a.PlayerId
OFFSET (@Page - 1) * @Size ROWS FETCH NEXT @Size ROWS ONLY;

-- (2) 최근 매치 20건: 인덱스 유무만 바꿔 같은 쿼리를 비교한다 (drop_perf_indexes.sql ↔ V005).
SELECT TOP (20) mp.MatchId, m.StartedAt, mp.Kills, mp.Deaths, mp.Assists, mp.IsWin
FROM dbo.MatchParticipant mp
JOIN dbo.GameMatch m ON m.MatchId = mp.MatchId
WHERE mp.PlayerId = @PlayerId AND m.SeasonId = @SeasonId
ORDER BY mp.MatchId DESC;

SET STATISTICS IO, TIME OFF;
