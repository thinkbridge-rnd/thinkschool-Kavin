using Microsoft.Extensions.DependencyInjection;

namespace KeyGate.Usage;

public static class UsageModule
{
    public static IServiceCollection AddUsageModule(this IServiceCollection services)
    {
        // Registrations are added with the first real feature of this module.
        return services;
    }
}
