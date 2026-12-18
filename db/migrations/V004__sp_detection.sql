-- V004: 이상 플레이 탐지·검토 Stored Procedure
SET NOCOUNT ON;
GO

-- 활성 규칙을 읽어 의심 플레이어를 SuspicionEvent에 기록한다.
-- @WindowEnd: 판정에 쓴 데이터의 마지막 시각. 생략하면 시즌의 마지막 매치 시각.
-- 같은 (플레이어, 규칙, 시즌, WindowEnd)는 한 번만 기록된다. 결과: 새로 기록한 건수.
CREATE OR ALTER PROCEDURE dbo.usp_DetectSuspiciousPlayers
    @SeasonId  INT,
    @WindowEnd DATETIME2(0) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @WindowEnd IS NULL
        SELECT @WindowEnd = MAX(StartedAt) FROM dbo.GameMatch WHERE SeasonId = @SeasonId;

    IF @WindowEnd IS NULL
    BEGIN
        SELECT CAST(0 AS INT) AS Inserted;
        RETURN;
    END;

    CREATE TABLE #hit (PlayerId INT NOT NULL, RuleId INT NOT NULL, Score DECIMAL(9,3) NOT NULL);

    DECLARE @RuleId INT, @Threshold DECIMAL(9,3), @MinSample INT;

    -- 1) 시즌 헤드샷 비율 이상치 (z-score)
    SET @RuleId = NULL;
    SELECT @RuleId = RuleId, @Threshold = Threshold, @MinSample = MinSample
    FROM dbo.DetectionRule WHERE Code = 'HS_RATIO_OUTLIER' AND IsEnabled = 1;
    IF @RuleId IS NOT NULL
    BEGIN
        WITH x AS (
            SELECT PlayerId, CAST(Headshots AS FLOAT) / Kills AS v
            FROM dbo.PlayerSeasonStat
            WHERE SeasonId = @SeasonId AND Kills >= @MinSample
        ), z AS (
            SELECT PlayerId, (v - AVG(v) OVER ()) / NULLIF(STDEV(v) OVER (), 0) AS zs FROM x
        )
        INSERT #hit (PlayerId, RuleId, Score)
        SELECT PlayerId, @RuleId, CAST(zs AS DECIMAL(9,3)) FROM z WHERE zs > @Threshold;
    END;

    -- 2) 명중률 이상치 (z-score)
    SET @RuleId = NULL;
    SELECT @RuleId = RuleId, @Threshold = Threshold, @MinSample = MinSample
    FROM dbo.DetectionRule WHERE Code = 'ACCURACY_OUTLIER' AND IsEnabled = 1;
    IF @RuleId IS NOT NULL
    BEGIN
        WITH x AS (
            SELECT PlayerId, CAST(ShotsHit AS FLOAT) / ShotsFired AS v
            FROM dbo.PlayerSeasonStat
            WHERE SeasonId = @SeasonId AND ShotsFired >= @MinSample
        ), z AS (
            SELECT PlayerId, (v - AVG(v) OVER ()) / NULLIF(STDEV(v) OVER (), 0) AS zs FROM x
        )
        INSERT #hit (PlayerId, RuleId, Score)
        SELECT PlayerId, @RuleId, CAST(zs AS DECIMAL(9,3)) FROM z WHERE zs > @Threshold;
    END;

    -- 3) 최근 10경기 KDA가 직전 50경기 KDA보다 급등 (계정 공유·대리 플레이 의심)
    SET @RuleId = NULL;
    SELECT @RuleId = RuleId, @Threshold = Threshold, @MinSample = MinSample
    FROM dbo.DetectionRule WHERE Code = 'KDA_SPIKE' AND IsEnabled = 1;
    IF @RuleId IS NOT NULL
    BEGIN
        WITH r AS (
            SELECT mp.PlayerId, mp.Kills, mp.Deaths, mp.Assists,
                   -- '최근'은 매치 시작 시각 기준이다. MatchId는 적재 순서라, 과거 매치를 나중에 적재(백필)하면 시간 순서와 어긋난다.
                   ROW_NUMBER() OVER (PARTITION BY mp.PlayerId ORDER BY m.StartedAt DESC, mp.MatchId DESC) AS rn
            FROM dbo.MatchParticipant mp
            JOIN dbo.GameMatch m ON m.MatchId = mp.MatchId
            WHERE m.SeasonId = @SeasonId AND m.StartedAt <= @WindowEnd
        ), a AS (
            SELECT PlayerId,
                   COUNT(*) AS n,
                   CAST(SUM(CASE WHEN rn <= 10 THEN Kills + Assists ELSE 0 END) AS FLOAT)
                       / (SUM(CASE WHEN rn <= 10 THEN Deaths ELSE 0 END) + 1) AS recentKda,
                   CAST(SUM(CASE WHEN rn > 10 THEN Kills + Assists ELSE 0 END) AS FLOAT)
                       / (SUM(CASE WHEN rn > 10 THEN Deaths ELSE 0 END) + 1)  AS prevKda
            FROM r
            WHERE rn <= 60
            GROUP BY PlayerId
        )
        INSERT #hit (PlayerId, RuleId, Score)
        SELECT PlayerId, @RuleId, CAST(recentKda / prevKda AS DECIMAL(9,3))
        FROM a
        WHERE n >= @MinSample AND prevKda > 0 AND recentKda / prevKda >= @Threshold;
    END;

    -- 4) 100m 이상 원거리 헤드샷 비율 이상치 (z-score)
    SET @RuleId = NULL;
    SELECT @RuleId = RuleId, @Threshold = Threshold, @MinSample = MinSample
    FROM dbo.DetectionRule WHERE Code = 'LONG_RANGE_HS' AND IsEnabled = 1;
    IF @RuleId IS NOT NULL
    BEGIN
        WITH k AS (
            SELECT ke.KillerId AS PlayerId, COUNT(*) AS n, SUM(CAST(ke.IsHeadshot AS INT)) AS hs
            FROM dbo.KillEvent ke
            JOIN dbo.GameMatch m ON m.MatchId = ke.MatchId
            WHERE m.SeasonId = @SeasonId AND m.StartedAt <= @WindowEnd AND ke.DistanceM >= 100
            GROUP BY ke.KillerId
        ), x AS (
            SELECT PlayerId, CAST(hs AS FLOAT) / n AS v FROM k WHERE n >= @MinSample
        ), z AS (
            SELECT PlayerId, (v - AVG(v) OVER ()) / NULLIF(STDEV(v) OVER (), 0) AS zs FROM x
        )
        INSERT #hit (PlayerId, RuleId, Score)
        SELECT PlayerId, @RuleId, CAST(zs AS DECIMAL(9,3)) FROM z WHERE zs > @Threshold;
    END;

    -- 5) 한 상대의 데스를 한 플레이어가 지나치게 많이 가져감 (승률 조작·작업 의심)
    SET @RuleId = NULL;
    SELECT @RuleId = RuleId, @Threshold = Threshold, @MinSample = MinSample
    FROM dbo.DetectionRule WHERE Code = 'WIN_TRADING' AND IsEnabled = 1;
    IF @RuleId IS NOT NULL
    BEGIN
        WITH pair AS (
            SELECT ke.KillerId, ke.VictimId, COUNT(*) AS n
            FROM dbo.KillEvent ke
            JOIN dbo.GameMatch m ON m.MatchId = ke.MatchId
            WHERE m.SeasonId = @SeasonId AND m.StartedAt <= @WindowEnd
            GROUP BY ke.KillerId, ke.VictimId
        ), deaths AS (
            SELECT VictimId, SUM(n) AS total FROM pair GROUP BY VictimId
        ), x AS (
            SELECT p.KillerId AS PlayerId, CAST(p.n AS FLOAT) / d.total AS share
            FROM pair p
            JOIN deaths d ON d.VictimId = p.VictimId
            WHERE p.n >= @MinSample
        )
        INSERT #hit (PlayerId, RuleId, Score)
        SELECT PlayerId, @RuleId, CAST(MAX(share) AS DECIMAL(9,3))
        FROM x
        WHERE share >= @Threshold
        GROUP BY PlayerId;
    END;

    INSERT dbo.SuspicionEvent (PlayerId, RuleId, SeasonId, WindowEnd, Score)
    SELECT h.PlayerId, h.RuleId, @SeasonId, @WindowEnd, h.Score
    FROM #hit h
    WHERE NOT EXISTS (
        SELECT 1 FROM dbo.SuspicionEvent e WITH (UPDLOCK, HOLDLOCK)
        WHERE e.PlayerId = h.PlayerId AND e.RuleId = h.RuleId
          AND e.SeasonId = @SeasonId AND e.WindowEnd = @WindowEnd
    );

    SELECT @@ROWCOUNT AS Inserted;
END;
GO

-- 탐지 건 확정·오탐 처리. @RowVer로 낙관적 동시성을 검사한다.
-- 오류 번호 504xx는 API에서 HTTP 상태(4xx)로 바꿔 돌려준다.
CREATE OR ALTER PROCEDURE dbo.usp_ReviewSuspicion
    @SuspicionId BIGINT,
    @Status      VARCHAR(10),
    @Note        NVARCHAR(500) = NULL,
    @RowVer      BINARY(8)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @Status NOT IN ('Confirmed', 'Dismissed')
        THROW 50400, N'Status는 Confirmed 또는 Dismissed만 가능합니다.', 1;

    UPDATE dbo.SuspicionEvent
    SET Status = @Status, ReviewNote = @Note, ReviewedAt = SYSUTCDATETIME()
    WHERE SuspicionId = @SuspicionId AND Status = 'Open' AND RowVer = @RowVer;

    IF @@ROWCOUNT = 1
        RETURN;

    DECLARE @Current VARCHAR(10);
    SELECT @Current = Status FROM dbo.SuspicionEvent WHERE SuspicionId = @SuspicionId;

    IF @Current IS NULL
        THROW 50404, N'탐지 건을 찾을 수 없습니다.', 1;
    IF @Current <> 'Open'
        THROW 50409, N'이미 처리된 탐지 건입니다.', 1;

    THROW 50412, N'다른 사용자가 먼저 수정했습니다. 다시 조회한 뒤 처리하세요.', 1;
END;
GO
