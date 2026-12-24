using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace SapProject.Services;

public class SapCsrfDelegatingHandler : DelegatingHandler
{
    private readonly IConfiguration _configuration;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _csrfToken;
    private readonly List<string> _cookies = [];

    public SapCsrfDelegatingHandler(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        AttachBasicAuth(request);

        var isMutating = request.Method == HttpMethod.Post
                         || request.Method == HttpMethod.Put
                         || request.Method == HttpMethod.Patch
                         || request.Method == HttpMethod.Delete;

        if (!isMutating)
        {
            return await base.SendAsync(request, cancellationToken);
        }

        await EnsureCsrfTokenAsync(request.RequestUri!, cancellationToken);
        AttachCsrfAndCookies(request);

        var response = await base.SendAsync(request, cancellationToken);

        // If SAP Gateway rejected stale CSRF token with 403, refresh once and retry
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            response.Dispose();
            await RefreshCsrfTokenAsync(request.RequestUri!, cancellationToken);

            var retryRequest = await CloneRequestAsync(request, cancellationToken);
            AttachBasicAuth(retryRequest);
            AttachCsrfAndCookies(retryRequest);
            response = await base.SendAsync(retryRequest, cancellationToken);
        }

        return response;
    }

    private void AttachBasicAuth(HttpRequestMessage request)
    {
        var user = _configuration["SapGateway:Username"] ?? "sap_integ";
        var pass = _configuration["SapGateway:Password"] ?? "SapFlow2026!";
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
    }

    private void AttachCsrfAndCookies(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_csrfToken))
        {
            request.Headers.Remove("X-CSRF-Token");
            request.Headers.Add("X-CSRF-Token", _csrfToken);
        }

        if (_cookies.Count > 0)
        {
            request.Headers.Remove("Cookie");
            request.Headers.Add("Cookie", string.Join("; ", _cookies));
        }
    }

    private async Task EnsureCsrfTokenAsync(Uri targetUri, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_csrfToken) && _cookies.Count > 0)
            return;

        await RefreshCsrfTokenAsync(targetUri, ct);
    }

    private async Task RefreshCsrfTokenAsync(Uri targetUri, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            var baseUri = $"{targetUri.Scheme}://{targetUri.Authority}";
            var fetchUri = new Uri($"{baseUri}/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder?$top=1");

            using var fetchReq = new HttpRequestMessage(HttpMethod.Get, fetchUri);
            AttachBasicAuth(fetchReq);
            fetchReq.Headers.Add("X-CSRF-Token", "Fetch");

            using var fetchRes = await base.SendAsync(fetchReq, ct);
            fetchRes.EnsureSuccessStatusCode();

            if (fetchRes.Headers.TryGetValues("X-CSRF-Token", out var tokens))
            {
                _csrfToken = tokens.FirstOrDefault();
            }

            if (fetchRes.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                _cookies.Clear();
                foreach (var sc in setCookies)
                {
                    var cookiePair = sc.Split(';', 2)[0].Trim();
                    if (!string.IsNullOrWhiteSpace(cookiePair))
                        _cookies.Add(cookiePair);
                }
            }
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static async Task<HttpRequestMessage> CloneRequestAsync(HttpRequestMessage original, CancellationToken ct)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri);
        if (original.Content is not null)
        {
            var bytes = await original.Content.ReadAsByteArrayAsync(ct);
            var content = new ByteArrayContent(bytes);
            if (original.Content.Headers.ContentType is not null)
                content.Headers.ContentType = original.Content.Headers.ContentType;
            clone.Content = content;
        }
        return clone;
    }
}

