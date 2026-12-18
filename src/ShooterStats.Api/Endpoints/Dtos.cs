namespace ShooterStats.Api.Endpoints;

// Dapper가 채우는 DTO는 SP의 결과 열 이름·형과 맞춘 class로 둔다.

public sealed class PlayerSummaryDto
{
    public int PlayerId { get; set; }
    public string Nickname { get; set; } = "";
    public string Region { get; set; } = "";
    public int Matches { get; set; }
    public int Wins { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public int Headshots { get; set; }
    public int RankPoint { get; set; }
    public int? RankNo { get; set; }
    public decimal? WinRate { get; set; }
    public decimal? Kda { get; set; }
    public decimal? HeadshotRate { get; set; }
    public decimal? Accuracy { get; set; }
}

public sealed class RecentMatchDto
{
    public long MatchId { get; set; }
    public DateTime StartedAt { get; set; }
    public string MapName { get; set; } = "";
    public string Mode { get; set; } = "";
    public int Team { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public int Headshots { get; set; }
    public int DamageDealt { get; set; }
    public bool IsWin { get; set; }
}

public sealed class WeaponStatDto
{
    public string Weapon { get; set; } = "";
    public int Kills { get; set; }
    public int Headshots { get; set; }
    public decimal? HeadshotRate { get; set; }
    public decimal? AvgDistanceM { get; set; }
}

public sealed class RankingRowDto
{
    public int RankNo { get; set; }
    public int PlayerId { get; set; }
    public string Nickname { get; set; } = "";
    public int RankPoint { get; set; }
    public int Matches { get; set; }
    public int Wins { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public decimal? WinRate { get; set; }
    public decimal? Kda { get; set; }
    public decimal? HeadshotRate { get; set; }
}

public sealed record PlayerItem(int PlayerId, string Nickname, string Region);

public sealed record PlayerSummaryResponse(PlayerSummaryDto Summary, IReadOnlyList<RecentMatchDto> RecentMatches);

public sealed record RankingPage(int Page, int Size, int TotalCount, IReadOnlyList<RankingRowDto> Items);

public sealed record MatchRow(long MatchId, DateTime StartedAt, string MapName, int Team, int Kills, int Deaths, int Assists, int Headshots, bool IsWin);

public sealed record CursorPage<T>(IReadOnlyList<T> Items, long? NextCursor);

public sealed record MatchParticipantRow(int PlayerId, string Nickname, int Team, int Kills, int Deaths, int Assists, int Headshots, int DamageDealt, bool IsWin);

public sealed record MatchDetail(long MatchId, int SeasonId, string MapName, string Mode, DateTime StartedAt, int DurationSec, int WinnerTeam, IReadOnlyList<MatchParticipantRow> Participants);

public sealed record SuspicionDto(
    long SuspicionId, int PlayerId, string Nickname, string RuleCode, int SeasonId, DateTime WindowEnd,
    decimal Score, string Status, DateTime DetectedAt, DateTime? ReviewedAt, string? ReviewNote, string RowVersion);

public sealed record ReviewRequest(string? Status, string? Note, string? RowVersion);

public sealed record RuleDto(int RuleId, string Code, decimal Threshold, int MinSample, int Severity, bool IsEnabled, string? Description);

public sealed record RuleUpdate(decimal Threshold, int MinSample, bool IsEnabled);
