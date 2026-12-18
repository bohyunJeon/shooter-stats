-- V002: 기준 데이터 (시즌, 맵, 탐지 규칙)
-- 규칙 임계값은 시작값이다. 생성기 데이터에서 오탐률을 보며 조정한다.
SET NOCOUNT ON;
SET XACT_ABORT ON;

MERGE dbo.Season AS t
USING (VALUES (1, N'Season 1', '2026-01-01', '2026-03-31 23:59:59')) AS s (SeasonId, Name, StartAt, EndAt)
ON t.SeasonId = s.SeasonId
WHEN NOT MATCHED THEN INSERT (SeasonId, Name, StartAt, EndAt) VALUES (s.SeasonId, s.Name, s.StartAt, s.EndAt);

MERGE dbo.GameMap AS t
USING (VALUES
    (1, N'Harbor',    'BOMB'),
    (2, N'Foundry',   'BOMB'),
    (3, N'Canyon',    'TEAM_DEATHMATCH'),
    (4, N'Skyline',   'TEAM_DEATHMATCH'),
    (5, N'Outpost',   'CAPTURE')
) AS s (MapId, Name, Mode)
ON t.MapId = s.MapId
WHEN NOT MATCHED THEN INSERT (MapId, Name, Mode) VALUES (s.MapId, s.Name, s.Mode);

MERGE dbo.DetectionRule AS t
USING (VALUES
    (1, 'HS_RATIO_OUTLIER', 3.000,  100, 3, N'시즌 헤드샷 비율이 평균 + Threshold·σ 초과 (MinSample = 최소 킬 수)'),
    (2, 'ACCURACY_OUTLIER', 3.000, 1000, 3, N'명중률이 평균 + Threshold·σ 초과 (MinSample = 최소 발사 수)'),
    (3, 'KDA_SPIKE',        2.000,   60, 2, N'최근 10경기 KDA가 직전 50경기 KDA의 Threshold배 이상 (MinSample = 최소 경기 수)'),
    (4, 'LONG_RANGE_HS',    3.000,   30, 3, N'100m 이상 헤드샷 비율이 평균 + Threshold·σ 초과 (MinSample = 최소 원거리 킬 수)'),
    (5, 'WIN_TRADING',      0.500,   20, 2, N'한 상대의 시즌 데스 중 Threshold 비율 이상을 한 플레이어가 가져감 (MinSample = 최소 맞대결 킬 수)')
) AS s (RuleId, Code, Threshold, MinSample, Severity, Description)
ON t.RuleId = s.RuleId
WHEN NOT MATCHED THEN INSERT (RuleId, Code, Threshold, MinSample, Severity, Description)
                      VALUES (s.RuleId, s.Code, s.Threshold, s.MinSample, s.Severity, s.Description);
