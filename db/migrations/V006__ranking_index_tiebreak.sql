-- V006: 랭킹 정렬 인덱스 키에 PlayerId를 추가한다.
-- usp_GetSeasonRanking이 (RankPoint DESC, PlayerId) 순으로 페이지를 자르므로, 같은 포인트 안에서의 순서까지 인덱스가 갖고 있어야
-- 전체 행 Sort 없이 인덱스를 순서대로 읽을 수 있다. (V005의 기존 정의는 (SeasonId, RankPoint DESC))
SET NOCOUNT ON;

IF EXISTS (
    SELECT 1
    FROM sys.indexes i
    WHERE i.name = 'IX_PlayerSeasonStat_Rank'
      AND i.object_id = OBJECT_ID('dbo.PlayerSeasonStat')
      AND NOT EXISTS (
          SELECT 1
          FROM sys.index_columns ic
          JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
          WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
            AND ic.is_included_column = 0 AND c.name = 'PlayerId'))
    DROP INDEX IX_PlayerSeasonStat_Rank ON dbo.PlayerSeasonStat;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PlayerSeasonStat_Rank' AND object_id = OBJECT_ID('dbo.PlayerSeasonStat'))
    CREATE INDEX IX_PlayerSeasonStat_Rank
        ON dbo.PlayerSeasonStat (SeasonId, RankPoint DESC, PlayerId)
        INCLUDE (Matches, Wins, Kills, Deaths, Assists, Headshots);
