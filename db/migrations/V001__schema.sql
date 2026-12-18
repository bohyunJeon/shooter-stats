-- V001: 기본 스키마
-- 원본 로그(GameMatch, MatchParticipant, KillEvent)는 쓰기 중심으로 정규화하고,
-- 조회가 잦은 시즌 전적은 PlayerSeasonStat 집계 테이블로 분리한다.
-- 성능 실험용 보조 인덱스는 V005에 따로 둔다(전후 비교를 위해).
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.Player') IS NULL
CREATE TABLE dbo.Player (
    PlayerId   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Player PRIMARY KEY,
    Nickname   NVARCHAR(32)      NOT NULL CONSTRAINT UQ_Player_Nickname UNIQUE,
    Region     CHAR(2)           NOT NULL,
    CreatedAt  DATETIME2(0)      NOT NULL CONSTRAINT DF_Player_CreatedAt DEFAULT SYSUTCDATETIME()
);
GO

IF OBJECT_ID('dbo.Season') IS NULL
CREATE TABLE dbo.Season (
    SeasonId  INT           NOT NULL CONSTRAINT PK_Season PRIMARY KEY,
    Name      NVARCHAR(50)  NOT NULL,
    StartAt   DATETIME2(0)  NOT NULL,
    EndAt     DATETIME2(0)  NOT NULL,
    CONSTRAINT CK_Season_Range CHECK (EndAt > StartAt)
);
GO

IF OBJECT_ID('dbo.GameMap') IS NULL
CREATE TABLE dbo.GameMap (
    MapId  INT           NOT NULL CONSTRAINT PK_GameMap PRIMARY KEY,
    Name   NVARCHAR(50)  NOT NULL,
    Mode   VARCHAR(20)   NOT NULL
);
GO

-- 적재 배치 단위. 집계 SP가 같은 배치를 두 번 반영하지 않도록 StatsAppliedAt으로 막는다.
IF OBJECT_ID('dbo.LoadBatch') IS NULL
CREATE TABLE dbo.LoadBatch (
    LoadBatchId     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LoadBatch PRIMARY KEY,
    SeasonId        INT          NOT NULL CONSTRAINT FK_LoadBatch_Season REFERENCES dbo.Season(SeasonId),
    StartedAt       DATETIME2(0) NOT NULL CONSTRAINT DF_LoadBatch_StartedAt DEFAULT SYSUTCDATETIME(),
    CompletedAt     DATETIME2(0) NULL,
    StatsAppliedAt  DATETIME2(0) NULL,
    MatchRows       INT          NULL,
    ParticipantRows INT          NULL,
    KillRows        INT          NULL
);
GO

IF OBJECT_ID('dbo.GameMatch') IS NULL
CREATE TABLE dbo.GameMatch (
    MatchId      BIGINT       NOT NULL CONSTRAINT PK_GameMatch PRIMARY KEY,  -- 생성기가 시간 순으로 증가하게 부여
    SeasonId     INT          NOT NULL CONSTRAINT FK_GameMatch_Season REFERENCES dbo.Season(SeasonId),
    MapId        INT          NOT NULL CONSTRAINT FK_GameMatch_Map REFERENCES dbo.GameMap(MapId),
    StartedAt    DATETIME2(0) NOT NULL,
    DurationSec  SMALLINT     NOT NULL,
    WinnerTeam   TINYINT      NOT NULL CONSTRAINT CK_GameMatch_Winner CHECK (WinnerTeam IN (1, 2)),
    LoadBatchId  INT          NOT NULL CONSTRAINT FK_GameMatch_LoadBatch REFERENCES dbo.LoadBatch(LoadBatchId)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_GameMatch_Season_StartedAt')
    CREATE INDEX IX_GameMatch_Season_StartedAt ON dbo.GameMatch (SeasonId, StartedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_GameMatch_LoadBatch')
    CREATE INDEX IX_GameMatch_LoadBatch ON dbo.GameMatch (LoadBatchId);

IF OBJECT_ID('dbo.MatchParticipant') IS NULL
CREATE TABLE dbo.MatchParticipant (
    MatchId      BIGINT   NOT NULL CONSTRAINT FK_MatchParticipant_Match REFERENCES dbo.GameMatch(MatchId),
    PlayerId     INT      NOT NULL CONSTRAINT FK_MatchParticipant_Player REFERENCES dbo.Player(PlayerId),
    Team         TINYINT  NOT NULL CONSTRAINT CK_MatchParticipant_Team CHECK (Team IN (1, 2)),
    Kills        SMALLINT NOT NULL,
    Deaths       SMALLINT NOT NULL,
    Assists      SMALLINT NOT NULL,
    Headshots    SMALLINT NOT NULL,
    ShotsFired   INT      NOT NULL,
    ShotsHit     INT      NOT NULL,
    DamageDealt  INT      NOT NULL,
    IsWin        BIT      NOT NULL,
    CONSTRAINT PK_MatchParticipant PRIMARY KEY (MatchId, PlayerId),
    CONSTRAINT CK_MatchParticipant_Hits CHECK (ShotsHit <= ShotsFired AND Headshots <= Kills)
);
GO

IF OBJECT_ID('dbo.KillEvent') IS NULL
CREATE TABLE dbo.KillEvent (
    KillEventId  BIGINT       NOT NULL CONSTRAINT PK_KillEvent PRIMARY KEY,
    MatchId      BIGINT       NOT NULL CONSTRAINT FK_KillEvent_Match REFERENCES dbo.GameMatch(MatchId),
    KillerId     INT          NOT NULL CONSTRAINT FK_KillEvent_Killer REFERENCES dbo.Player(PlayerId),
    VictimId     INT          NOT NULL CONSTRAINT FK_KillEvent_Victim REFERENCES dbo.Player(PlayerId),
    Weapon       VARCHAR(20)  NOT NULL,
    IsHeadshot   BIT          NOT NULL,
    DistanceM    DECIMAL(5,1) NOT NULL,
    ElapsedSec   SMALLINT     NOT NULL,
    CONSTRAINT CK_KillEvent_NotSelf CHECK (KillerId <> VictimId)
);
GO

-- 시즌 전적 집계. RankPoint는 계산 열로 두어 집계와 점수 공식이 어긋나지 않게 한다.
IF OBJECT_ID('dbo.PlayerSeasonStat') IS NULL
CREATE TABLE dbo.PlayerSeasonStat (
    SeasonId    INT          NOT NULL CONSTRAINT FK_PlayerSeasonStat_Season REFERENCES dbo.Season(SeasonId),
    PlayerId    INT          NOT NULL CONSTRAINT FK_PlayerSeasonStat_Player REFERENCES dbo.Player(PlayerId),
    Matches     INT          NOT NULL,
    Wins        INT          NOT NULL,
    Kills       INT          NOT NULL,
    Deaths      INT          NOT NULL,
    Assists     INT          NOT NULL,
    Headshots   INT          NOT NULL,
    ShotsFired  BIGINT       NOT NULL,
    ShotsHit    BIGINT       NOT NULL,
    RankPoint   AS (Wins * 25 + Kills * 2 + Assists - Deaths) PERSISTED,
    UpdatedAt   DATETIME2(0) NOT NULL CONSTRAINT DF_PlayerSeasonStat_UpdatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_PlayerSeasonStat PRIMARY KEY (SeasonId, PlayerId)
);
GO

-- 탐지 규칙. 임계값은 코드가 아니라 데이터로 두어 배포 없이 조정한다.
IF OBJECT_ID('dbo.DetectionRule') IS NULL
CREATE TABLE dbo.DetectionRule (
    RuleId       INT           NOT NULL CONSTRAINT PK_DetectionRule PRIMARY KEY,
    Code         VARCHAR(40)   NOT NULL CONSTRAINT UQ_DetectionRule_Code UNIQUE,
    Threshold    DECIMAL(9,3)  NOT NULL,
    MinSample    INT           NOT NULL,
    Severity     TINYINT       NOT NULL,
    IsEnabled    BIT           NOT NULL CONSTRAINT DF_DetectionRule_IsEnabled DEFAULT 1,
    Description  NVARCHAR(200) NULL
);
GO

-- 탐지 결과. 같은 집계 구간(WindowEnd)의 같은 판정은 UNIQUE 제약으로 한 번만 쌓인다.
IF OBJECT_ID('dbo.SuspicionEvent') IS NULL
CREATE TABLE dbo.SuspicionEvent (
    SuspicionId  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SuspicionEvent PRIMARY KEY,
    PlayerId     INT           NOT NULL CONSTRAINT FK_SuspicionEvent_Player REFERENCES dbo.Player(PlayerId),
    RuleId       INT           NOT NULL CONSTRAINT FK_SuspicionEvent_Rule REFERENCES dbo.DetectionRule(RuleId),
    SeasonId     INT           NOT NULL CONSTRAINT FK_SuspicionEvent_Season REFERENCES dbo.Season(SeasonId),
    WindowEnd    DATETIME2(0)  NOT NULL,
    Score        DECIMAL(9,3)  NOT NULL,
    Status       VARCHAR(10)   NOT NULL CONSTRAINT DF_SuspicionEvent_Status DEFAULT 'Open'
                 CONSTRAINT CK_SuspicionEvent_Status CHECK (Status IN ('Open', 'Confirmed', 'Dismissed')),
    DetectedAt   DATETIME2(0)  NOT NULL CONSTRAINT DF_SuspicionEvent_DetectedAt DEFAULT SYSUTCDATETIME(),
    ReviewedAt   DATETIME2(0)  NULL,
    ReviewNote   NVARCHAR(500) NULL,
    RowVer       ROWVERSION    NOT NULL,
    CONSTRAINT UQ_SuspicionEvent_Window UNIQUE (PlayerId, RuleId, SeasonId, WindowEnd)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SuspicionEvent_Status_DetectedAt')
    CREATE INDEX IX_SuspicionEvent_Status_DetectedAt ON dbo.SuspicionEvent (Status, DetectedAt DESC);
