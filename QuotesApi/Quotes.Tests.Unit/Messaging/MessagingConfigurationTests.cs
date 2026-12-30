using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using QuotesApi.Extensions;
using QuotesApi.Messaging;
using Xunit;

namespace Quotes.Tests.Unit.Messaging;

public sealed class MessagingConfigurationTests
{
    // Not a real key: only the shape is validated, and nothing connects.
    private const string ValidConnectionString =
        "Endpoint=sb://localhost;SharedAccessKeyName=test;SharedAccessKey=not-a-real-key;UseDevelopmentEmulator=true;";

    private static IServiceCollection Register(params (string Key, string Value)[] settings) =>
        new ServiceCollection().AddQuoteMessaging(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build());

    private static Type? PublisherType(IServiceCollection services) =>
        services.Last(d => d.ServiceType == typeof(IQuoteEventPublisher)).ImplementationType;

    [Fact]
    public void AddQuoteMessaging_Disabled_UsesNoOpAndIgnoresOtherSettings()
    {
        var services = Register(("Messaging:ConnectionString", "garbage"));

        PublisherType(services).Should().Be<NoOpQuoteEventPublisher>();
    }

    [Theory]
    [InlineData("Messaging:ConnectionString", ValidConnectionString)]
    [InlineData("Messaging:FullyQualifiedNamespace", "example.servicebus.windows.net")]
    public void AddQuoteMessaging_EnabledWithValidSettings_UsesServiceBus(string key, string value)
    {
        var services = Register(("Messaging:Enabled", "true"), (key, value));

        PublisherType(services).Should().Be<ServiceBusQuoteEventPublisher>();
    }

    [Theory]
    [InlineData("Messaging:ConnectionString", "")]
    [InlineData("Messaging:ConnectionString", "garbage-secret")]
    [InlineData("Messaging:ConnectionString", "Endpoint=sb://localhost;")]
    [InlineData("Messaging:ConnectionString", ValidConnectionString + "EntityPath=other-secret")]
    [InlineData("Messaging:FullyQualifiedNamespace", "sb://secret.servicebus.windows.net/")]
    [InlineData("Messaging:FullyQualifiedNamespace", "secret")]
    public void AddQuoteMessaging_EnabledWithBadSettings_FailsAtStartupWithoutEchoingThem(string key, string value)
    {
        var act = () => Register(("Messaging:Enabled", "true"), (key, value));

        act.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().NotContain("secret").And.NotContain("not-a-real-key");
    }

    [Fact]
    public void AddQuoteMessaging_Enabled_RegistersTheOutboxRelay()
    {
        var services = Register(("Messaging:Enabled", "true"), ("Messaging:ConnectionString", ValidConnectionString));

        services.Should().Contain(d => d.ServiceType == typeof(IHostedService) &&
                                       d.ImplementationType == typeof(QuotesApi.Messaging.Outbox.OutboxRelay));
    }

    [Fact]
    public void AddQuoteMessaging_Disabled_DoesNotWriteOutboxRows()
    {
        Register().Last(d => d.ServiceType == typeof(QuotesApi.Messaging.Outbox.OutboxWriteSetting))
            .ImplementationInstance.Should().Be(new QuotesApi.Messaging.Outbox.OutboxWriteSetting(false));
    }

    [Fact]
    public void AddQuoteMessaging_Enabled_WritesOutboxRows()
    {
        Register(("Messaging:Enabled", "true"), ("Messaging:ConnectionString", ValidConnectionString))
            .Last(d => d.ServiceType == typeof(QuotesApi.Messaging.Outbox.OutboxWriteSetting))
            .ImplementationInstance.Should().Be(new QuotesApi.Messaging.Outbox.OutboxWriteSetting(true));
    }

    [Fact]
    public void AddQuoteMessaging_Disabled_RegistersNoOutboxRelay()
    {
        var services = Register();

        services.Should().NotContain(d => d.ImplementationType == typeof(QuotesApi.Messaging.Outbox.OutboxRelay));
    }

    [Fact]
    public void AddQuoteMessaging_Disabled_RegistersNoConsumer()
    {
        var services = Register();

        services.Should().NotContain(d => d.ImplementationType == typeof(QuoteEventConsumer));
        services.Should().NotContain(d => d.ServiceType == typeof(IdempotentMessageProcessor));
    }

    [Fact]
    public async Task AddQuoteMessaging_Enabled_ResolvesScopedConsumerServicesAndFourProcessors()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:Enabled"] = "true",
            ["Messaging:ConnectionString"] = ValidConnectionString
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(configuration).AddQuoteMessaging(configuration);
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        using (var first = provider.CreateScope())
        using (var second = provider.CreateScope())
        {
            first.ServiceProvider.GetRequiredService<AuditLogHandler>().Should()
                .NotBeSameAs(second.ServiceProvider.GetRequiredService<AuditLogHandler>());
            first.ServiceProvider.GetRequiredService<AuthorQuoteCountHandler>();
            first.ServiceProvider.GetRequiredService<IdempotentMessageProcessor>();
        }

        var consumer = provider.GetServices<IHostedService>().OfType<QuoteEventConsumer>().Single();
        consumer.CreateProcessors(); // creates, does not connect

        consumer.ProcessorIds.Should().Equal("audit-1", "audit-2", "notify-1", "notify-2");
    }

    [Theory]
    [InlineData("ProcessorCountPerSubscription", "0")]
    [InlineData("ProcessorCountPerSubscription", "11")]
    [InlineData("MaxConcurrentCalls", "0")]
    [InlineData("ProcessingTimeout", "00:00:00")]
    [InlineData("ProcessingTimeout", "00:10:00")]
    public async Task ConsumerOptions_Invalid_FailStartupValidation(string key, string value)
    {
        var services = Register(
            ("Messaging:Enabled", "true"),
            ("Messaging:ConnectionString", ValidConnectionString),
            ($"Messaging:Consumers:{key}", value));
        await using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [InlineData("MaxRetryDelay", "1.00:00:01")] // above the one-day ceiling
    [InlineData("MaxRetryDelay", "00:00:01")] // below the default RetryDelay of 5 s
    [InlineData("RetryDelay", "00:00:00")] // would retry on every pass
    [InlineData("RetryDelay", "00:10:00")] // above the default MaxRetryDelay of 5 min
    [InlineData("BatchSize", "0")]
    public void OutboxOptions_Invalid_FailStartupValidationWithAClearMessage(string key, string value)
    {
        var services = Register(
            ("Messaging:Enabled", "true"),
            ("Messaging:ConnectionString", ValidConnectionString),
            ($"Messaging:Outbox:{key}", value));
        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain("Messaging:Outbox is invalid");
    }

    [Theory]
    [InlineData(null, null)] // the defaults
    [InlineData("MaxRetryDelay", "1.00:00:00")] // exactly the ceiling
    [InlineData("MaxRetryDelay", "00:00:05")] // exactly RetryDelay
    public void OutboxOptions_Valid_PassStartupValidation(string? key, string? value)
    {
        var settings = new List<(string, string)>
        {
            ("Messaging:Enabled", "true"), ("Messaging:ConnectionString", ValidConnectionString)
        };
        if (key is not null)
            settings.Add(($"Messaging:Outbox:{key}", value!));
        using var provider = Register(settings.ToArray()).BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
    }
}
