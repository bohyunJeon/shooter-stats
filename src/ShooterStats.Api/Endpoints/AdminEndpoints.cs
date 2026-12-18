using System.Data;
using Dapper;
using Microsoft.EntityFrameworkCore;
using ShooterStats.Api.Data;
using ShooterStats.Api.Infrastructure;

namespace ShooterStats.Api.Endpoints;

/// <summary>관리자 API. X-Admin-Key 헤더로 보호된다 (AdminKeyFilter).</summary>
public static class AdminEndpoints
{
    static readonly string[] ReviewStatuses = ["Confirmed", "Dismissed"];

    public static void Map(RouteGroupBuilder g)
    {
        g.MapGet("/suspicions", ListSuspicions);
        g.MapPatch("/suspicions/{id:long}", ReviewSuspicion);
        g.MapGet("/rules", ListRules);
        g.MapPut("/rules/{id:int}", UpdateRule);
        g.MapPost("/detections/run", RunDetection);
    }

    // GET /admin/suspicions?status=Open&rule=HS_RATIO_OUTLIER&seasonId=1
    static async Task<IResult> ListSuspicions(string? status, string? rule, int? seasonId, StatsDbContext db, CancellationToken ct)
    {
        var q = db.Suspicions.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) q = q.Where(x => x.Status == status);
        if (!string.IsNullOrEmpty(rule)) q = q.Where(x => x.Rule!.Code == rule);
        if (seasonId is int sid) q = q.Where(x => x.SeasonId == sid);

        var rows = await q
            .OrderByDescending(x => x.DetectedAt).ThenByDescending(x => x.SuspicionId)
            .Take(200)
            .Select(x => new
            {
                x.SuspicionId, x.PlayerId, x.Player!.Nickname, RuleCode = x.Rule!.Code, x.SeasonId, x.WindowEnd,
                x.Score, x.Status, x.DetectedAt, x.ReviewedAt, x.ReviewNote, x.RowVer,
            })
            .ToListAsync(ct);

        return Results.Ok(rows.Select(x => new SuspicionDto(
            x.SuspicionId, x.PlayerId, x.Nickname, x.RuleCode, x.SeasonId, x.WindowEnd,
            x.Score, x.Status, x.DetectedAt, x.ReviewedAt, x.ReviewNote, Convert.ToBase64String(x.RowVer))));
    }

    // PATCH /admin/suspicions/{id}  { "status": "Confirmed", "note": "...", "rowVersion": "<목록에서 받은 값>" }
    static async Task<IResult> ReviewSuspicion(long id, ReviewRequest body, SqlConnectionFactory factory, CancellationToken ct)
    {
        if (body.Status is null || !ReviewStatuses.Contains(body.Status))
            return Results.Problem(statusCode: 400, title: "status는 Confirmed 또는 Dismissed만 가능합니다.");
        if (body.Note is { Length: > 500 })
            return Results.Problem(statusCode: 400, title: "note는 500자 이하여야 합니다.");
        if (!TryDecodeRowVersion(body.RowVersion, out var rowVer))
            return Results.Problem(statusCode: 400, title: "rowVersion 형식이 올바르지 않습니다.");

        await using var conn = factory.Create();
        // 상태 충돌·동시 수정은 SP가 THROW 504xx로 알리고 SqlErrorHandler가 4xx로 바꾼다.
        await conn.ExecuteAsync(new CommandDefinition(
            "dbo.usp_ReviewSuspicion",
            new { SuspicionId = id, Status = body.Status, Note = body.Note, RowVer = rowVer },
            commandType: CommandType.StoredProcedure,
            cancellationToken: ct));

        return Results.NoContent();
    }

    // GET /admin/rules
    static async Task<IResult> ListRules(StatsDbContext db, CancellationToken ct)
    {
        var rules = await db.Rules.AsNoTracking()
            .OrderBy(r => r.RuleId)
            .Select(r => new RuleDto(r.RuleId, r.Code, r.Threshold, r.MinSample, r.Severity, r.IsEnabled, r.Description))
            .ToListAsync(ct);
        return Results.Ok(rules);
    }

    // PUT /admin/rules/{id}  { "threshold": 3.0, "minSample": 100, "isEnabled": true }
    static async Task<IResult> UpdateRule(int id, RuleUpdate body, StatsDbContext db, CancellationToken ct)
    {
        if (body.Threshold <= 0 || body.MinSample < 1)
            return Results.Problem(statusCode: 400, title: "threshold는 0보다 크고 minSample은 1 이상이어야 합니다.");

        var rule = await db.Rules.FindAsync([id], ct);
        if (rule is null)
            return Results.NotFound();

        rule.Threshold = body.Threshold;
        rule.MinSample = body.MinSample;
        rule.IsEnabled = body.IsEnabled;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    // POST /admin/detections/run?seasonId=1
    static async Task<IResult> RunDetection(int seasonId, SqlConnectionFactory factory, CancellationToken ct)
    {
        await using var conn = factory.Create();
        var inserted = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "dbo.usp_DetectSuspiciousPlayers",
            new { SeasonId = seasonId },
            commandType: CommandType.StoredProcedure,
            commandTimeout: 600,
            cancellationToken: ct));
        return Results.Ok(new { inserted });
    }

    static bool TryDecodeRowVersion(string? value, out byte[] rowVer)
    {
        rowVer = [];
        if (string.IsNullOrEmpty(value)) return false;
        try { rowVer = Convert.FromBase64String(value); }
        catch (FormatException) { return false; }
        return rowVer.Length == 8;
    }
}
