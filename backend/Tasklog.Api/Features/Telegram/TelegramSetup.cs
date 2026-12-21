namespace Tasklog.Api.Features.Telegram;

public static class TelegramSetup
{
    public static IServiceCollection AddTelegramBot(this IServiceCollection services)
    {
        // Read lazily, like the rest of the configuration, so tests can override it.
        services.AddSingleton(sp => TelegramSettings.FromConfiguration(sp.GetRequiredService<IConfiguration>()));

        // RemoveAllLoggers: the token is in the URL path, which HttpClient's
        // logging would write out in full.
        services.AddHttpClient<ITelegramClient, TelegramClient>(c =>
            {
                c.BaseAddress = new Uri(TelegramClient.BaseAddress);
                c.Timeout = TimeSpan.FromSeconds(15);
            })
            .RemoveAllLoggers();

        services.AddScoped<TelegramBot>();
        services.AddHostedService<TelegramStartup>();
        services.AddHostedService<BotScheduler>();
        return services;
    }
}

/// <summary>
/// At startup: reports configuration problems and points Telegram at this
/// app's webhook. Does nothing when the bot is off. A failure is only logged;
/// the app keeps running either way.
/// </summary>
public sealed class TelegramStartup(TelegramSettings settings, ITelegramClient telegram, ILogger<TelegramStartup> log)
    : BackgroundService
{
    public static readonly IReadOnlyList<string> AllowedUpdates = ["message", "callback_query"];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        foreach (var warning in settings.Warnings) log.LogWarning("Telegram bot: {Warning}", warning);

        if (!settings.IsConfigured) return;

        if (!settings.IsEnabled)
        {
            foreach (var problem in settings.Problems) log.LogWarning("Telegram bot is off: {Problem}", problem);
            return;
        }

        try
        {
            await telegram.SetWebhookAsync(settings.WebhookUrl, settings.WebhookSecret, AllowedUpdates, ct);
            log.LogInformation("Telegram webhook set");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only the type and Telegram's description: the exception never holds the token.
            log.LogWarning("Telegram setWebhook failed: {Error}", ex.Message);
        }
    }
}
