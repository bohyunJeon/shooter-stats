using Microsoft.EntityFrameworkCore;

namespace ShooterStats.Api.Data;

// 스키마는 db/migrations 의 SQL이 기준이다. EF Core는 단건 조회·CRUD에만 쓰고 마이그레이션은 만들지 않는다.

public class Player
{
    public int PlayerId { get; set; }
    public string Nickname { get; set; } = "";
    public string Region { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class GameMap
{
    public int MapId { get; set; }
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "";
}

public class GameMatch
{
    public long MatchId { get; set; }
    public int SeasonId { get; set; }
    public int MapId { get; set; }
    public DateTime StartedAt { get; set; }
    public short DurationSec { get; set; }
    public byte WinnerTeam { get; set; }
    public GameMap? Map { get; set; }
    public List<MatchParticipant> Participants { get; set; } = [];
}

public class MatchParticipant
{
    public long MatchId { get; set; }
    public int PlayerId { get; set; }
    public byte Team { get; set; }
    public short Kills { get; set; }
    public short Deaths { get; set; }
    public short Assists { get; set; }
    public short Headshots { get; set; }
    public int ShotsFired { get; set; }
    public int ShotsHit { get; set; }
    public int DamageDealt { get; set; }
    public bool IsWin { get; set; }
    public GameMatch? Match { get; set; }
    public Player? Player { get; set; }
}

public class DetectionRule
{
    public int RuleId { get; set; }
    public string Code { get; set; } = "";
    public decimal Threshold { get; set; }
    public int MinSample { get; set; }
    public byte Severity { get; set; }
    public bool IsEnabled { get; set; }
    public string? Description { get; set; }
}

public class SuspicionEvent
{
    public long SuspicionId { get; set; }
    public int PlayerId { get; set; }
    public int RuleId { get; set; }
    public int SeasonId { get; set; }
    public DateTime WindowEnd { get; set; }
    public decimal Score { get; set; }
    public string Status { get; set; } = "Open";
    public DateTime DetectedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
    public byte[] RowVer { get; set; } = [];
    public Player? Player { get; set; }
    public DetectionRule? Rule { get; set; }
}

public class StatsDbContext(DbContextOptions<StatsDbContext> options) : DbContext(options)
{
    public DbSet<Player> Players => Set<Player>();
    public DbSet<GameMap> Maps => Set<GameMap>();
    public DbSet<GameMatch> Matches => Set<GameMatch>();
    public DbSet<MatchParticipant> Participants => Set<MatchParticipant>();
    public DbSet<DetectionRule> Rules => Set<DetectionRule>();
    public DbSet<SuspicionEvent> Suspicions => Set<SuspicionEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Player>(e =>
        {
            e.ToTable("Player");
            e.HasKey(x => x.PlayerId);
            e.Property(x => x.Region).HasColumnType("char(2)");
            e.Property(x => x.Nickname).HasMaxLength(32);
        });

        b.Entity<GameMap>(e =>
        {
            e.ToTable("GameMap");
            e.HasKey(x => x.MapId);
            e.Property(x => x.MapId).ValueGeneratedNever();
        });

        b.Entity<GameMatch>(e =>
        {
            e.ToTable("GameMatch");
            e.HasKey(x => x.MatchId);
            e.Property(x => x.MatchId).ValueGeneratedNever();
            e.HasOne(x => x.Map).WithMany().HasForeignKey(x => x.MapId);
        });

        b.Entity<MatchParticipant>(e =>
        {
            e.ToTable("MatchParticipant");
            e.HasKey(x => new { x.MatchId, x.PlayerId });
            e.HasOne(x => x.Match).WithMany(m => m.Participants).HasForeignKey(x => x.MatchId);
            e.HasOne(x => x.Player).WithMany().HasForeignKey(x => x.PlayerId);
        });

        b.Entity<DetectionRule>(e =>
        {
            e.ToTable("DetectionRule");
            e.HasKey(x => x.RuleId);
            e.Property(x => x.RuleId).ValueGeneratedNever();
            e.Property(x => x.Threshold).HasPrecision(9, 3);
            e.Property(x => x.Code).HasColumnType("varchar(40)");
        });

        b.Entity<SuspicionEvent>(e =>
        {
            e.ToTable("SuspicionEvent");
            e.HasKey(x => x.SuspicionId);
            e.Property(x => x.Score).HasPrecision(9, 3);
            // varchar 열에 nvarchar 파라미터를 비교하면 열 쪽 형 변환으로 인덱스를 못 탄다.
            e.Property(x => x.Status).HasColumnType("varchar(10)");
            e.Property(x => x.RowVer).IsRowVersion();
            e.HasOne(x => x.Player).WithMany().HasForeignKey(x => x.PlayerId);
            e.HasOne(x => x.Rule).WithMany().HasForeignKey(x => x.RuleId);
        });
    }
}
