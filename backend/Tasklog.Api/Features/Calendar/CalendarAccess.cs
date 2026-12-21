using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Features.Calendar;

/// <summary>
/// The connection to Google, kept in memory: the refresh token (read from the
/// database once, at the first need), the access token (renewed 60 seconds
/// before it runs out) and the last sync time and error. In memory so that the
/// conflict check every 20 minutes needs no database at all.
///
/// When Google says the refresh token is no longer valid (invalid_grant), the
/// token is deleted, the error is stored and the user hears it on Telegram
/// once.
/// </summary>
public sealed class CalendarAccess(
    GoogleCalendarSettings settings,
    IServiceScopeFactory scopes,
    IDataProtectionProvider protection,
    TimeProvider clock,
    ILogger<CalendarAccess> log)
{
    public const string TokenPurpose = "Tasklog.GoogleCalendar.Token";
    public const string RevokedError = "Google bağlantını ləğv edib (invalid_grant)";

    private static readonly TimeSpan RenewBefore = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _loaded;
    private string? _refreshToken;
    private string? _accessToken;
    private DateTime _accessExpiresUtc;

    public DateTime? LastSyncAt { get; private set; }
    public string? LastError { get; private set; }

    public bool IsEnabled => settings.IsEnabled;

    private IDataProtector Protector => protection.CreateProtector(TokenPurpose);

    public string Protect(string refreshToken) => Protector.Protect(refreshToken);

    /// <summary>Throws CryptographicException when the keys changed.</summary>
    public string Unprotect(string protectedToken) => Protector.Unprotect(protectedToken);

    public async Task<bool> IsConnectedAsync(CancellationToken ct)
    {
        if (!settings.IsEnabled) return false;
        await _gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            return _refreshToken is not null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A valid access token, or null when not connected (or the connection
    /// has just broken: handled here). Other Google failures are thrown.
    /// </summary>
    public async Task<string?> GetAccessTokenAsync(CancellationToken ct)
    {
        if (!settings.IsEnabled) return null;
        await _gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            if (_refreshToken is null) return null;

            var now = clock.GetUtcNow().UtcDateTime;
            if (_accessToken is not null && now < _accessExpiresUtc - RenewBefore) return _accessToken;

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var tokens = await scope.ServiceProvider.GetRequiredService<IGoogleCalendarClient>().RefreshAsync(_refreshToken, ct);
                _accessToken = tokens.AccessToken;
                _accessExpiresUtc = now.AddSeconds(tokens.ExpiresInSeconds);
                return _accessToken;
            }
            catch (GoogleApiException ex) when (ex.IsInvalidGrant)
            {
                _refreshToken = null;
                _accessToken = null;
                LastError = RevokedError;
                await ForgetRevokedTokenAsync(ct);
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>For tests: forget what was read, as after a restart.</summary>
    internal void ForgetLoaded()
    {
        _loaded = false;
        _accessToken = null;
    }

    /// <summary>An API call answered 401: the cached access token is no good, get a new one next time.</summary>
    public void DropAccessToken() => _accessToken = null;

    /// <summary>After a new consent (the token is already saved).</summary>
    public void Connected(string refreshToken, string accessToken, int expiresInSeconds)
    {
        _refreshToken = refreshToken;
        _accessToken = accessToken;
        _accessExpiresUtc = clock.GetUtcNow().UtcDateTime.AddSeconds(expiresInSeconds);
        LastError = null;
        _loaded = true;
    }

    /// <summary>After a disconnect (the token is already deleted).</summary>
    public void Disconnected()
    {
        _refreshToken = null;
        _accessToken = null;
        LastError = null;
        _loaded = true;
    }

    public void RecordSuccess() { LastSyncAt = clock.GetUtcNow().UtcDateTime; LastError = null; }

    public void RecordFailure(Exception ex) => LastError = Describe(ex);

    /// <summary>Copies the in-memory status to the row; the caller saves it with its own changes.</summary>
    public void CopyStatusTo(CalendarConnection row)
    {
        if (LastSyncAt is { } at && (row.LastSyncAt is null || at > row.LastSyncAt)) row.LastSyncAt = at;
        row.LastError = LastError;
    }

    /// <summary>Short and plain, for LastError: never a token, a URL or a meeting title.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        GoogleApiException g => g.Message,
        TaskCanceledException or TimeoutException => "Google cavab vermədi (timeout)",
        HttpRequestException => "Google-a qoşulmaq alınmadı",
        _ => "Gözlənilməz xəta: " + ex.GetType().Name
    };

    // ------------------------------------------------------------ inside the gate

    private async Task LoadAsync(CancellationToken ct)
    {
        if (_loaded) return;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.CalendarConnections.AsNoTracking().SingleAsync(c => c.Id == CalendarConnection.SingletonId, ct);

        LastSyncAt = row.LastSyncAt;
        LastError = row.LastError;
        _refreshToken = null;
        if (row.ProtectedRefreshToken is { } stored)
        {
            try
            {
                _refreshToken = Protector.Unprotect(stored);
            }
            catch (CryptographicException)
            {
                // The keys changed (e.g. a new database): the token cannot be read, so connect again.
                log.LogWarning("Google Calendar: the stored token cannot be decrypted; connect again");
                LastError = "Saxlanmış token oxunmadı, yenidən qoş";
            }
        }

        _loaded = true;
    }

    /// <summary>Deletes the dead token, stores the error and tells the user once. Never throws.</summary>
    private async Task ForgetRevokedTokenAsync(CancellationToken ct)
    {
        log.LogWarning("Google Calendar: the refresh token was revoked; the connection is closed");
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.CalendarConnections.SingleAsync(c => c.Id == CalendarConnection.SingletonId, ct);
            row.ProtectedRefreshToken = null;
            row.LastError = RevokedError;

            if (row.LastErrorNotifiedAt is null && await TellAsync(scope.ServiceProvider, db,
                    $"⚠️ Google Calendar bağlantısı kəsildi, yenidən qoş: {BotTexts.Escape(settings.ConnectUrl)}", ct))
                row.LastErrorNotifiedAt = clock.GetUtcNow().UtcDateTime;

            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Google Calendar: could not record the closed connection");
        }
    }

    /// <summary>A message to the linked Telegram chat, if the bot is on. True when it went out.</summary>
    public static async Task<bool> TellAsync(IServiceProvider services, AppDbContext db, string html, CancellationToken ct)
    {
        if (!services.GetRequiredService<TelegramSettings>().IsEnabled) return false;
        var chatId = await db.BotStates.Where(b => b.Id == BotState.SingletonId).Select(b => b.LinkedChatId).SingleAsync(ct);
        if (chatId is null) return false;

        try
        {
            await services.GetRequiredService<ITelegramClient>().SendMessageAsync(chatId.Value, html, null, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.GetRequiredService<ILogger<CalendarAccess>>().LogWarning("Google Calendar: Telegram message failed: {Error}", ex.Message);
            return false;
        }
    }
}
