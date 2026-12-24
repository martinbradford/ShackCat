using System.Net;
using System.Reflection;

namespace ScuLan101.Server;

/// <summary>
/// The web dashboard. Anyone on the network may look, stop a transmission, lock transmit or
/// go back to the normal time limit.
/// Everything else needs a signed-in administrator.
/// </summary>
internal static class Dashboard
{
    private const string Cookie = "sculan101";
    private static readonly DateTimeOffset _started = System.Diagnostics.Process.GetCurrentProcess().StartTime;
    private static readonly string _html = ReadPage("Dashboard.html");

    private sealed record SignInRequest(string? Password);

    private sealed record PasswordRequest(string? Code, string? OldPassword, string? Password);

    private sealed record LevelRequest(string? Address, string? Level);

    /// <summary>A sequence isn't cancelled if the browser gives up: stopping between the radio and the socket helps nobody.</summary>
    private sealed record PsuRequest(bool Force, bool RadioToo);

    /// <summary>systemd sets this for its services, and starts this one again when it ends.</summary>
    private static bool IsService => Environment.GetEnvironmentVariable("INVOCATION_ID") is not null;

    public static void Map(WebApplication app)
    {
        app.MapGet("/", (HttpContext context) => ShowPage(context, _html));

        RouteGroupBuilder open = app.MapGroup("/api");
        open.AddEndpointFilter(async (context, next) => Program.IsForeignPage(context.HttpContext)
            ? Results.StatusCode(StatusCodes.Status403Forbidden)
            : await next(context));
        open.MapGet("/dashboard", Describe);
        open.MapPost("/transmit/lock", (HttpContext context, TransmitControl transmit, ClientList clients) =>
        {
            transmit.Lock(clients.NameOf(context.Connection.RemoteIpAddress));
            return Results.Ok();
        });
        open.MapPost("/transmit/short", (HttpContext context, TransmitControl transmit, ClientList clients) =>
        {
            transmit.AllowLong(false, clients.NameOf(context.Connection.RemoteIpAddress));
            return Results.Ok();
        });
        open.MapPost("/sign-in", (HttpContext context, SignInRequest request, Accounts accounts) =>
        {
            string? token = accounts.SignIn(Accounts.Administrator, request.Password ?? "", Address(context), out string? problem);
            return Answer(context, token, problem);
        });
        open.MapPost("/first-password", (HttpContext context, PasswordRequest request, Accounts accounts) =>
        {
            string? token = accounts.SetFirstPassword(request.Code ?? "", request.Password ?? "", Address(context), out string? problem);
            return Answer(context, token, problem);
        });
        open.MapPost("/sign-out", (HttpContext context, Accounts accounts) =>
        {
            accounts.SignOut(context.Request.Cookies[Cookie] ?? "");
            context.Response.Cookies.Delete(Cookie);
            return Results.Ok();
        });

        RouteGroupBuilder administrator = open.MapGroup("");
        administrator.AddEndpointFilter(async (context, next) => Who(context.HttpContext) is { Role: Role.Administrator }
            ? await next(context)
            : Results.Text("sign in first", statusCode: StatusCodes.Status401Unauthorized));
        administrator.MapPost("/transmit/unlock", (HttpContext context, TransmitControl transmit, ClientList clients) =>
        {
            transmit.Unlock(clients.NameOf(context.Connection.RemoteIpAddress));
            return Results.Ok();
        });
        administrator.MapPost("/transmit/long", (HttpContext context, TransmitControl transmit, ClientList clients) =>
        {
            transmit.AllowLong(true, clients.NameOf(context.Connection.RemoteIpAddress));
            return Results.Ok();
        });
        administrator.MapPost("/password", (HttpContext context, PasswordRequest request, Accounts accounts) =>
        {
            string? token = accounts.ChangePassword(Who(context)!.Name, request.OldPassword ?? "", request.Password ?? "",
                Address(context), out string? problem);
            return Answer(context, token, problem);
        });
        administrator.MapPost("/clients/level", SetLevel);
        administrator.MapPost("/power/force-off", (HttpContext context, TransmitControl transmit, ClientList clients) =>
            transmit.ForceRadioOff(clients.NameOf(context.Connection.RemoteIpAddress)) is string problem
                ? Problem(problem)
                : Results.Ok());
        administrator.MapPost("/psu/off", async (HttpContext context, PsuRequest request, PsuPowerService psu, ClientList clients) =>
            await psu.SwitchOffAsync(clients.NameOf(context.Connection.RemoteIpAddress), request.Force, CancellationToken.None)
                is string problem ? Problem(problem) : Results.Ok());
        administrator.MapPost("/psu/on", async (HttpContext context, PsuRequest request, PsuPowerService psu, ClientList clients) =>
            await psu.SwitchOnAsync(clients.NameOf(context.Connection.RemoteIpAddress), request.RadioToo, CancellationToken.None)
                is string problem ? Problem(problem) : Results.Ok());
        administrator.MapPost("/server/restart", Restart);
        administrator.MapPost("/pi/shutdown", ShutDownAsync);
    }

    private static IResult Describe(HttpContext context, ClientList clients, TransmitControl transmit, Accounts accounts,
        PiStatus pi, PsuPowerService psu)
    {
        return Results.Json(new
        {
            signedIn = Who(context) is not null,
            setupNeeded = accounts.SetupNeeded,
            server = new { version = Version(), started = _started, canRestart = IsService },
            pi = pi.Describe(),
            psu = psu.Describe(),
            computers = clients.Describe(context.Connection.RemoteIpAddress),
            transmissions = transmit.History().Select(record => new
            {
                at = record.At,
                who = clients.NameOf(record.From),
                outcome = record.Outcome,
                refused = record.Seconds is null,
                seconds = record.Seconds,
                hertz = record.Hertz,
                watts = record.Watts,
                audio = record.AudioPercent,
                alc = record.Highest.Alc,
                swr = record.Highest.Swr,
                count = record.Count,
            }),
        });
    }

    private static IResult SetLevel(LevelRequest request, ClientList clients, TransmitControl transmit, ILoggerFactory loggers)
    {
        if (!IPAddress.TryParse(request.Address, out IPAddress? address)
            || !Enum.TryParse(request.Level, out AccessLevel level) || !Enum.IsDefined(level))
        {
            return Results.BadRequest();
        }

        // Set first: a request to key that comes in between is then refused.
        clients.SetLevel(address, level);
        if (level != AccessLevel.Full)
        {
            transmit.StopFor(address, "this computer may no longer transmit");
        }

        loggers.CreateLogger("ScuLan101.Dashboard").LogInformation("{Computer} set to {Level}", clients.NameOf(address), level);
        return Results.Ok();
    }

    private static IResult Restart(HttpContext context, TransmitControl transmit, IHostApplicationLifetime lifetime,
        ILoggerFactory loggers)
    {
        if (!IsService)
        {
            return Problem("the server wasn't started as a service, so it wouldn't come back");
        }

        if (!transmit.TryLockWhileIdle("a restart"))
        {
            return Problem("the radio is transmitting");
        }

        loggers.CreateLogger("ScuLan101.Dashboard").LogInformation("Restart requested by {Address}", Address(context));
        context.Response.OnCompleted(() =>
        {
            lifetime.StopApplication();
            return Task.CompletedTask;
        });
        return Results.Ok();
    }

    private static async Task<IResult> ShutDownAsync(HttpContext context, TransmitControl transmit, PiStatus pi,
        ILoggerFactory loggers)
    {
        if (!pi.CanShutDown)
        {
            return Problem("the Pi doesn't allow this yet: run tools/allow-shutdown.sh on it once");
        }

        if (!transmit.TryLockWhileIdle("a shutdown"))
        {
            return Problem("the radio is transmitting");
        }

        loggers.CreateLogger("ScuLan101.Dashboard").LogInformation("Pi shutdown requested by {Address}", Address(context));
        return await PiStatus.ShutDownAsync() is string problem ? Problem(problem) : Results.Ok();
    }

    private static Account? Who(HttpContext context)
    {
        return context.RequestServices.GetRequiredService<Accounts>().Who(context.Request.Cookies[Cookie]);
    }

    private static IResult Answer(HttpContext context, string? token, string? problem)
    {
        if (token is null)
        {
            return Results.Text(problem, statusCode: StatusCodes.Status403Forbidden);
        }

        context.Response.Cookies.Append(Cookie, token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict });
        return Results.Ok();
    }

    private static IResult Problem(string reason)
    {
        return Results.Text(reason, statusCode: StatusCodes.Status409Conflict);
    }

    private static IPAddress Address(HttpContext context)
    {
        return context.Connection.RemoteIpAddress ?? IPAddress.None;
    }

    /// <summary>The start of the commit it was built from.</summary>
    private static string Version()
    {
        string full = typeof(Dashboard).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        int plus = full.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? "unknown" : full[(plus + 1)..Math.Min(full.Length, plus + 8)];
    }

    internal static IResult ShowPage(HttpContext context, string html)
    {
        context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        context.Response.Headers.CacheControl = "no-cache";
        return Results.Content(html, "text/html; charset=utf-8");
    }

    internal static string ReadPage(string name)
    {
        using Stream stream = typeof(Dashboard).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is missing from the build");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
