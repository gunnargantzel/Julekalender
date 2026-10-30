using System.Security.Cryptography;
using Julekalender.Domain;
using Microsoft.AspNetCore.Http;

namespace Julekalender.Functions.Security;

public static class DeviceCookie
{
    public const string DeviceCookieName = "jul_device";
    public const string CsrfCookieName = "jul_csrf";
    public const string CsrfHeaderName = "X-CSRF-Token";

    public static void SetDeviceCookies(HttpResponse response, string deviceToken, bool secure)
    {
        response.Cookies.Append(DeviceCookieName, deviceToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.FromDays(400),
            IsEssential = true
        });

        // URL-safe token avoids encoding mismatches between cookie jar and CSRF header.
        var csrf = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        response.Cookies.Append(CsrfCookieName, csrf, new CookieOptions
        {
            HttpOnly = false,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.FromDays(400),
            IsEssential = true
        });
    }

    public static bool TryGetDeviceToken(HttpRequest request, out string token)
    {
        token = request.Cookies[DeviceCookieName] ?? "";
        return !string.IsNullOrWhiteSpace(token);
    }

    public static bool ValidateCsrf(HttpRequest request)
    {
        var cookie = request.Cookies[CsrfCookieName];
        if (string.IsNullOrEmpty(cookie))
        {
            return false;
        }

        if (!request.Headers.TryGetValue(CsrfHeaderName, out var header) || header.Count == 0)
        {
            return false;
        }

        var cookieBytes = System.Text.Encoding.UTF8.GetBytes(cookie);
        var headerBytes = System.Text.Encoding.UTF8.GetBytes(header.ToString());
        if (cookieBytes.Length != headerBytes.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(cookieBytes, headerBytes);
    }

    public static string HashFromRequest(HttpRequest request)
    {
        if (!TryGetDeviceToken(request, out var token))
        {
            throw new UnauthorizedAccessException("Enhetstoken mangler.");
        }

        return TokenService.HashToken(token);
    }
}
