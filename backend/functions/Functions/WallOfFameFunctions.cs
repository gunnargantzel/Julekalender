using System.Net;
using System.Text;
using Julekalender.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Julekalender.Functions.Functions;

public sealed class WallOfFameFunctions
{
    private readonly ICalendarStore _store;
    private readonly IConfiguration _config;
    private readonly ILogger<WallOfFameFunctions> _logger;

    public WallOfFameFunctions(
        ICalendarStore store,
        IConfiguration config,
        ILogger<WallOfFameFunctions> logger)
    {
        _store = store;
        _config = config;
        _logger = logger;
    }

    [Function("WallOfFameList")]
    public async Task<IActionResult> List(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "wall-of-fame")] HttpRequest req)
    {
        if (!IsKeyValid(req))
        {
            return new UnauthorizedObjectResult(new { error = "Ugyldig nøkkel." });
        }

        var baseUrl = PublicBaseUrl(req);
        var key = req.Query["k"].ToString();
        var entries = await _store.GetWallOfFameAsync();
        var payload = entries.Select(w => new
        {
            id = w.Id,
            door = w.Door,
            prizeName = w.PrizeName,
            wonAt = w.WonAt,
            imageUrl = $"{baseUrl}/api/wof-selfie/{w.Id}?k={Uri.EscapeDataString(key)}"
        });
        return new OkObjectResult(payload);
    }

    [Function("WallOfFameSelfie")]
    public async Task<IActionResult> Selfie(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "wof-selfie/{id}")] HttpRequest req,
        string id)
    {
        if (!IsKeyValid(req))
        {
            return new UnauthorizedObjectResult(new { error = "Ugyldig nøkkel." });
        }

        if (!Guid.TryParse(id, out var winningId))
        {
            return new BadRequestObjectResult(new { error = "Ugyldig id." });
        }

        var content = await _store.GetSelfieContentAsync(winningId);
        if (content is null)
        {
            return new NotFoundObjectResult(new { error = "Selfie ikke funnet." });
        }

        var (bytes, contentType) = content.Value;
        if (string.IsNullOrWhiteSpace(contentType)
            || contentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            contentType = "image/jpeg";
        }

        return new FileContentResult(bytes, contentType);
    }

    [Function("WallOfFameHtml")]
    public Task<IActionResult> Html(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "wall-of-fame/page")] HttpRequest req)
        => RenderHtmlAsync(req);

    // Legacy alias — same page (kept so old mail links still resolve after SW fix).
    [Function("WallOfFameHtmlAlias")]
    public Task<IActionResult> HtmlAlias(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "wall-of-fame.html")] HttpRequest req)
        => RenderHtmlAsync(req);

    private async Task<IActionResult> RenderHtmlAsync(HttpRequest req)
    {
        if (!IsKeyValid(req))
        {
            return new ContentResult
            {
                StatusCode = (int)HttpStatusCode.Unauthorized,
                ContentType = "text/plain; charset=utf-8",
                Content = "Ugyldig nøkkel."
            };
        }

        var baseUrl = PublicBaseUrl(req);
        var key = req.Query["k"].ToString();
        var entries = await _store.GetWallOfFameAsync();
        var sb = new StringBuilder();
        sb.Append("""
            <!DOCTYPE html>
            <html lang="nb">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>Julekalender Wall of Fame</title>
              <style>
                body { margin: 0; font-family: Segoe UI, Arial, sans-serif; background: #111; color: #eee; }
                h1 { color: #e8a598; margin: 24px 16px 8px; }
                p { color: #bbb; margin: 0 16px 24px; }
                .grid { display: flex; flex-wrap: wrap; gap: 16px; padding: 0 16px 32px; }
                .card { width: 220px; text-align: center; background: #1c1c1c; border-radius: 12px; padding: 12px; }
                .card img { width: 200px; height: 200px; object-fit: cover; border-radius: 12px; display: block; margin: 0 auto 8px; }
                .card strong { font-size: 14px; }
                .card span { color: #999; font-size: 12px; }
              </style>
            </head>
            <body>
            """);
        sb.Append($"<h1>Wall of Fame</h1><p>Vinnere med selfie så langt ({entries.Count} stk).</p><div class=\"grid\">");
        foreach (var w in entries)
        {
            var img = $"{baseUrl}/api/wof-selfie/{w.Id}?k={Uri.EscapeDataString(key)}";
            var won = w.WonAt.ToOffset(TimeSpan.FromHours(1)).ToString("dd.MM.yyyy HH:mm");
            sb.Append("<div class=\"card\">")
              .Append($"<img src=\"{img}\" alt=\"{System.Net.WebUtility.HtmlEncode(w.PrizeName)}\" />")
              .Append($"<strong>{System.Net.WebUtility.HtmlEncode(w.PrizeName)}</strong><br/>")
              .Append($"<span>{won}</span></div>");
        }

        sb.Append("</div></body></html>");
        return new ContentResult
        {
            StatusCode = (int)HttpStatusCode.OK,
            ContentType = "text/html; charset=utf-8",
            Content = sb.ToString()
        };
    }

    private bool IsKeyValid(HttpRequest req)
    {
        var expected = _config["WallOfFame:Key"] ?? _config["WallOfFame__Key"];
        if (string.IsNullOrWhiteSpace(expected))
        {
            _logger.LogWarning("WallOfFame:Key is not configured.");
            return false;
        }

        var provided = req.Query["k"].ToString();
        return string.Equals(provided, expected, StringComparison.Ordinal);
    }

    private string PublicBaseUrl(HttpRequest req)
    {
        var configured = _config["WallOfFame:PublicBaseUrl"] ?? _config["WallOfFame__PublicBaseUrl"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.TrimEnd('/');
        }

        // Prefer SWA / custom host forwarded by proxy when present.
        if (req.Headers.TryGetValue("X-Forwarded-Host", out var host) && !string.IsNullOrWhiteSpace(host))
        {
            var proto = req.Headers.TryGetValue("X-Forwarded-Proto", out var p) && !string.IsNullOrWhiteSpace(p)
                ? p.ToString()
                : "https";
            return $"{proto}://{host}";
        }

        return $"{req.Scheme}://{req.Host.Value}";
    }
}
