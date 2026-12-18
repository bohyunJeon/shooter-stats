// 조회·집계 성능 전후 측정 도구
// - 같은 쿼리를 워밍업 후 여러 번 실행해 지연 시간(중앙값·p95)과 논리적 읽기(STATISTICS IO)를 잰다.
// - 지연 시간은 클라이언트에서 잰 왕복 시간이다 (결과 행을 모두 읽을 때까지). 버퍼 풀이 데워진 상태 기준.
// - 인덱스 실험은 인덱스를 지웠다가 측정 후 반드시 다시 만든다.
// - 집계 갱신 실험은 트랜잭션 안에서 실행하고 롤백해 데이터를 바꾸지 않는다.
//
// 사용: dotnet run -c Release --project src/ShooterStats.Perf -- [--out db/perf/results.md]
//       dotnet run -c Release --project src/ShooterStats.Perf -- detection [--planted data/planted_cheaters.csv] [--out db/perf/detection.md]
//       (탐지 재현율·정밀도. DetectionEval.cs 참고)
// 연결 문자열: 환경 변수 ConnectionStrings__Default
// 집계 갱신 실험에는 두 번째 적재 배치가 필요하다 (생성기를 --matches 1000 정도로 한 번 더 실행).

using System.Data;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using ShooterStats.Perf;

var detectionMode = args.FirstOrDefault() == "detection";
string? Opt(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
var outPath = Opt("--out") ?? Path.Combine("db", "perf", detectionMode ? "detection.md" : "results.md");
var connStr = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
if (string.IsNullOrWhiteSpace(connStr))
{
    Console.Error.WriteLine("환경 변수 ConnectionStrings__Default 에 DB 연결 문자열을 넣어 주세요.");
    return 1;
}

await using var conn = new SqlConnection(connStr);
await conn.OpenAsync();

if (detectionMode)
    return await DetectionEval.RunAsync(conn, Opt("--planted") ?? Path.Combine("data", "planted_cheaters.csv"), outPath);
var bench = new Bench(conn);
var report = new StringBuilder();

// ---- 환경 ----
var env = await bench.ScalarAsync<string>(
    "SELECT CONCAT(CAST(SERVERPROPERTY('ProductVersion') AS VARCHAR(20)), ' ', CAST(SERVERPROPERTY('Edition') AS VARCHAR(60)))");
var scale = await bench.ScalarAsync<string>("""
    SELECT CONCAT(
      FORMAT((SELECT COUNT(*) FROM dbo.Player), 'N0'), N' 플레이어 / ',
      FORMAT((SELECT COUNT(*) FROM dbo.GameMatch), 'N0'), N' 매치 / ',
      FORMAT((SELECT COUNT(*) FROM dbo.MatchParticipant), 'N0'), N' 참가 기록 / ',
      FORMAT((SELECT COUNT_BIG(*) FROM dbo.KillEvent), 'N0'), N' 킬 로그')
    """);
report.AppendLine("# 성능 측정 결과");
report.AppendLine();
report.AppendLine($"- 측정 시각: {DateTime.Now:yyyy-MM-dd HH:mm}");
report.AppendLine($"- SQL Server: {env} (Docker)");
report.AppendLine($"- 데이터: {scale}");
report.AppendLine($"- 클라이언트: .NET {Environment.Version}, {Environment.OSVersion}, {Environment.ProcessorCount} 코어");
report.AppendLine("- 지연 시간: 워밍업 후 반복 실행한 클라이언트 왕복 시간(결과를 모두 읽을 때까지). 버퍼 풀이 데워진 상태.");
report.AppendLine("- 논리적 읽기: `SET STATISTICS IO ON` 메시지의 logical reads 합계(8KB 페이지 수).");
report.AppendLine();
Console.WriteLine(report.ToString());

// ---- 실험 1: 시즌 랭킹 ----
const string rawRanking = """
    WITH agg AS (
        SELECT mp.PlayerId,
               SUM(CAST(mp.IsWin AS INT)) AS Wins, SUM(CAST(mp.Kills AS INT)) AS Kills,
               SUM(CAST(mp.Deaths AS INT)) AS Deaths, SUM(CAST(mp.Assists AS INT)) AS Assists
        FROM dbo.GameMatch m
        JOIN dbo.MatchParticipant mp ON mp.MatchId = m.MatchId
        WHERE m.SeasonId = @SeasonId
        GROUP BY mp.PlayerId
    )
    SELECT RANK() OVER (ORDER BY Wins * 25 + Kills * 2 + Assists - Deaths DESC) AS RankNo, a.PlayerId, p.Nickname,
           Wins * 25 + Kills * 2 + Assists - Deaths AS RankPoint
    FROM agg a JOIN dbo.Player p ON p.PlayerId = a.PlayerId
    ORDER BY RankNo, a.PlayerId
    OFFSET (@Page - 1) * @Size ROWS FETCH NEXT @Size ROWS ONLY;
    """;

foreach (var page in new[] { 1, 100 })
{
    var rows = new List<Result>
    {
        await bench.MeasureAsync("원본 GROUP BY", 20,
            _ => (rawRanking, [P("@SeasonId", 1), P("@Page", page), P("@Size", 50)], CommandType.Text)),
    };

    await using (await bench.WithoutIndexAsync("IX_PlayerSeasonStat_Rank", "dbo.PlayerSeasonStat"))
    {
        rows.Add(await bench.MeasureAsync("집계 테이블, 정렬 인덱스 없음", 50,
            _ => ("dbo.usp_GetSeasonRanking", [P("@SeasonId", 1), P("@Page", page), P("@Size", 50)], CommandType.StoredProcedure)));
    }

    rows.Add(await bench.MeasureAsync("집계 테이블 + 정렬 인덱스 (`usp_GetSeasonRanking`)", 50,
        _ => ("dbo.usp_GetSeasonRanking", [P("@SeasonId", 1), P("@Page", page), P("@Size", 50)], CommandType.StoredProcedure)));

    Section($"1-{(page == 1 ? 1 : 2)}. 시즌 랭킹 page {page} ({(page - 1) * 50 + 1}~{page * 50}위)",
        page == 1
            ? "원본 매치 기록을 매번 GROUP BY 하는 방식과, 적재 때 갱신해 둔 `PlayerSeasonStat` 집계 테이블을 읽는 방식을 비교한다. " +
              "집계 테이블 쪽은 정렬용 인덱스 `IX_PlayerSeasonStat_Rank` 유무도 나눠 잰다."
            : "같은 비교를 뒤쪽 페이지로 한다. OFFSET이 커지면 앞 순위를 모두 계산·정렬한 뒤 건너뛰어야 한다.",
        rows);
}

// ---- 실험 2: 플레이어 최근 매치 20건 ----
const string recentMatches = """
    SELECT TOP (20) mp.MatchId, m.StartedAt, mp.Kills, mp.Deaths, mp.Assists, mp.IsWin
    FROM dbo.MatchParticipant mp
    JOIN dbo.GameMatch m ON m.MatchId = mp.MatchId
    WHERE mp.PlayerId = @PlayerId AND m.SeasonId = @SeasonId
    ORDER BY mp.MatchId DESC;
    """;
var playerIds = await bench.PlayerSampleAsync(100);
var recentRows = new List<Result>();
await using (await bench.WithoutIndexAsync("IX_MatchParticipant_Player_Match", "dbo.MatchParticipant"))
{
    recentRows.Add(await bench.MeasureAsync("인덱스 없음 (PK를 MatchId 역순으로 훑다가 20건에서 멈춤)", 30,
        i => (recentMatches, [P("@PlayerId", playerIds[i % playerIds.Count]), P("@SeasonId", 1)], CommandType.Text)));
}
recentRows.Add(await bench.MeasureAsync("(PlayerId, MatchId DESC) 커버링 인덱스", 200,
    i => (recentMatches, [P("@PlayerId", playerIds[i % playerIds.Count]), P("@SeasonId", 1)], CommandType.Text)));
Section("2. 플레이어 최근 매치 20건",
    $"같은 쿼리를 `IX_MatchParticipant_Player_Match` 유무만 바꿔 잰다. 플레이어 {playerIds.Count}명을 돌아가며 조회한다.", recentRows);

// ---- 실험 3: 시즌 전적 갱신 ----
var batch = await bench.LatestBatchAsync();
if (batch is null)
{
    report.AppendLine("## 3. 시즌 전적 갱신");
    report.AppendLine();
    report.AppendLine("건너뜀: 적재 배치가 2개 이상 있어야 한다. 생성기를 `--matches 1000`으로 한 번 더 실행한 뒤 다시 측정한다.");
    report.AppendLine();
    Console.WriteLine("집계 갱신 실험 건너뜀: 두 번째 적재 배치가 없습니다.");
}
else
{
    var (batchId, batchMatches) = batch.Value;
    var refreshRows = new List<Result>
    {
        await bench.MeasureInRollbackAsync("전체 재계산 `usp_RebuildSeasonStats`", 5,
            ("dbo.usp_RebuildSeasonStats", [P("@SeasonId", 1)], CommandType.StoredProcedure)),
        await bench.MeasureInRollbackAsync($"증분 MERGE `usp_RefreshSeasonStats` (배치 {batchMatches:N0}매치)", 10,
            ("dbo.usp_RefreshSeasonStats", [P("@LoadBatchId", batchId)], CommandType.StoredProcedure),
            setup: $"UPDATE dbo.LoadBatch SET StatsAppliedAt = NULL WHERE LoadBatchId = {batchId};"),
    };
    Section("3. 시즌 전적 갱신 (새 적재 배치 반영)",
        $"새 배치({batchMatches:N0}매치)가 들어왔을 때, 시즌 전체를 다시 계산하는 방식과 배치에 든 플레이어만 MERGE 하는 방식을 비교한다. " +
        "각 실행은 트랜잭션 안에서 하고 롤백한다(롤백 시간은 측정에서 뺀다).", refreshRows);
}

Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
await File.WriteAllTextAsync(outPath, report.ToString());
Console.WriteLine($"결과 저장: {outPath}");
return 0;

void Section(string title, string description, List<Result> rows)
{
    var baseline = rows[0];
    var sb = new StringBuilder();
    sb.AppendLine($"## {title}");
    sb.AppendLine();
    sb.AppendLine(description);
    sb.AppendLine();
    sb.AppendLine("| 방식 | 실행 횟수 | 중앙값 (ms) | p95 (ms) | 논리적 읽기 | 중앙값 기준 |");
    sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
    foreach (var r in rows)
    {
        var ratio = r == baseline ? "기준" : $"{baseline.MedianMs / Math.Max(r.MedianMs, 0.001):N1}배 빠름";
        sb.AppendLine($"| {r.Name} | {r.Runs} | {r.MedianMs:N2} | {r.P95Ms:N2} | {r.LogicalReads:N0} | {ratio} |");
    }
    sb.AppendLine();
    report.Append(sb);
    Console.WriteLine(sb.ToString());
}

static SqlParameter P(string name, object value) => new(name, value);

sealed record Result(string Name, int Runs, double MedianMs, double P95Ms, long LogicalReads);

sealed partial class Bench(SqlConnection conn)
{
    const int Warmup = 3;

    [GeneratedRegex(@"logical reads (\d+)")]
    private static partial Regex LogicalReadsRegex();

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var cmd = new SqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    public async Task<List<int>> PlayerSampleAsync(int count)
    {
        var ids = new List<int>();
        await using var cmd = new SqlCommand(
            "SELECT TOP (@n) PlayerId FROM dbo.PlayerSeasonStat WHERE SeasonId = 1 ORDER BY CHECKSUM(PlayerId * 7919)", conn);
        cmd.Parameters.AddWithValue("@n", count);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) ids.Add(r.GetInt32(0));
        return ids;
    }

    /// 두 번째 이후의 가장 최근 완료 배치 (첫 배치는 시즌 전체라 증분 비교에 맞지 않다).
    public async Task<(int Id, int Matches)?> LatestBatchAsync()
    {
        await using var cmd = new SqlCommand("""
            SELECT TOP (1) LoadBatchId, MatchRows FROM dbo.LoadBatch
            WHERE CompletedAt IS NOT NULL AND LoadBatchId > (SELECT MIN(LoadBatchId) FROM dbo.LoadBatch)
            ORDER BY LoadBatchId DESC
            """, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? (r.GetInt32(0), r.GetInt32(1)) : null;
    }

    /// 인덱스를 지우고, Dispose 때 원래 정의 그대로 다시 만든다.
    public async Task<IAsyncDisposable> WithoutIndexAsync(string index, string table)
    {
        var definition = await ScalarAsync<string>($"""
            SELECT CONCAT('CREATE INDEX ', i.name, ' ON {table} (',
                (SELECT STRING_AGG(CONCAT(QUOTENAME(c.name), IIF(ic.is_descending_key = 1, ' DESC', '')), ', ')
                        WITHIN GROUP (ORDER BY ic.key_ordinal)
                 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                 WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0),
                ')',
                (SELECT ' INCLUDE (' + STRING_AGG(QUOTENAME(c.name), ', ') + ')'
                 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                 WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1))
            FROM sys.indexes i WHERE i.name = '{index}' AND i.object_id = OBJECT_ID('{table}')
            """);
        if (string.IsNullOrEmpty(definition))
            throw new InvalidOperationException($"{index} 인덱스가 없습니다. db/apply.sh 로 V005를 다시 적용하세요.");

        await ExecAsync($"DROP INDEX {index} ON {table};");
        Console.WriteLine($"  (인덱스 {index} 제거)");
        return new Restore(async () =>
        {
            await ExecAsync(definition);
            Console.WriteLine($"  (인덱스 {index} 복원)");
        });
    }

    public async Task<Result> MeasureAsync(string name, int runs, Func<int, (string Sql, SqlParameter[] Ps, CommandType Type)> make)
    {
        for (var i = 0; i < Warmup; i++) await RunAsync(make(i));

        var times = new List<double>();
        for (var i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            await RunAsync(make(i));
            times.Add(sw.Elapsed.TotalMilliseconds);
        }

        var reads = await LogicalReadsAsync(() => RunAsync(make(0)));
        var result = Summarize(name, times, reads);
        Console.WriteLine($"  {name}: 중앙값 {result.MedianMs:N2}ms, p95 {result.P95Ms:N2}ms, 읽기 {reads:N0}");
        return result;
    }

    public async Task<Result> MeasureInRollbackAsync(string name, int runs, (string Sql, SqlParameter[] Ps, CommandType Type) call, string? setup = null)
    {
        var times = new List<double>();
        long reads = 0;
        for (var i = 0; i < Warmup + runs; i++)
        {
            await ExecAsync("BEGIN TRAN;");
            try
            {
                if (setup is not null) await ExecAsync(setup);
                var measureReads = i == Warmup;
                var sw = Stopwatch.StartNew();
                if (measureReads) reads = await LogicalReadsAsync(() => RunAsync(Clone(call)));
                else await RunAsync(Clone(call));
                if (i >= Warmup && !measureReads) times.Add(sw.Elapsed.TotalMilliseconds);
            }
            finally
            {
                await ExecAsync("IF @@TRANCOUNT > 0 ROLLBACK;");
            }
        }

        var result = Summarize(name, times, reads);
        Console.WriteLine($"  {name}: 중앙값 {result.MedianMs:N2}ms, p95 {result.P95Ms:N2}ms, 읽기 {reads:N0}");
        return result;
    }

    static (string, SqlParameter[], CommandType) Clone((string Sql, SqlParameter[] Ps, CommandType Type) c) =>
        (c.Sql, c.Ps.Select(p => new SqlParameter(p.ParameterName, p.Value)).ToArray(), c.Type);

    async Task<long> LogicalReadsAsync(Func<Task> run)
    {
        long total = 0;
        void Handler(object _, SqlInfoMessageEventArgs e)
        {
            foreach (SqlError err in e.Errors)
            {
                var m = LogicalReadsRegex().Match(err.Message);
                if (m.Success) total += long.Parse(m.Groups[1].Value);
            }
        }

        await ExecAsync("SET STATISTICS IO ON;");
        conn.InfoMessage += Handler;
        try { await run(); }
        finally
        {
            conn.InfoMessage -= Handler;
            await ExecAsync("SET STATISTICS IO OFF;");
        }
        return total;
    }

    async Task RunAsync((string Sql, SqlParameter[] Ps, CommandType Type) call)
    {
        await using var cmd = new SqlCommand(call.Sql, conn) { CommandType = call.Type, CommandTimeout = 600 };
        cmd.Parameters.AddRange(call.Ps.Select(p => new SqlParameter(p.ParameterName, p.Value)).ToArray());
        await using var r = await cmd.ExecuteReaderAsync();
        do { while (await r.ReadAsync()) { } } while (await r.NextResultAsync());
    }

    async Task ExecAsync(string sql)
    {
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 600 };
        await cmd.ExecuteNonQueryAsync();
    }

    static Result Summarize(string name, List<double> times, long reads)
    {
        times.Sort();
        double Pct(double p) => times[Math.Min(times.Count - 1, (int)Math.Ceiling(p * times.Count) - 1)];
        return new Result(name, times.Count, Pct(0.5), Pct(0.95), reads);
    }

    sealed class Restore(Func<Task> action) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await action();
    }
}
