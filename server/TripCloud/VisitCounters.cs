namespace TripCloud;

// The minute buckets contain no IP addresses, query strings, account names or tokens.
internal sealed class VisitCounters
{
    private long health, dashboard, failures;

    public async Task Count(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path;
        if (HttpMethods.IsGet(context.Request.Method))
        {
            if (path == "/health") Interlocked.Increment(ref health);
            else if (path == "/admin") Interlocked.Increment(ref dashboard);
        }
        try { await next(context); }
        catch
        {
            Interlocked.Increment(ref failures);
            throw;
        }
        if (context.Response.StatusCode >= 500) Interlocked.Increment(ref failures);
    }

    public void Flush(ILogger log)
    {
        var h = Interlocked.Exchange(ref health, 0);
        var d = Interlocked.Exchange(ref dashboard, 0);
        var f = Interlocked.Exchange(ref failures, 0);
        if (h + d + f > 0)
            log.LogInformation("TripCloud minute: health={Health}, dashboard={Dashboard}, failures={Failures}", h, d, f);
    }
}
