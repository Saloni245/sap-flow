using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SapMock.Middleware;

public class SapGatewayAuthMiddleware
{
    private const string SessionCookieName = "SAP_SESSIONID";
    private const string CsrfHeaderName = "X-CSRF-Token";
    private static readonly ConcurrentDictionary<string, string> SessionTokens = new();

    private readonly RequestDelegate _next;
    private readonly string _expectedUser;
    private readonly string _expectedPass;

    public SapGatewayAuthMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        _expectedUser = configuration["SapMock:Username"] ?? "sap_integ";
        _expectedPass = configuration["SapMock:Password"] ?? "SapFlow2026!";
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Allow health check without auth
        if (context.Request.Path.StartsWithSegments("/health"))
        {
            await _next(context);
            return;
        }

        if (!ValidateBasicAuth(context.Request))
        {
            context.Response.StatusCode = (int)HttpStatusCode.Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"SAP Gateway\"";
            await context.Response.WriteAsJsonAsync(new
            {
                error = new
                {
                    code = "401",
                    message = new { lang = "en", value = "Unauthorized: invalid SAP Gateway Basic credentials." }
                }
            });
            return;
        }

        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
        {
            if (context.Request.Headers.TryGetValue(CsrfHeaderName, out var fetchHeader) &&
                string.Equals(fetchHeader.ToString(), "Fetch", StringComparison.OrdinalIgnoreCase))
            {
                var sessionId = context.Request.Cookies[SessionCookieName];
                if (string.IsNullOrWhiteSpace(sessionId) || !SessionTokens.TryGetValue(sessionId, out var token))
                {
                    sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                    token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
                    SessionTokens[sessionId] = token;
                }

                context.Response.Cookies.Append(SessionCookieName, sessionId, new CookieOptions
                {
                    HttpOnly = true,
                    Path = "/"
                });
                context.Response.Headers[CsrfHeaderName] = token;
            }
        }
        else if (HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method))
        {
            var sessionId = context.Request.Cookies[SessionCookieName];
            var providedToken = context.Request.Headers[CsrfHeaderName].ToString();

            var valid = !string.IsNullOrWhiteSpace(sessionId)
                        && !string.IsNullOrWhiteSpace(providedToken)
                        && SessionTokens.TryGetValue(sessionId, out var expectedToken)
                        && string.Equals(providedToken, expectedToken, StringComparison.Ordinal);

            if (!valid)
            {
                context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                context.Response.Headers[CsrfHeaderName] = "Required";
                await context.Response.WriteAsJsonAsync(new
                {
                    error = new
                    {
                        code = "403",
                        message = new { lang = "en", value = "CSRF token validation failed" }
                    }
                });
                return;
            }
        }

        await _next(context);
    }

    private bool ValidateBasicAuth(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Authorization", out var authHeader))
            return false;

        var raw = authHeader.ToString();
        if (!raw.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var encoded = raw["Basic ".Length..].Trim();
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            var parts = decoded.Split(':', 2);
            return parts.Length == 2 && parts[0] == _expectedUser && parts[1] == _expectedPass;
        }
        catch
        {
            return false;
        }
    }
}

