using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Tasklog.Api.Features.Calendar;

/// <summary>
/// The OAuth "state": a time stamp and a random nonce, encrypted and signed
/// with Data Protection. Only a logged-in user can get one (from /connect),
/// and it is good for 10 minutes, so a forged or replayed old callback is
/// refused.
/// </summary>
public sealed class CalendarOAuthState(IDataProtectionProvider protection, TimeProvider clock)
{
    public const string Purpose = "Tasklog.GoogleCalendar.State";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private IDataProtector Protector => protection.CreateProtector(Purpose);

    public string Create()
    {
        var issued = clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));
        return Protector.Protect($"{issued}.{nonce}");
    }

    public bool IsValid(string? state)
    {
        if (string.IsNullOrEmpty(state)) return false;

        string payload;
        try
        {
            payload = Protector.Unprotect(state);
        }
        catch (CryptographicException)
        {
            return false; // forged, damaged, or from another purpose
        }

        var dot = payload.IndexOf('.');
        if (dot <= 0 || !long.TryParse(payload[..dot], NumberStyles.None, CultureInfo.InvariantCulture, out var issuedMs))
            return false;

        var age = clock.GetUtcNow() - DateTimeOffset.FromUnixTimeMilliseconds(issuedMs);
        return age >= TimeSpan.FromMinutes(-1) && age <= Lifetime; // a minute of clock skew is fine
    }
}
