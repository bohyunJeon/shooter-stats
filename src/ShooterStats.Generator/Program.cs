// 가상 슈팅 게임 매치 로그 생성기
// - 플레이어·매치·참가 기록·킬 로그를 만들어 SqlBulkCopy로 적재한다.
// - 일부 플레이어에 의도적인 이상 패턴(에임 보조, 후반 급등, 작업 킬)을 심고 목록을 data/planted_cheaters.csv로 남긴다.
//   탐지 결과와 비교해 재현율·정밀도를 잴 때 쓴다.
// - 적재가 끝나면 usp_RefreshSeasonStats로 시즌 전적을 증분 갱신한다. (--detect 를 주면 탐지까지 실행)
//
// 사용: dotnet run --project src/ShooterStats.Generator -- --players 10000 --matches 100000 --detect
//       --insert-mode row : 성능 비교용으로 SqlBulkCopy 대신 행마다 INSERT 한다 (기본 bulk)
//       --skip-if-loaded  : 시즌에 매치가 이미 있으면 아무것도 하지 않는다 (docker compose up 을 다시 해도 데이터가 두 번 쌓이지 않게)
// 연결 문자열: 환경 변수 ConnectionStrings__Default

using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using ShooterStats.Generator;

var opt = GeneratorOptions.Parse(args);
var connStr = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
if (string.IsNullOrWhiteSpace(connStr))
{
    Console.Error.WriteLine("환경 변수 ConnectionStrings__Default 에 DB 연결 문자열을 넣어 주세요.");
    return 1;
}

var rng = new Random(opt.Seed);
var total = Stopwatch.StartNew();

await using var conn = new SqlConnection(connStr);
await conn.OpenAsync();

var (seasonStart, seasonEnd) = await Db.GetSeasonRangeAsync(conn, opt.SeasonId);

if (opt.SkipIfLoaded)
{
    await using var cnt = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.GameMatch WHERE SeasonId = @s", conn);
    cnt.Parameters.AddWithValue("@s", opt.SeasonId);
    var existing = (long)(await cnt.ExecuteScalarAsync())!;
    if (existing > 0)
    {
        Console.WriteLine($"시즌 {opt.SeasonId}에 매치 {existing:N0}건이 이미 있어 생성을 건너뜁니다 (--skip-if-loaded).");
        return 0;
    }
}

// 1) 플레이어: 비어 있으면 만들고, 있으면 그대로 쓴다.
var playerIds = await Db.GetPlayerIdsAsync(conn);
if (playerIds.Count == 0)
{
    var sw = Stopwatch.StartNew();
    await Db.BulkInsertPlayersAsync(conn, opt.Players, rng);
    playerIds = await Db.GetPlayerIdsAsync(conn);
    Console.WriteLine($"플레이어 {playerIds.Count:N0}명 생성 ({sw.Elapsed.TotalSeconds:N1}s)");
}
else
{
    Console.WriteLine($"기존 플레이어 {playerIds.Count:N0}명 사용");
}

// 2) 플레이어 성향. 같은 --seed 와 같은 플레이어 목록이면 같은 이상 플레이어가 뽑힌다.
var profiles = Profiles.Build(playerIds, opt.Cheaters, new Random(opt.Seed ^ 0x5EED));
var planted = profiles.Where(p => p.Kind != CheatKind.None).ToList();
Console.WriteLine($"이상 패턴 플레이어 {planted.Count}명 (Aim {planted.Count(p => p.Kind == CheatKind.Aim)}, " +
                  $"Spike {planted.Count(p => p.Kind == CheatKind.Spike)}, Booster {planted.Count(p => p.Kind == CheatKind.Booster)}, Feeder {planted.Count(p => p.Kind == CheatKind.Feeder)})");

// 3) 매치 생성 + 적재
var loadBatchId = await Db.BeginLoadBatchAsync(conn, opt.SeasonId);
var nextMatchId = await Db.NextIdAsync(conn, "dbo.GameMatch", "MatchId");
var nextKillId = await Db.NextIdAsync(conn, "dbo.KillEvent", "KillEventId");

var gen = new MatchGenerator(profiles, rng);
var tables = new BulkTables();
long matchRows = 0, participantRows = 0, killRows = 0;
var load = Stopwatch.StartNew();
var span = seasonEnd - seasonStart;

for (var i = 0; i < opt.Matches; i++)
{
    var progress = (double)i / opt.Matches;
    var startedAt = seasonStart + TimeSpan.FromTicks((long)(span.Ticks * progress));
    gen.Generate(tables, nextMatchId++, opt.SeasonId, loadBatchId, startedAt, progress, ref nextKillId);

    if (tables.Match.Rows.Count >= opt.ChunkSize || i == opt.Matches - 1)
    {
        matchRows += tables.Match.Rows.Count;
        participantRows += tables.Participant.Rows.Count;
        killRows += tables.Kill.Rows.Count;
        if (opt.RowInsert) await Db.RowInsertAsync(conn, tables);
        else await Db.BulkCopyAsync(conn, tables);
        tables.Clear();
        Console.Write($"\r적재 {i + 1:N0}/{opt.Matches:N0} 매치 ({killRows / Math.Max(load.Elapsed.TotalSeconds, 0.001):N0} 킬 로그/s)   ");
    }
}
Console.WriteLine();
await Db.CompleteLoadBatchAsync(conn, loadBatchId, matchRows, participantRows, killRows);
var loadSec = load.Elapsed.TotalSeconds;
var allRows = matchRows + participantRows + killRows;
Console.WriteLine($"적재 완료 [{(opt.RowInsert ? "건별 INSERT" : "SqlBulkCopy")}]: 매치 {matchRows:N0} / 참가 {participantRows:N0} / 킬 로그 {killRows:N0} " +
                  $"({loadSec:N1}s, {allRows / Math.Max(loadSec, 0.001):N0} rows/s)");

// 4) 시즌 전적 증분 갱신
var refresh = Stopwatch.StartNew();
var applied = await Db.ExecScalarIntAsync(conn, "dbo.usp_RefreshSeasonStats", ("@LoadBatchId", loadBatchId));
Console.WriteLine($"시즌 전적 갱신: 플레이어 {applied:N0}명 ({refresh.Elapsed.TotalSeconds:N1}s)");

// 5) 탐지 (선택)
if (opt.Detect)
{
    var detect = Stopwatch.StartNew();
    var inserted = await Db.ExecScalarIntAsync(conn, "dbo.usp_DetectSuspiciousPlayers", ("@SeasonId", opt.SeasonId));
    Console.WriteLine($"이상 플레이 탐지: 새 탐지 {inserted:N0}건 ({detect.Elapsed.TotalSeconds:N1}s)");
}

// 6) 심어 둔 이상 플레이어 목록
Directory.CreateDirectory(Path.GetDirectoryName(opt.PlantedOut)!);
await File.WriteAllLinesAsync(opt.PlantedOut,
    new[] { "PlayerId,Kind,PartnerId" }.Concat(planted.Select(p => $"{p.PlayerId},{p.Kind},{p.PartnerId?.ToString() ?? ""}")));
Console.WriteLine($"심어 둔 이상 플레이어 목록: {opt.PlantedOut}");
Console.WriteLine($"전체 {total.Elapsed.TotalSeconds:N1}s");
return 0;

namespace ShooterStats.Generator
{
    sealed record GeneratorOptions(int Players, int Matches, int SeasonId, int Cheaters, int Seed, int ChunkSize, bool Detect, string PlantedOut, bool RowInsert, bool SkipIfLoaded)
    {
        public static GeneratorOptions Parse(string[] args)
        {
            int players = 10_000, matches = 100_000, season = 1, cheaters = 30, seed = 42, chunk = 2_000;
            var detect = false;
            var rowInsert = false;
            var skipIfLoaded = false;
            var plantedOut = Path.Combine("data", "planted_cheaters.csv");

            for (var i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 뒤에 값이 필요합니다.");
                switch (args[i])
                {
                    case "--players": players = int.Parse(Next()); break;
                    case "--matches": matches = int.Parse(Next()); break;
                    case "--season": season = int.Parse(Next()); break;
                    case "--cheaters": cheaters = int.Parse(Next()); break;
                    case "--seed": seed = int.Parse(Next()); break;
                    case "--chunk": chunk = int.Parse(Next()); break;
                    case "--planted-out": plantedOut = Next(); break;
                    case "--detect": detect = true; break;
                    case "--skip-if-loaded": skipIfLoaded = true; break;
                    case "--insert-mode":
                        rowInsert = Next() switch
                        {
                            "bulk" => false,
                            "row" => true,
                            var v => throw new ArgumentException($"--insert-mode 는 bulk 또는 row 입니다: {v}"),
                        };
                        break;
                    default: throw new ArgumentException($"알 수 없는 옵션: {args[i]}");
                }
            }

            if (players < 10) throw new ArgumentException("--players 는 10 이상이어야 합니다 (한 매치 10명).");
            if (cheaters * 2 > players) throw new ArgumentException("--cheaters 가 너무 많습니다.");
            return new GeneratorOptions(players, matches, season, cheaters, seed, chunk, detect, plantedOut, rowInsert, skipIfLoaded);
        }
    }

    enum CheatKind { None, Aim, Spike, Booster, Feeder }

    sealed class Profile
    {
        public int PlayerId { get; init; }
        public CheatKind Kind { get; set; }
        public int? PartnerId { get; set; }   // Booster ↔ Feeder 짝
        public double Skill { get; init; }    // 킬을 가져갈 가중치
        public double HsProb { get; init; }   // 헤드샷 확률
        public double Accuracy { get; init; } // 명중률

        // Spike는 시즌 마지막 10% 구간에서만 이상 행동을 한다.
        public bool Cheating(double progress) => Kind switch
        {
            CheatKind.Aim => true,
            CheatKind.Spike => progress >= 0.9,
            _ => false,
        };

        public double EffSkill(double progress) => Cheating(progress) ? Skill * 2.5 : Skill;
        public double EffAccuracy(double progress) => Cheating(progress) ? 0.55 : Accuracy;
        public double EffHsProb(double progress, double distanceM)
        {
            if (Cheating(progress)) return 0.65;                    // 거리와 무관하게 높은 헤드샷
            return distanceM >= 100 ? HsProb * 0.6 : HsProb;        // 일반 플레이어는 원거리에서 떨어진다
        }
    }

    static class Profiles
    {
        public static List<Profile> Build(List<int> playerIds, int cheaters, Random rng)
        {
            var list = playerIds.Select(id => new Profile
            {
                PlayerId = id,
                Skill = Stat.Clamp(Stat.Normal(rng, 1.0, 0.25), 0.3, 2.0),
                HsProb = Stat.Clamp(Stat.Normal(rng, 0.22, 0.05), 0.05, 0.45),
                Accuracy = Stat.Clamp(Stat.Normal(rng, 0.25, 0.04), 0.10, 0.40),
            }).ToList();

            // 이상 패턴: Aim 50%, Spike 30%, Booster 20% (Booster마다 Feeder 1명)
            var shuffled = list.OrderBy(_ => rng.Next()).ToList();
            var aim = cheaters / 2;
            var spike = cheaters * 3 / 10;
            var booster = cheaters - aim - spike;
            var k = 0;
            for (var i = 0; i < aim; i++) shuffled[k++].Kind = CheatKind.Aim;
            for (var i = 0; i < spike; i++) shuffled[k++].Kind = CheatKind.Spike;
            for (var i = 0; i < booster; i++)
            {
                var b = shuffled[k++];
                var f = shuffled[k++];
                b.Kind = CheatKind.Booster; b.PartnerId = f.PlayerId;
                f.Kind = CheatKind.Feeder; f.PartnerId = b.PlayerId;
            }
            return list;
        }
    }

    sealed class MatchGenerator(List<Profile> profiles, Random rng)
    {
        static readonly (string Name, double Weight, double MinM, double MaxM)[] Weapons =
        [
            ("AR-7", 0.40, 5, 90),
            ("SMG-2", 0.25, 2, 40),
            ("SR-9", 0.15, 40, 250),
            ("SG-4", 0.10, 1, 15),
            ("PT-1", 0.10, 2, 30),
        ];

        readonly Dictionary<int, Profile> _byId = profiles.ToDictionary(p => p.PlayerId);
        // Feeder는 짝(Booster)이 뽑힐 때만 매치에 들어간다. 무작위로도 뽑히면 경기 수가 다른 플레이어의 2배가 된다.
        readonly List<Profile> _pool = profiles.Where(p => p.Kind != CheatKind.Feeder).ToList();
        readonly Profile[] _slots = new Profile[10];
        readonly int[] _kills = new int[10], _deaths = new int[10], _assists = new int[10], _hs = new int[10];

        public void Generate(BulkTables t, long matchId, int seasonId, int loadBatchId, DateTime startedAt, double progress, ref long nextKillId)
        {
            PickPlayers();
            Array.Clear(_kills); Array.Clear(_deaths); Array.Clear(_assists); Array.Clear(_hs);

            var duration = (short)rng.Next(600, 1500);
            var totalKills = rng.Next(40, 71);

            for (var n = 0; n < totalKills; n++)
            {
                var killer = PickKiller(progress);
                var victim = PickVictim(killer);
                if (TryRedirectToBooster(victim, out var booster)) killer = booster;

                var w = PickWeapon();
                var distance = Math.Round(w.MinM + rng.NextDouble() * (w.MaxM - w.MinM), 1);
                var headshot = rng.NextDouble() < _slots[killer].EffHsProb(progress, distance);

                _kills[killer]++;
                _deaths[victim]++;
                if (headshot) _hs[killer]++;
                if (rng.NextDouble() < 0.4)
                {
                    var mate = Teammate(killer);
                    _assists[mate]++;
                }

                t.Kill.Rows.Add(nextKillId++, matchId, _slots[killer].PlayerId, _slots[victim].PlayerId, w.Name,
                    headshot, (decimal)distance, (short)rng.Next(5, duration));
            }

            var team1 = _kills.Take(5).Sum();
            var team2 = _kills.Skip(5).Sum();
            byte winner = team1 == team2 ? (byte)(rng.Next(2) + 1) : team1 > team2 ? (byte)1 : (byte)2;

            t.Match.Rows.Add(matchId, seasonId, rng.Next(1, 6), startedAt, duration, winner, loadBatchId);

            for (var s = 0; s < 10; s++)
            {
                byte team = s < 5 ? (byte)1 : (byte)2;
                var fired = rng.Next(150, 401);
                var hit = (int)Math.Round(fired * Stat.Clamp(Stat.Normal(rng, _slots[s].EffAccuracy(progress), 0.03), 0.02, 0.95));
                t.Participant.Rows.Add(matchId, _slots[s].PlayerId, team,
                    (short)_kills[s], (short)_deaths[s], (short)_assists[s], (short)_hs[s],
                    fired, hit, _kills[s] * 100 + rng.Next(0, 800), team == winner);
            }
        }

        // Feeder를 뺀 풀에서 10명을 중복 없이 뽑는다. Booster가 뽑히면 짝인 Feeder를 상대 팀에 넣는다.
        void PickPlayers()
        {
            var used = new HashSet<int>();
            for (var s = 0; s < 10; s++)
            {
                Profile p;
                do { p = _pool[rng.Next(_pool.Count)]; } while (!used.Add(p.PlayerId));
                _slots[s] = p;
            }

            for (var s = 0; s < 10; s++)
            {
                if (_slots[s].Kind != CheatKind.Booster || _slots[s].PartnerId is not int partnerId) continue;
                if (used.Contains(partnerId)) continue;
                var opposite = s < 5 ? 5 + rng.Next(5) : rng.Next(5);
                if (_slots[opposite].Kind != CheatKind.None) continue;
                used.Remove(_slots[opposite].PlayerId);
                _slots[opposite] = _byId[partnerId];
                used.Add(partnerId);
            }
        }

        int PickKiller(double progress)
        {
            var sum = 0.0;
            for (var s = 0; s < 10; s++) sum += _slots[s].EffSkill(progress);
            var r = rng.NextDouble() * sum;
            for (var s = 0; s < 10; s++)
            {
                r -= _slots[s].EffSkill(progress);
                if (r <= 0) return s;
            }
            return 9;
        }

        int PickVictim(int killer)
        {
            var baseIdx = killer < 5 ? 5 : 0;
            // Booster는 상대 팀의 짝(Feeder)을 우선 노린다.
            if (_slots[killer].Kind == CheatKind.Booster && rng.NextDouble() < 0.8)
            {
                for (var s = baseIdx; s < baseIdx + 5; s++)
                    if (_slots[s].PlayerId == _slots[killer].PartnerId) return s;
            }
            return baseIdx + rng.Next(5);
        }

        // Feeder의 데스는 상대 팀에 있는 짝(Booster)에게 몰아 준다.
        bool TryRedirectToBooster(int victim, out int booster)
        {
            booster = -1;
            if (_slots[victim].Kind != CheatKind.Feeder || rng.NextDouble() >= 0.8) return false;
            var baseIdx = victim < 5 ? 5 : 0;
            for (var s = baseIdx; s < baseIdx + 5; s++)
            {
                if (_slots[s].PlayerId == _slots[victim].PartnerId) { booster = s; return true; }
            }
            return false;
        }

        int Teammate(int s)
        {
            var baseIdx = s < 5 ? 0 : 5;
            int m;
            do { m = baseIdx + rng.Next(5); } while (m == s);
            return m;
        }

        (string Name, double Weight, double MinM, double MaxM) PickWeapon()
        {
            var r = rng.NextDouble();
            foreach (var w in Weapons)
            {
                r -= w.Weight;
                if (r <= 0) return w;
            }
            return Weapons[^1];
        }
    }

    sealed class BulkTables
    {
        public DataTable Match { get; } = Create("dbo.GameMatch",
            ("MatchId", typeof(long)), ("SeasonId", typeof(int)), ("MapId", typeof(int)), ("StartedAt", typeof(DateTime)),
            ("DurationSec", typeof(short)), ("WinnerTeam", typeof(byte)), ("LoadBatchId", typeof(int)));

        public DataTable Participant { get; } = Create("dbo.MatchParticipant",
            ("MatchId", typeof(long)), ("PlayerId", typeof(int)), ("Team", typeof(byte)),
            ("Kills", typeof(short)), ("Deaths", typeof(short)), ("Assists", typeof(short)), ("Headshots", typeof(short)),
            ("ShotsFired", typeof(int)), ("ShotsHit", typeof(int)), ("DamageDealt", typeof(int)), ("IsWin", typeof(bool)));

        public DataTable Kill { get; } = Create("dbo.KillEvent",
            ("KillEventId", typeof(long)), ("MatchId", typeof(long)), ("KillerId", typeof(int)), ("VictimId", typeof(int)),
            ("Weapon", typeof(string)), ("IsHeadshot", typeof(bool)), ("DistanceM", typeof(decimal)), ("ElapsedSec", typeof(short)));

        public void Clear() { Match.Clear(); Participant.Clear(); Kill.Clear(); }

        static DataTable Create(string name, params (string Name, Type Type)[] cols)
        {
            var t = new DataTable(name);
            foreach (var (n, ty) in cols) t.Columns.Add(n, ty);
            return t;
        }
    }

    static class Db
    {
        public static async Task<(DateTime Start, DateTime End)> GetSeasonRangeAsync(SqlConnection conn, int seasonId)
        {
            await using var cmd = new SqlCommand("SELECT StartAt, EndAt FROM dbo.Season WHERE SeasonId = @id", conn);
            cmd.Parameters.AddWithValue("@id", seasonId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) throw new InvalidOperationException($"시즌 {seasonId}이 없습니다. db/apply.sh 를 먼저 실행하세요.");
            return (r.GetDateTime(0), r.GetDateTime(1));
        }

        public static async Task<List<int>> GetPlayerIdsAsync(SqlConnection conn)
        {
            var ids = new List<int>();
            await using var cmd = new SqlCommand("SELECT PlayerId FROM dbo.Player ORDER BY PlayerId", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) ids.Add(r.GetInt32(0));
            return ids;
        }

        public static async Task BulkInsertPlayersAsync(SqlConnection conn, int count, Random rng)
        {
            string[] regions = ["KR", "KR", "KR", "JP", "TW", "US"];
            var t = new DataTable();
            t.Columns.Add("Nickname", typeof(string));
            t.Columns.Add("Region", typeof(string));
            for (var i = 1; i <= count; i++) t.Rows.Add($"player_{i:D5}", regions[rng.Next(regions.Length)]);

            using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.CheckConstraints, null)
            {
                DestinationTableName = "dbo.Player",
                BatchSize = 10_000,
            };
            bulk.ColumnMappings.Add("Nickname", "Nickname");
            bulk.ColumnMappings.Add("Region", "Region");
            await bulk.WriteToServerAsync(t);
        }

        public static async Task<int> BeginLoadBatchAsync(SqlConnection conn, int seasonId)
        {
            await using var cmd = new SqlCommand(
                "INSERT dbo.LoadBatch (SeasonId) OUTPUT INSERTED.LoadBatchId VALUES (@s)", conn);
            cmd.Parameters.AddWithValue("@s", seasonId);
            return (int)(await cmd.ExecuteScalarAsync())!;
        }

        public static async Task CompleteLoadBatchAsync(SqlConnection conn, int id, long matches, long participants, long kills)
        {
            await using var cmd = new SqlCommand(
                "UPDATE dbo.LoadBatch SET CompletedAt = SYSUTCDATETIME(), MatchRows = @m, ParticipantRows = @p, KillRows = @k WHERE LoadBatchId = @id", conn);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@m", (int)matches);
            cmd.Parameters.AddWithValue("@p", (int)participants);
            cmd.Parameters.AddWithValue("@k", (int)Math.Min(kills, int.MaxValue));
            await cmd.ExecuteNonQueryAsync();
        }

        // table·column은 코드 안의 상수만 넘긴다(사용자 입력 아님).
        public static async Task<long> NextIdAsync(SqlConnection conn, string table, string column)
        {
            await using var cmd = new SqlCommand($"SELECT ISNULL(MAX({column}), 0) + 1 FROM {table}", conn);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        // 부모 → 자식 순서로 적재한다. CheckConstraints로 FK를 검사해 제약이 '신뢰됨' 상태로 남게 한다.
        public static async Task BulkCopyAsync(SqlConnection conn, BulkTables t)
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
            foreach (var table in new[] { t.Match, t.Participant, t.Kill })
            {
                using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.TableLock, tx)
                {
                    DestinationTableName = table.TableName,
                    BatchSize = 10_000,
                    BulkCopyTimeout = 300,
                };
                foreach (DataColumn c in table.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
                await bulk.WriteToServerAsync(table);
            }
            await tx.CommitAsync();
        }

        // 성능 비교용 Before: 행마다 파라미터 INSERT 한 번 (자동 커밋).
        // 파라미터 형을 열과 맞춰 sp_executesql 실행 계획이 재사용되게 한다 (컴파일 비용은 빼고 왕복·커밋 비용만 남긴다).
        public static async Task RowInsertAsync(SqlConnection conn, BulkTables t)
        {
            foreach (var table in new[] { t.Match, t.Participant, t.Kill })
            {
                var cols = table.Columns.Cast<DataColumn>().ToList();
                await using var cmd = new SqlCommand(
                    $"INSERT {table.TableName} ({string.Join(", ", cols.Select(c => c.ColumnName))}) " +
                    $"VALUES ({string.Join(", ", cols.Select(c => "@" + c.ColumnName))})", conn);
                foreach (var c in cols) cmd.Parameters.Add(new SqlParameter("@" + c.ColumnName, ToSqlType(c)));
                foreach (var p in cmd.Parameters.Cast<SqlParameter>().Where(p => p.SqlDbType is SqlDbType.VarChar))
                    p.Size = 20;   // KillEvent.Weapon VARCHAR(20)
                foreach (var p in cmd.Parameters.Cast<SqlParameter>().Where(p => p.SqlDbType is SqlDbType.DateTime2))
                    p.Scale = 0;   // GameMatch.StartedAt DATETIME2(0)
                foreach (var p in cmd.Parameters.Cast<SqlParameter>().Where(p => p.SqlDbType is SqlDbType.Decimal))
                {
                    p.Precision = 5; p.Scale = 1;
                }

                foreach (DataRow row in table.Rows)
                {
                    for (var i = 0; i < cols.Count; i++) cmd.Parameters[i].Value = row[i];
                    await cmd.ExecuteNonQueryAsync();
                }
            }
        }

        static SqlDbType ToSqlType(DataColumn c) => Type.GetTypeCode(c.DataType) switch
        {
            TypeCode.Int64 => SqlDbType.BigInt,
            TypeCode.Int32 => SqlDbType.Int,
            TypeCode.Int16 => SqlDbType.SmallInt,
            TypeCode.Byte => SqlDbType.TinyInt,
            TypeCode.Boolean => SqlDbType.Bit,
            TypeCode.DateTime => SqlDbType.DateTime2,
            TypeCode.Decimal => SqlDbType.Decimal,
            _ => SqlDbType.VarChar,
        };

        public static async Task<int> ExecScalarIntAsync(SqlConnection conn, string proc, params (string Name, object Value)[] ps)
        {
            await using var cmd = new SqlCommand(proc, conn) { CommandType = CommandType.StoredProcedure, CommandTimeout = 600 };
            foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }
    }

    static class Stat
    {
        // Box–Muller 정규분포 샘플
        public static double Normal(Random rng, double mean, double sd)
        {
            var u1 = 1.0 - rng.NextDouble();
            var u2 = rng.NextDouble();
            return mean + sd * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
        }

        public static double Clamp(double v, double min, double max) => Math.Min(Math.Max(v, min), max);
    }
}
