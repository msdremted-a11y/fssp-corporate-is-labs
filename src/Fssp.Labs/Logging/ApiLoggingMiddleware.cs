using System.Text;

namespace Fssp.Labs.Logging;

/// <summary>
/// Лабораторная №4: каждый завершённый HTTP-запрос к API фиксируется одним
/// событием — дата/время (timestamp добавляет Serilog), метод, путь с query
/// string, текст тела запроса, код ответа и текст тела ответа.
/// Тело запроса читается с буферизацией (поток возвращается в начало, чтобы
/// конечная точка могла прочитать его повторно), тело ответа перехватывается
/// через временный MemoryStream и после формирования копируется в исходный
/// поток. API обрабатывает только учебные CSV/JSON/HTML небольшого размера,
/// поэтому ограничение на длину тел не вводится. Строки подключения и секреты
/// через API не передаются и в лог не попадают.
/// </summary>
public sealed class ApiLoggingMiddleware(
    RequestDelegate next,
    ILogger<ApiLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var requestBody = await ReadRequestBodyAsync(context.Request);

        var originalBody = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await next(context);
        }
        finally
        {
            var responseBody = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);

            buffer.Position = 0;
            await buffer.CopyToAsync(originalBody);
            context.Response.Body = originalBody;

            logger.LogInformation(
                "API {Method} {Path}{QueryString}: тело запроса [{RequestBody}]; " +
                "код ответа {StatusCode}; тело ответа [{ResponseBody}]",
                context.Request.Method,
                context.Request.Path,
                context.Request.QueryString,
                requestBody,
                context.Response.StatusCode,
                responseBody);
        }
    }

    private static async Task<string> ReadRequestBodyAsync(HttpRequest request)
    {
        request.EnableBuffering();
        using var reader = new StreamReader(request.Body, Encoding.UTF8, leaveOpen: true);
        var body = await reader.ReadToEndAsync();
        request.Body.Position = 0;
        return body;
    }
}
