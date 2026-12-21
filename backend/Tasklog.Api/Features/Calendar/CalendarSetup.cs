namespace Tasklog.Api.Features.Calendar;

public static class CalendarSetup
{
    /// <summary>Google Calendar. Off unless Google__ClientId is set (see README → Google Calendar).</summary>
    public static IServiceCollection AddGoogleCalendar(this IServiceCollection services)
    {
        // Read lazily, like the rest of the configuration, so tests can override it.
        services.AddSingleton(sp => GoogleCalendarSettings.FromConfiguration(sp.GetRequiredService<IConfiguration>()));

        // RemoveAllLoggers: tokens travel in these requests; nothing about them is logged.
        services.AddHttpClient<IGoogleCalendarClient, GoogleCalendarClient>(c => c.Timeout = TimeSpan.FromSeconds(15))
            .RemoveAllLoggers();

        services.AddSingleton<CalendarAccess>();
        services.AddSingleton<CalendarOAuthState>();
        return services;
    }
}
