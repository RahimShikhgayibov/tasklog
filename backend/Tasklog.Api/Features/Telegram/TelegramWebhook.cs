using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tasklog.Api.Features.Telegram;

public static class TelegramWebhook
{
    public const string Path = "/api/telegram/webhook";
    public const string SecretHeader = "X-Telegram-Bot-Api-Secret-Token";

    /// <summary>
    /// POST /api/telegram/webhook — Telegram calls it with every update.
    /// No login cookie here: Telegram proves itself with the secret it was
    /// given in setWebhook, sent back in <see cref="SecretHeader"/>.
    /// </summary>
    public static RouteGroupBuilder MapTelegramEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/telegram/webhook", Receive)
            .AllowAnonymous()
            .ExcludeFromDescription();
        return api;
    }

    private static async Task<IResult> Receive(HttpRequest request, TelegramSettings settings, IServiceProvider services)
    {
        // Bot off: behave as if the endpoint did not exist.
        if (!settings.IsEnabled) return Results.NotFound();

        if (!SecretMatches(request.Headers[SecretHeader].ToString(), settings.WebhookSecret))
            return Results.Unauthorized();

        TgUpdate? update;
        try
        {
            update = await JsonSerializer.DeserializeAsync<TgUpdate>(request.Body, TelegramJson.Options, request.HttpContext.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (update is null) return Results.BadRequest();

        // Not RequestAborted: if Telegram gives up waiting (the free instance
        // was asleep), the update is already claimed, so finishing it is the
        // only way it gets done at all.
        await services.GetRequiredService<TelegramBot>().HandleAsync(update, CancellationToken.None);

        // 200 even for ignored updates: anything else makes Telegram resend them.
        return Results.Ok();
    }

    /// <summary>Constant-time comparison, so the secret cannot be guessed byte by byte from response times.</summary>
    internal static bool SecretMatches(string received, string expected) =>
        received.Length > 0 &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(received), Encoding.UTF8.GetBytes(expected));
}
