using System.Data;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ShooterStats.Api.Data;
using ShooterStats.Api.Infrastructure;

namespace ShooterStats.Api.Endpoints;

/// <summary>
/// 공개 조회 API. 단건 조회·목록은 EF Core, 집계가 필요한 조회는 Stored Procedure(Dapper)로 처리한다.
/// </summary>
public static class PublicEndpoints
{
    public static void Map(RouteGroupBuilder g)
    {
        g.MapGet("/players", SearchPlayers);
        g.MapGet("/players/{id:int}/summary", GetPlayerSummary);
        g.MapGet("/players/{id:int}/matches", GetPlayerMatches);
        g.MapGet("/players/{id:int}/weapons", GetPlayerWeapons);
        g.MapGet("/matches/{id:long}", GetMatch);
        g.MapGet("/seasons/{id:int}/ranking", GetSeasonRanking);
    }

    // GET /players?nickname=pla  → 닉네임 접두어 검색 (최대 20명)
    static async Task<IResult> SearchPlayers(string? nickname, StatsDbContext db, CancellationToken ct)
    {
        var q = nickname?.Trim() ?? "";
        if (q.Length < 2)
            return Results.Problem(statusCode: 400, title: "닉네임은 2자 이상 입력하세요.");

        var pattern = EscapeLike(q) + "%";
        var players = await db.Players.AsNoTracking()
            .Where(p => EF.Functions.Like(p.Nickname, pattern, "\\"))
            .OrderBy(p => p.Nickname)
            .Take(20)
            .Select(p => new PlayerItem(p.PlayerId, p.Nickname, p.Region))
            .ToListAsync(ct);

        return Results.Ok(players);
    }

    // GET /players/{id}/summary?season=1&recent=20
    static async Task<IResult> GetPlayerSummary(int id, int season, int? recent, SqlConnectionFactory factory, CancellationToken ct)
    {
        await using var conn = factory.Create();
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition(
            "dbo.usp_GetPlayerSummary",
            new { PlayerId = id, SeasonId = season, Recent = Math.Clamp(recent ?? 20, 1, 50) },
            commandType: CommandType.StoredProcedure,
            cancellationToken: ct));

        var summary = await grid.ReadSingleOrDefaultAsync<PlayerSummaryDto>();
        if (summary is null)
            return Results.NotFound();

        var recentMatches = (await grid.ReadAsync<RecentMatchDto>()).AsList();
        return Results.Ok(new PlayerSummaryResponse(summary, recentMatches));
    }

    // GET /players/{id}/matches?cursor=123&size=20  → 커서 페이징 (MatchId 역순)
    static async Task<IResult> GetPlayerMatches(int id, long? cursor, int? size, StatsDbContext db, CancellationToken ct)
    {
        var take = Math.Clamp(size ?? 20, 1, 50);
        var q = db.Participants.AsNoTracking().Where(mp => mp.PlayerId == id);
        if (cursor is long c)
            q = q.Where(mp => mp.MatchId < c);

        var rows = await q
            .OrderByDescending(mp => mp.MatchId)
            .Take(take + 1)
            .Select(mp => new MatchRow(
                mp.MatchId, mp.Match!.StartedAt, mp.Match.Map!.Name,
                mp.Team, mp.Kills, mp.Deaths, mp.Assists, mp.Headshots, mp.IsWin))
            .ToListAsync(ct);

        var hasMore = rows.Count > take;
        var items = hasMore ? rows.Take(take).ToList() : rows;
        return Results.Ok(new CursorPage<MatchRow>(items, hasMore ? items[^1].MatchId : null));
    }

    // GET /players/{id}/weapons?season=1
    static async Task<IResult> GetPlayerWeapons(int id, int season, SqlConnectionFactory factory, CancellationToken ct)
    {
        await using var conn = factory.Create();
        var rows = await conn.QueryAsync<WeaponStatDto>(new CommandDefinition(
            "dbo.usp_GetPlayerWeaponStats",
            new { PlayerId = id, SeasonId = season },
            commandType: CommandType.StoredProcedure,
            cancellationToken: ct));
        return Results.Ok(rows.AsList());
    }

    // GET /matches/{id}
    static async Task<IResult> GetMatch(long id, StatsDbContext db, CancellationToken ct)
    {
        var match = await db.Matches.AsNoTracking()
            .Where(m => m.MatchId == id)
            .Select(m => new MatchDetail(
                m.MatchId, m.SeasonId, m.Map!.Name, m.Map.Mode, m.StartedAt, m.DurationSec, m.WinnerTeam,
                m.Participants
                    .OrderBy(p => p.Team).ThenByDescending(p => p.Kills)
                    .Select(p => new MatchParticipantRow(
                        p.PlayerId, p.Player!.Nickname, p.Team, p.Kills, p.Deaths, p.Assists, p.Headshots, p.DamageDealt, p.IsWin))
                    .ToList()))
            .SingleOrDefaultAsync(ct);

        return match is null ? Results.NotFound() : Results.Ok(match);
    }

    // GET /seasons/{id}/ranking?page=1&size=50  → 짧게 캐시 (Ranking:CacheSeconds)
    // 집계 갱신은 API 밖(생성기 배치)에서 일어나므로 무효화 대신 짧은 TTL로 신선도를 맞춘다.
    static async Task<IResult> GetSeasonRanking(
        int id, int? page, int? size, SqlConnectionFactory factory, IMemoryCache cache, IConfiguration config, CancellationToken ct)
    {
        var p = Math.Max(page ?? 1, 1);
        var s = Math.Clamp(size ?? 50, 1, 100);
        var ttl = TimeSpan.FromSeconds(config.GetValue("Ranking:CacheSeconds", 30));

        var result = await cache.GetOrCreateAsync($"ranking:{id}:{p}:{s}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = ttl;
            await using var conn = factory.Create();
            using var grid = await conn.QueryMultipleAsync(new CommandDefinition(
                "dbo.usp_GetSeasonRanking",
                new { SeasonId = id, Page = p, Size = s },
                commandType: CommandType.StoredProcedure,
                cancellationToken: ct));
            var total = await grid.ReadSingleAsync<int>();
            var items = (await grid.ReadAsync<RankingRowDto>()).AsList();
            return new RankingPage(p, s, total, items);
        });

        return Results.Ok(result);
    }

    static string EscapeLike(string s) =>
        s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}
