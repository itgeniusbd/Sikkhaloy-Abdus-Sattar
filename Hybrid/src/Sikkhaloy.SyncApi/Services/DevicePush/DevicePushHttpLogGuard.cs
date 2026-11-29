using Microsoft.AspNetCore.HttpLogging;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>
/// Device calls are never written by HTTP logging: the path /dp/{secret}/iclock/... carries the device secret, and the query / body carry punches
/// (device user numbers and times). Even with the logging level raised, nothing of /dp and /iclock reaches a log.
/// </summary>
internal sealed class DevicePushHttpLogGuard : IHttpLoggingInterceptor
{
    private static bool IsDevicePath(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/dp", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/iclock", StringComparison.OrdinalIgnoreCase);

    public ValueTask OnRequestAsync(HttpLoggingInterceptorContext logContext)
    {
        if (IsDevicePath(logContext.HttpContext))
            logContext.LoggingFields = HttpLoggingFields.None;
        return ValueTask.CompletedTask;
    }

    public ValueTask OnResponseAsync(HttpLoggingInterceptorContext logContext)
    {
        if (IsDevicePath(logContext.HttpContext))
            logContext.LoggingFields = HttpLoggingFields.None;
        return ValueTask.CompletedTask;
    }
}