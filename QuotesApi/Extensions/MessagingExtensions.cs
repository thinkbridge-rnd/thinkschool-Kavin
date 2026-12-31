using Azure.Identity;
using Azure.Messaging.ServiceBus;
using QuotesApi.Messaging;
using QuotesApi.Messaging.Outbox;

namespace QuotesApi.Extensions;

public static class MessagingExtensions
{
    public const string TopicName = "quote-events";

    // Off by default, so local runs and CI need no broker and no Azure credentials.
    // ConnectionString is for the local emulator (keep it in User Secrets);
    // FullyQualifiedNamespace with DefaultAzureCredential is for Azure.
    public static IServiceCollection AddQuoteMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("Messaging:Enabled"))
        {
            services.AddSingleton<IQuoteEventPublisher, NoOpQuoteEventPublisher>();
            services.AddSingleton(new OutboxWriteSetting(false));
            return services;
        }

        var connectionString = configuration["Messaging:ConnectionString"];
        var fullyQualifiedNamespace = configuration["Messaging:FullyQualifiedNamespace"];
        if (string.IsNullOrWhiteSpace(connectionString) && string.IsNullOrWhiteSpace(fullyQualifiedNamespace))
            throw new InvalidOperationException(
                "Messaging is enabled: set Messaging:ConnectionString or Messaging:FullyQualifiedNamespace.");

        // Checked here, at startup: otherwise a bad value surfaces on the first quote creation.
        if (string.IsNullOrWhiteSpace(connectionString))
            ValidateNamespace(fullyQualifiedNamespace!);
        else
            ValidateConnectionString(connectionString);

        // One client and sender per process; the container disposes them.
        services.AddSingleton(_ => string.IsNullOrWhiteSpace(connectionString)
            ? new ServiceBusClient(fullyQualifiedNamespace, new DefaultAzureCredential())
            : new ServiceBusClient(connectionString));
        services.AddSingleton(provider => provider.GetRequiredService<ServiceBusClient>().CreateSender(TopicName));
        services.AddSingleton<IQuoteEventPublisher, ServiceBusQuoteEventPublisher>();

        // Consumers. Handlers and the processor are scoped, like the DbContext they use.
        services.AddOptions<ConsumerOptions>()
            .Bind(configuration.GetSection(ConsumerOptions.SectionName))
            .Validate(o => o.IsValid(),
                "Messaging:Consumers is invalid: ProcessorCountPerSubscription 1-10, MaxConcurrentCalls 1-32, " +
                "ProcessingTimeout above zero and below MaxAutoLockRenewalDuration (at most 1 hour).")
            .ValidateOnStart();
        services.AddScoped<AuditLogHandler>();
        services.AddScoped<AuthorQuoteCountHandler>();
        services.AddScoped<IdempotentMessageProcessor>();
        services.AddSingleton<MessageSettlement>();
        services.AddHostedService<QuoteEventConsumer>();

        // Day 20: the relay that publishes what quote creation saved in the outbox. Rows are
        // written only while messaging is enabled (OutboxWriteSetting), so the relay and the
        // writer are always on together.
        services.AddOptions<OutboxOptions>()
            .Bind(configuration.GetSection(OutboxOptions.SectionName))
            .Validate(o => o.IsValid(),
                "Messaging:Outbox is invalid: BatchSize 1-500, PollInterval, PublishTimeout and RetryDelay above " +
                "zero, LeaseDuration above PublishTimeout, MaxRetryDelay between RetryDelay and 1 day.")
            .ValidateOnStart();
        services.AddSingleton(new OutboxWriteSetting(true));
        services.AddScoped<OutboxProcessor>();
        services.AddHostedService<OutboxRelay>();
        return services;
    }

    // Messages never repeat the value: it may hold an access key.
    private static void ValidateConnectionString(string connectionString)
    {
        const string Invalid = "Messaging:ConnectionString is not a valid Service Bus connection string.";
        ServiceBusConnectionStringProperties properties;
        try
        {
            properties = ServiceBusConnectionStringProperties.Parse(connectionString);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            throw new InvalidOperationException(Invalid);
        }

        var hasKey = !string.IsNullOrWhiteSpace(properties.SharedAccessKeyName) &&
                     !string.IsNullOrWhiteSpace(properties.SharedAccessKey);
        if (properties.Endpoint is null || (!hasKey && string.IsNullOrWhiteSpace(properties.SharedAccessSignature)))
            throw new InvalidOperationException(Invalid);

        // CreateSender rejects a connection string that names a different entity.
        if (!string.IsNullOrEmpty(properties.EntityPath) && properties.EntityPath != TopicName)
            throw new InvalidOperationException(
                $"Messaging:ConnectionString must not name an entity other than '{TopicName}'.");
    }

    private static void ValidateNamespace(string fullyQualifiedNamespace)
    {
        if (Uri.CheckHostName(fullyQualifiedNamespace) != UriHostNameType.Dns || !fullyQualifiedNamespace.Contains('.'))
            throw new InvalidOperationException(
                "Messaging:FullyQualifiedNamespace must be a host name such as <name>.servicebus.windows.net.");
    }
}
