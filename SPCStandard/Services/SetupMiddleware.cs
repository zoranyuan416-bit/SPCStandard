using System.Net;
using SPCStandard.Data;

namespace SPCStandard.Services;

public class SetupMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, SpcDbContext db)
    {
        var setup = context.Request.Path.StartsWithSegments("/Setup");
        if (await DbInitializer.IsInitializedAsync(db, context.RequestAborted))
        {
            if (!setup) { await next(context); return; }
            context.Response.Headers.CacheControl = "no-store";
            if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                context.Response.Redirect($"{context.Request.PathBase}/Account/Login");
            else
                await Results.Problem(statusCode: 409, title: "系统已初始化，不可重复初始化。").ExecuteAsync(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        var host = context.Request.Host.Host.Trim('[', ']');
        var localHost = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
        var local = context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) && localHost;
        if (setup)
        {
            if (local) await next(context);
            else await Results.Problem(statusCode: 403, title: "首次设置仅允许在服务器本机通过 localhost 或回环地址访问。").ExecuteAsync(context);
            return;
        }
        if (local && !context.Request.Path.StartsWithSegments("/api")
            && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
        {
            context.Response.Redirect($"{context.Request.PathBase}/Setup");
            return;
        }
        await Results.Problem(statusCode: 503, title: "系统尚未初始化，请管理员在服务器本机完成首次设置。").ExecuteAsync(context);
    }
}
