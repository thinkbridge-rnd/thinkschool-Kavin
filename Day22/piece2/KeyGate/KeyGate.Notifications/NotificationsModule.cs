using Microsoft.Extensions.DependencyInjection;

namespace KeyGate.Notifications;

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services)
    {
        // Registrations are added with the first real feature of this module.
        return services;
    }
}
