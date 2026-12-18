using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ShooterStats.Api.Infrastructure;

/// <summary>Dapper로 SP를 호출할 때 쓰는 연결 팩토리.</summary>
public sealed class SqlConnectionFactory(string connectionString)
{
    public SqlConnection Create() => new(connectionString);
}

/// <summary>
/// SP가 THROW 504xx 로 던진 업무 오류를 HTTP 4xx ProblemDetails로 바꾼다.
/// 예: 50404 → 404, 50409 → 409, 50412 → 412.
/// </summary>
public sealed class SqlErrorHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is not SqlException sql || sql.Number is < 50400 or > 50499)
            return false;

        var status = sql.Number - 50000;
        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails { Status = status, Title = sql.Message },
        });
    }
}

/// <summary>/api/v1/admin 아래 요청은 X-Admin-Key 헤더가 설정값과 같아야 통과한다.</summary>
public sealed class AdminKeyFilter(IConfiguration config) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var expected = config["Admin:ApiKey"];
        if (string.IsNullOrEmpty(expected))
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "관리자 API 키가 설정되지 않았습니다.");

        var given = context.HttpContext.Request.Headers["X-Admin-Key"].ToString();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected)))
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "관리자 키가 올바르지 않습니다.");

        return await next(context);
    }
}
