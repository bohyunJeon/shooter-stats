// 연결 문자열: ConnectionStrings__Default (환경 변수) 또는 dotnet user-secrets
// 관리자 API 키: Admin__ApiKey (환경 변수). 설정하지 않으면 관리자 API는 503을 돌려준다.

using Microsoft.EntityFrameworkCore;
using ShooterStats.Api.Data;
using ShooterStats.Api.Endpoints;
using ShooterStats.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

var connStr = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default 설정이 없습니다. 환경 변수 ConnectionStrings__Default 를 지정하세요.");

builder.Services.AddDbContext<StatsDbContext>(o => o.UseSqlServer(connStr));
builder.Services.AddSingleton(new SqlConnectionFactory(connStr));
builder.Services.AddMemoryCache();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<SqlErrorHandler>();
builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapOpenApi();   // GET /openapi/v1.json

// 헬스 체크: DB에 SELECT 1 이 되면 200, 아니면 503. 컨테이너·App Service 상태 확인용
app.MapGet("/health", async (SqlConnectionFactory db, CancellationToken ct) =>
{
    try
    {
        await using var conn = db.Create();
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(ct);
        return Results.Ok(new { status = "ok" });
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).ExcludeFromDescription();

var api = app.MapGroup("/api/v1");
PublicEndpoints.Map(api);

var admin = api.MapGroup("/admin").AddEndpointFilter<AdminKeyFilter>();
AdminEndpoints.Map(admin);

app.Run();
