using System.Text;
using Microsoft.Data.SqlClient;

namespace ShooterStats.Perf;

/// <summary>
/// 탐지 규칙의 재현율·정밀도를 잰다. 정답은 생성기가 남긴 심어 둔 이상 플레이어 목록(planted_cheaters.csv)이다.
/// - 재현율: 규칙이 노리는 유형의 심어 둔 플레이어 중 잡힌 비율
/// - 정밀도: 규칙이 잡은 플레이어 중 심어 둔 이상 플레이어(유형 무관)인 비율
/// 매 실행은 트랜잭션 안에서 기존 탐지 결과를 지우고 임계값을 바꿔 탐지 SP를 돌린 뒤 롤백한다. 데이터는 바뀌지 않는다.
/// </summary>
public static class DetectionEval
{
    // 규칙 → 노리는 유형, 임계값 후보
    static readonly (string Code, string[] Targets, decimal[] Thresholds)[] Rules =
    [
        ("HS_RATIO_OUTLIER", ["Aim"], [2.5m, 3.0m, 3.5m, 4.0m]),
        ("ACCURACY_OUTLIER", ["Aim"], [2.5m, 3.0m, 3.5m, 4.0m]),
        ("LONG_RANGE_HS", ["Aim", "Spike"], [2.5m, 3.0m, 3.5m, 4.0m]),
        ("KDA_SPIKE", ["Spike"], [1.5m, 2.0m, 2.5m, 3.0m]),
        ("WIN_TRADING", ["Booster"], [0.3m, 0.4m, 0.5m, 0.6m]),
    ];

    static readonly string[] AllTargets = ["Aim", "Spike", "Booster"];

    public static async Task<int> RunAsync(SqlConnection conn, string plantedPath, string outPath)
    {
        if (!File.Exists(plantedPath))
        {
            Console.Error.WriteLine($"{plantedPath} 이 없습니다. 생성기를 먼저 실행하세요.");
            return 1;
        }

        // PlayerId → Kind
        var planted = File.ReadLines(plantedPath).Skip(1)
            .Select(l => l.Split(','))
            .ToDictionary(c => int.Parse(c[0]), c => c[1]);
        int CountKind(params string[] kinds) => planted.Values.Count(kinds.Contains);

        var current = new Dictionary<string, decimal>();
        await using (var cmd = new SqlCommand("SELECT Code, Threshold FROM dbo.DetectionRule", conn))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) current[r.GetString(0)] = r.GetDecimal(1);

        var sb = new StringBuilder();
        sb.AppendLine("# 이상 플레이 탐지 재현율·정밀도");
        sb.AppendLine();
        sb.AppendLine($"- 측정 시각: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"- 정답: `{plantedPath}` — Aim {CountKind("Aim")}, Spike {CountKind("Spike")}, Booster {CountKind("Booster")}, Feeder {CountKind("Feeder")}명 (전체 플레이어 {await ScalarAsync(conn, "SELECT COUNT(*) FROM dbo.Player"):N0}명)");
        sb.AppendLine("- 재현율: 규칙이 노리는 유형의 심어 둔 플레이어 중 잡힌 비율. 정밀도: 규칙이 잡은 플레이어 중 심어 둔 이상 플레이어(유형 무관)인 비율.");
        sb.AppendLine("- Feeder(작업 킬을 내주는 쪽)는 어떤 규칙도 직접 노리지 않으므로 재현율 대상에서 뺀다. 잡히면 정밀도에서는 맞은 것으로 센다.");
        sb.AppendLine();

        // 1) 현재 임계값으로 전체 실행
        var hits = await DetectAsync(conn, null, null);
        sb.AppendLine("## 현재 임계값");
        sb.AppendLine();
        sb.AppendLine("| 규칙 | 임계값 | 노리는 유형 | 잡은 수 | 맞음 | 오탐 | 정밀도 | 재현율 |");
        sb.AppendLine("| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var (code, targets, _) in Rules)
        {
            var m = Metrics(hits.Where(h => h.Code == code).Select(h => h.PlayerId), planted, targets);
            sb.AppendLine($"| `{code}` | {current[code]:0.0##} | {string.Join(", ", targets)} | {m.Flagged} | {m.Correct} | {m.Flagged - m.Correct} | {Pct(m.Precision)} | {m.Caught}/{m.Targets} ({Pct(m.Recall)}) |");
        }
        var all = Metrics(hits.Select(h => h.PlayerId), planted, AllTargets);
        sb.AppendLine($"| **전체 (규칙 하나라도)** | | Aim, Spike, Booster | {all.Flagged} | {all.Correct} | {all.Flagged - all.Correct} | **{Pct(all.Precision)}** | **{all.Caught}/{all.Targets} ({Pct(all.Recall)})** |");
        sb.AppendLine();

        sb.AppendLine("유형별로 잡힌 수 (규칙 하나라도 걸린 플레이어):");
        sb.AppendLine();
        var flagged = hits.Select(h => h.PlayerId).ToHashSet();
        foreach (var kind in new[] { "Aim", "Spike", "Booster", "Feeder" })
        {
            var ids = planted.Where(p => p.Value == kind).Select(p => p.Key).ToList();
            sb.AppendLine($"- {kind}: {ids.Count(flagged.Contains)}/{ids.Count}");
        }
        sb.AppendLine();
        Console.WriteLine(sb.ToString());

        // 2) 규칙별 임계값 변화
        sb.AppendLine("## 임계값별 변화");
        sb.AppendLine();
        sb.AppendLine("규칙 하나의 임계값만 바꿔 탐지를 다시 돌린 결과다. 볼드가 현재 값.");
        sb.AppendLine();
        foreach (var (code, targets, thresholds) in Rules)
        {
            sb.AppendLine($"### `{code}` ({string.Join(", ", targets)})");
            sb.AppendLine();
            sb.AppendLine("| 임계값 | 잡은 수 | 오탐 | 정밀도 | 재현율 |");
            sb.AppendLine("| ---: | ---: | ---: | ---: | ---: |");
            foreach (var t in thresholds)
            {
                var h = await DetectAsync(conn, code, t);
                var m = Metrics(h.Where(x => x.Code == code).Select(x => x.PlayerId), planted, targets);
                var label = t == current[code] ? $"**{t:0.0##}**" : $"{t:0.0##}";
                sb.AppendLine($"| {label} | {m.Flagged} | {m.Flagged - m.Correct} | {Pct(m.Precision)} | {m.Caught}/{m.Targets} ({Pct(m.Recall)}) |");
                Console.WriteLine($"  {code} {t}: 잡음 {m.Flagged}, 오탐 {m.Flagged - m.Correct}, 재현 {m.Caught}/{m.Targets}");
            }
            sb.AppendLine();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        await File.WriteAllTextAsync(outPath, sb.ToString());
        Console.WriteLine($"결과 저장: {outPath}");
        return 0;
    }

    sealed record M(int Flagged, int Correct, int Caught, int Targets)
    {
        public double Precision => Flagged == 0 ? double.NaN : (double)Correct / Flagged;
        public double Recall => Targets == 0 ? double.NaN : (double)Caught / Targets;
    }

    static M Metrics(IEnumerable<int> flaggedIds, Dictionary<int, string> planted, string[] targets)
    {
        var flagged = flaggedIds.ToHashSet();
        var targetIds = planted.Where(p => targets.Contains(p.Value)).Select(p => p.Key).ToList();
        return new M(flagged.Count, flagged.Count(planted.ContainsKey), targetIds.Count(flagged.Contains), targetIds.Count);
    }

    static string Pct(double v) => double.IsNaN(v) ? "-" : $"{v:P0}";

    static async Task<int> ScalarAsync(SqlConnection conn, string sql)
    {
        await using var cmd = new SqlCommand(sql, conn);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    /// 트랜잭션 안에서 탐지를 새로 돌려 (PlayerId, 규칙) 목록을 얻고 롤백한다.
    static async Task<List<(int PlayerId, string Code)>> DetectAsync(SqlConnection conn, string? code, decimal? threshold)
    {
        var result = new List<(int, string)>();
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using (var cmd = new SqlCommand("DELETE FROM dbo.SuspicionEvent WHERE SeasonId = 1;", conn, tx))
                await cmd.ExecuteNonQueryAsync();

            if (code is not null)
            {
                await using var cmd = new SqlCommand("UPDATE dbo.DetectionRule SET Threshold = @t WHERE Code = @c;", conn, tx);
                cmd.Parameters.AddWithValue("@t", threshold!.Value);
                cmd.Parameters.AddWithValue("@c", code);
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var cmd = new SqlCommand("dbo.usp_DetectSuspiciousPlayers", conn, tx)
                         { CommandType = System.Data.CommandType.StoredProcedure, CommandTimeout = 600 })
            {
                cmd.Parameters.AddWithValue("@SeasonId", 1);
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var cmd = new SqlCommand("""
                SELECT s.PlayerId, r.Code FROM dbo.SuspicionEvent s JOIN dbo.DetectionRule r ON r.RuleId = s.RuleId
                WHERE s.SeasonId = 1
                """, conn, tx))
            await using (var r = await cmd.ExecuteReaderAsync())
                while (await r.ReadAsync()) result.Add((r.GetInt32(0), r.GetString(1)));
        }
        finally
        {
            await tx.RollbackAsync();
        }
        return result;
    }
}
