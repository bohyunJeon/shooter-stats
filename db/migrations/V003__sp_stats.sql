-- V003: 집계·조회 Stored Procedure
SET NOCOUNT ON;
GO

-- 적재 배치 하나를 시즌 전적에 증분 반영한다.
-- LoadBatch 행을 UPDLOCK으로 잡고 StatsAppliedAt을 확인해, 같은 배치를 두 번 반영하지 않는다.
CREATE OR ALTER PROCEDURE dbo.usp_RefreshSeasonStats
    @LoadBatchId INT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @SeasonId INT, @CompletedAt DATETIME2(0), @AppliedAt DATETIME2(0), @Rows INT;

    BEGIN TRAN;

    SELECT @SeasonId = SeasonId, @CompletedAt = CompletedAt, @AppliedAt = StatsAppliedAt
    FROM dbo.LoadBatch WITH (UPDLOCK, HOLDLOCK)
    WHERE LoadBatchId = @LoadBatchId;

    IF @SeasonId IS NULL
        THROW 50404, N'적재 배치를 찾을 수 없습니다.', 1;
    IF @CompletedAt IS NULL
        THROW 50409, N'아직 적재가 끝나지 않은 배치입니다.', 1;
    IF @AppliedAt IS NOT NULL
    BEGIN
        COMMIT;
        SELECT CAST(0 AS INT) AS AppliedPlayers;
        RETURN;
    END;

    MERGE dbo.PlayerSeasonStat WITH (HOLDLOCK) AS t
    USING (
        SELECT m.SeasonId,
               mp.PlayerId,
               COUNT(*)                              AS Matches,
               SUM(CAST(mp.IsWin AS INT))            AS Wins,
               SUM(CAST(mp.Kills AS INT))            AS Kills,
               SUM(CAST(mp.Deaths AS INT))           AS Deaths,
               SUM(CAST(mp.Assists AS INT))          AS Assists,
               SUM(CAST(mp.Headshots AS INT))        AS Headshots,
               SUM(CAST(mp.ShotsFired AS BIGINT))    AS ShotsFired,
               SUM(CAST(mp.ShotsHit AS BIGINT))      AS ShotsHit
        FROM dbo.GameMatch m
        JOIN dbo.MatchParticipant mp ON mp.MatchId = m.MatchId
        WHERE m.LoadBatchId = @LoadBatchId
        GROUP BY m.SeasonId, mp.PlayerId
    ) AS s
    ON t.SeasonId = s.SeasonId AND t.PlayerId = s.PlayerId
    WHEN MATCHED THEN UPDATE SET
        Matches    = t.Matches    + s.Matches,
        Wins       = t.Wins       + s.Wins,
        Kills      = t.Kills      + s.Kills,
        Deaths     = t.Deaths     + s.Deaths,
        Assists    = t.Assists    + s.Assists,
        Headshots  = t.Headshots  + s.Headshots,
        ShotsFired = t.ShotsFired + s.ShotsFired,
        ShotsHit   = t.ShotsHit   + s.ShotsHit,
        UpdatedAt  = SYSUTCDATETIME()
    WHEN NOT MATCHED THEN
        INSERT (SeasonId, PlayerId, Matches, Wins, Kills, Deaths, Assists, Headshots, ShotsFired, ShotsHit)
        VALUES (s.SeasonId, s.PlayerId, s.Matches, s.Wins, s.Kills, s.Deaths, s.Assists, s.Headshots, s.ShotsFired, s.ShotsHit);

    SET @Rows = @@ROWCOUNT;

    UPDATE dbo.LoadBatch SET StatsAppliedAt = SYSUTCDATETIME() WHERE LoadBatchId = @LoadBatchId;

    COMMIT;

    SELECT @Rows AS AppliedPlayers;
END;
GO

-- 시즌 전적을 원본에서 전부 다시 계산한다. (증분 갱신과 성능 비교용 + 복구용)
CREATE OR ALTER PROCEDURE dbo.usp_RebuildSeasonStats
    @SeasonId INT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    BEGIN TRAN;

    DELETE FROM dbo.PlayerSeasonStat WHERE SeasonId = @SeasonId;

    INSERT dbo.PlayerSeasonStat (SeasonId, PlayerId, Matches, Wins, Kills, Deaths, Assists, Headshots, ShotsFired, ShotsHit)
    SELECT m.SeasonId, mp.PlayerId,
           COUNT(*),
           SUM(CAST(mp.IsWin AS INT)),
           SUM(CAST(mp.Kills AS INT)),
           SUM(CAST(mp.Deaths AS INT)),
           SUM(CAST(mp.Assists AS INT)),
           SUM(CAST(mp.Headshots AS INT)),
           SUM(CAST(mp.ShotsFired AS BIGINT)),
           SUM(CAST(mp.ShotsHit AS BIGINT))
    FROM dbo.GameMatch m
    JOIN dbo.MatchParticipant mp ON mp.MatchId = m.MatchId
    JOIN dbo.LoadBatch b ON b.LoadBatchId = m.LoadBatchId AND b.CompletedAt IS NOT NULL
    WHERE m.SeasonId = @SeasonId
    GROUP BY m.SeasonId, mp.PlayerId;

    UPDATE dbo.LoadBatch
    SET StatsAppliedAt = SYSUTCDATETIME()
    WHERE SeasonId = @SeasonId AND CompletedAt IS NOT NULL;

    COMMIT;
END;
GO

-- 시즌 랭킹 한 페이지. 결과셋 1: 전체 인원, 결과셋 2: 순위 행.
CREATE OR ALTER PROCEDURE dbo.usp_GetSeasonRanking
    @SeasonId INT,
    @Page     INT = 1,
    @Size     INT = 50
AS
BEGIN
    SET NOCOUNT ON;

    IF @Page < 1 SET @Page = 1;
    IF @Size NOT BETWEEN 1 AND 100 SET @Size = 50;

    SELECT COUNT(*) AS TotalCount
    FROM dbo.PlayerSeasonStat
    WHERE SeasonId = @SeasonId;

    -- RANK()와 페이지 정렬을 모두 인덱스 IX_PlayerSeasonStat_Rank (SeasonId, RankPoint DESC, PlayerId) 순서에 맞춘다.
    -- RankNo는 RankPoint에 따라 단조 증가하므로 (RankPoint DESC, PlayerId) 정렬은 (RankNo, PlayerId) 정렬과 같다.
    -- 이렇게 하면 전체 행 Sort 없이 인덱스를 순서대로 읽다가 OFFSET만큼 건너뛰고, Player 조인은 페이지 행에만 한다.
    WITH ranked AS (
        SELECT s.PlayerId, s.Matches, s.Wins, s.Kills, s.Deaths, s.Assists, s.Headshots, s.RankPoint,
               RANK() OVER (ORDER BY s.RankPoint DESC) AS RankNo
        FROM dbo.PlayerSeasonStat s
        WHERE s.SeasonId = @SeasonId
    ), page AS (
        SELECT *
        FROM ranked
        ORDER BY RankPoint DESC, PlayerId
        OFFSET (@Page - 1) * @Size ROWS FETCH NEXT @Size ROWS ONLY
    )
    SELECT CAST(r.RankNo AS INT) AS RankNo,
           r.PlayerId,
           p.Nickname,
           r.RankPoint,
           r.Matches,
           r.Wins,
           r.Kills,
           r.Deaths,
           r.Assists,
           CAST(CAST(r.Wins AS DECIMAL(18,4)) / NULLIF(r.Matches, 0) AS DECIMAL(5,4))               AS WinRate,
           CAST(CAST(r.Kills + r.Assists AS DECIMAL(18,4)) / NULLIF(r.Deaths, 0) AS DECIMAL(9,2))   AS Kda,
           CAST(CAST(r.Headshots AS DECIMAL(18,4)) / NULLIF(r.Kills, 0) AS DECIMAL(5,4))            AS HeadshotRate
    FROM page r
    JOIN dbo.Player p ON p.PlayerId = r.PlayerId
    ORDER BY r.RankPoint DESC, r.PlayerId;
END;
GO

-- 플레이어 시즌 요약. 결과셋 1: 요약(플레이어가 없으면 0행), 결과셋 2: 최근 매치.
-- 최근 매치는 MatchId 역순(= 시간 역순)으로 읽어 (PlayerId, MatchId DESC) 인덱스를 탄다.
CREATE OR ALTER PROCEDURE dbo.usp_GetPlayerSummary
    @PlayerId INT,
    @SeasonId INT,
    @Recent   INT = 20
AS
BEGIN
    SET NOCOUNT ON;

    IF @Recent NOT BETWEEN 1 AND 50 SET @Recent = 20;

    SELECT p.PlayerId,
           p.Nickname,
           p.Region,
           ISNULL(s.Matches, 0)   AS Matches,
           ISNULL(s.Wins, 0)      AS Wins,
           ISNULL(s.Kills, 0)     AS Kills,
           ISNULL(s.Deaths, 0)    AS Deaths,
           ISNULL(s.Assists, 0)   AS Assists,
           ISNULL(s.Headshots, 0) AS Headshots,
           ISNULL(s.RankPoint, 0) AS RankPoint,
           CASE WHEN s.PlayerId IS NULL THEN NULL
                ELSE (SELECT COUNT(*) + 1 FROM dbo.PlayerSeasonStat x
                      WHERE x.SeasonId = @SeasonId AND x.RankPoint > s.RankPoint) END                AS RankNo,
           CAST(CAST(s.Wins AS DECIMAL(18,4)) / NULLIF(s.Matches, 0) AS DECIMAL(5,4))                AS WinRate,
           CAST(CAST(s.Kills + s.Assists AS DECIMAL(18,4)) / NULLIF(s.Deaths, 0) AS DECIMAL(9,2))    AS Kda,
           CAST(CAST(s.Headshots AS DECIMAL(18,4)) / NULLIF(s.Kills, 0) AS DECIMAL(5,4))             AS HeadshotRate,
           CAST(CAST(s.ShotsHit AS DECIMAL(18,4)) / NULLIF(s.ShotsFired, 0) AS DECIMAL(5,4))         AS Accuracy
    FROM dbo.Player p
    LEFT JOIN dbo.PlayerSeasonStat s ON s.PlayerId = p.PlayerId AND s.SeasonId = @SeasonId
    WHERE p.PlayerId = @PlayerId;

    SELECT TOP (@Recent)
           mp.MatchId,
           m.StartedAt,
           g.Name                      AS MapName,
           g.Mode                      AS Mode,
           CAST(mp.Team AS INT)        AS Team,
           CAST(mp.Kills AS INT)       AS Kills,
           CAST(mp.Deaths AS INT)      AS Deaths,
           CAST(mp.Assists AS INT)     AS Assists,
           CAST(mp.Headshots AS INT)   AS Headshots,
           mp.DamageDealt,
           mp.IsWin
    FROM dbo.MatchParticipant mp
    JOIN dbo.GameMatch m ON m.MatchId = mp.MatchId
    JOIN dbo.GameMap g   ON g.MapId = m.MapId
    WHERE mp.PlayerId = @PlayerId
      AND m.SeasonId = @SeasonId
    ORDER BY mp.MatchId DESC;
END;
GO

-- 무기별 킬·헤드샷 통계
CREATE OR ALTER PROCEDURE dbo.usp_GetPlayerWeaponStats
    @PlayerId INT,
    @SeasonId INT
AS
BEGIN
    SET NOCOUNT ON;

    SELECT k.Weapon,
           COUNT(*)                                                                 AS Kills,
           SUM(CAST(k.IsHeadshot AS INT))                                           AS Headshots,
           CAST(AVG(CAST(k.IsHeadshot AS DECIMAL(18,4))) AS DECIMAL(5,4))           AS HeadshotRate,
           CAST(AVG(k.DistanceM) AS DECIMAL(6,1))                                   AS AvgDistanceM
    FROM dbo.KillEvent k
    JOIN dbo.GameMatch m ON m.MatchId = k.MatchId
    WHERE k.KillerId = @PlayerId
      AND m.SeasonId = @SeasonId
    GROUP BY k.Weapon
    ORDER BY Kills DESC;
END;
GO
