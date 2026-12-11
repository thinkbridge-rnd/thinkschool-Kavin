using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Azure.Security.KeyVault.Secrets;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.EntityFrameworkCore;

namespace QuotesApi.Extensions;

// Sends traces, metrics and logs to Application Insights. Off unless
// ApplicationInsights:Enabled is true, so development, tests and CI need no Azure access.
// The connection string is never an ordinary setting. It comes from one of two sources, chosen
// by ApplicationInsights:ConnectionStringSource, and is kept only in AzureMonitorOptions:
//   KeyVault (default): one Key Vault secret, read with the host's managed identity.
//   Environment: the standard APPLICATIONINSIGHTS_CONNECTION_STRING variable, which the
//                container platform fills from a secret reference. Used where no Key Vault
//                exists (the Azure Container Apps deployment in Day5/piece5).
public static class AzureMonitorExtensions
{
    // Deliberately not the "AzureMonitor" section: the distro binds that section to its own
    // options, so a connection string placed there would bypass Key Vault.
    public const string EnabledSetting = "ApplicationInsights:Enabled";
    public const string ConnectionStringSourceSetting = "ApplicationInsights:ConnectionStringSource";
    public const string KeyVaultSource = "KeyVault";
    public const string EnvironmentSource = "Environment";
    public const string EnvironmentConnectionStringSetting = "APPLICATIONINSIGHTS_CONNECTION_STRING";
    public const string KeyVaultUriSetting = "ApplicationInsights:KeyVaultUri";
    public const string SecretNameSetting = "ApplicationInsights:ConnectionStringSecretName";
    public const string SamplingRatioSetting = "ApplicationInsights:SamplingRatio";
    public const string TracesPerSecondSetting = "ApplicationInsights:TracesPerSecond";

    // EF Core's provider name for SQL Server, as the EF Core instrumentation reports it.
    private const string SqlServerEfCoreProvider = "Microsoft.EntityFrameworkCore.SqlServer";

    // Bounded: a missing network or role makes startup fail in seconds, not hang.
    private const int KeyVaultMaxRetries = 2;
    private static readonly TimeSpan KeyVaultNetworkTimeout = TimeSpan.FromSeconds(10);

    // Key Vault secret names: 1-127 ASCII letters, digits and dashes.
    private const int MaxSecretNameLength = 127;

    public static IServiceCollection AddAzureMonitorExport(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        if (!configuration.GetValue<bool>(EnabledSetting))
            return services;

        var settings = ReadSettings(configuration);

        if (settings.Source == KeyVaultSource)
        {
            // A service, so the integration tests can replace it and never call Azure.
            services.AddSingleton(_ => new SecretClient(
                settings.KeyVaultUri!,
                CreateCredential(environment),
                new SecretClientOptions
                {
                    Retry = { MaxRetries = KeyVaultMaxRetries, NetworkTimeout = KeyVaultNetworkTimeout }
                }));
        }

        // Adds the Azure Monitor exporters to the same providers that AddOpenTelemetryTracing
        // and AddSerilogLogging use, plus its own ASP.NET Core, HttpClient and SqlClient
        // instrumentation. The sampler it installs applies to every exporter, Jaeger included.
        services.AddOpenTelemetry().UseAzureMonitor();

        // The distro's SqlClient instrumentation cannot be switched off, so on SQL Server every
        // command would be traced twice: an EF Core span with a SqlClient span inside it. EF
        // Core's spans skip SQL Server while Azure Monitor is on; SQLite (which SqlClient never
        // sees) keeps them. The SqlClient span carries no statement text, so on SQL Server
        // neither Jaeger nor Application Insights then shows the SQL.
        services.Configure<EntityFrameworkInstrumentationOptions>(options =>
            options.Filter = (providerName, _) => providerName != SqlServerEfCoreProvider);

        // Registered after UseAzureMonitor, so these values win over its defaults, over an
        // "AzureMonitor" configuration section and over APPLICATIONINSIGHTS_CONNECTION_STRING.
        // The Key Vault read runs when the telemetry providers are first built, during host
        // startup.
        var azureMonitorOptions = services.AddOptions<AzureMonitorOptions>();
        if (settings.Source == KeyVaultSource)
        {
            azureMonitorOptions.Configure<SecretClient>((options, secrets) =>
                options.ConnectionString = ReadConnectionString(secrets, settings));
        }
        else
        {
            // Read and checked now, so a missing or malformed value stops startup with a clear
            // message instead of silently exporting nothing.
            var connectionString = ReadEnvironmentConnectionString(configuration);
            azureMonitorOptions.Configure(options => options.ConnectionString = connectionString);
        }

        azureMonitorOptions.Configure(options =>
        {
            // TracesPerSecond wins over SamplingRatio when both are set. Null turns the
            // distro's default rate limit (5 traces/s) off, so the ratio alone decides.
            options.SamplingRatio = settings.SamplingRatio;
            options.TracesPerSecond = settings.TracesPerSecond;

            // Not needed here. Live Metrics keeps a second connection open, and offline
            // storage would write unsent telemetry to the user profile on disk.
            options.EnableLiveMetrics = false;
            options.DisableOfflineStorage = true;
        });

        return services;
    }

    // Development: the developer's own `az login`. Anywhere else: the host's system-assigned
    // managed identity. Not DefaultAzureCredential, whose chain would also try environment
    // variables and other sign-ins, so the identity used would depend on the machine.
    private static TokenCredential CreateCredential(IHostEnvironment environment) =>
        environment.IsDevelopment()
            ? new AzureCliCredential()
            : new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);

    // One secret, read by name. Listing the vault (as AddAzureKeyVault does) would need read
    // access to every secret in it; this needs Key Vault Secrets User on this secret only.
    private static string ReadConnectionString(SecretClient secrets, AzureMonitorSettings settings)
    {
        KeyVaultSecret secret;
        try
        {
            // Synchronous on purpose: options callbacks cannot be async, and this is the
            // SDK's own synchronous method, not a block on a Task.
            secret = secrets.GetSecret(settings.SecretName!).Value;
        }
        catch (Exception exception) when (exception is RequestFailedException or AuthenticationFailedException)
        {
            // The inner exception carries Azure's status and error code, never the value.
            throw new InvalidOperationException(
                $"Azure Monitor is enabled, but secret '{settings.SecretName}' could not be read from Key Vault " +
                $"'{settings.KeyVaultUri!.Host}'. Check the sign-in (az login in Development) and the " +
                "Key Vault Secrets User role on that secret.",
                exception);
        }

        // The message never repeats the value. Checked here because the distro's own parser
        // error quotes any segment without "=" (it takes it for a keyword), which can be a
        // piece of the secret. Once every segment is key=value, its errors name only keys.
        if (!IsConnectionStringShaped(secret.Value))
        {
            throw new InvalidOperationException(
                $"Key Vault secret '{settings.SecretName}' is not an Application Insights connection string.");
        }

        return secret.Value;
    }

    // The message never repeats the value, for the same reason as in ReadConnectionString.
    private static string ReadEnvironmentConnectionString(IConfiguration configuration)
    {
        var value = configuration[EnvironmentConnectionStringSetting];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"{EnvironmentConnectionStringSetting} must be set when {ConnectionStringSourceSetting} is {EnvironmentSource}.");
        }

        if (!IsConnectionStringShaped(value))
        {
            throw new InvalidOperationException(
                $"{EnvironmentConnectionStringSetting} is not an Application Insights connection string.");
        }

        return value;
    }

    private static bool IsConnectionStringShaped(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Contains("InstrumentationKey=", StringComparison.OrdinalIgnoreCase)
        && value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(segment => segment.IndexOf('=') > 0);

    private static AzureMonitorSettings ReadSettings(IConfiguration configuration)
    {
        var source = configuration[ConnectionStringSourceSetting];
        if (string.IsNullOrEmpty(source))
            source = KeyVaultSource;
        if (source != KeyVaultSource && source != EnvironmentSource)
        {
            throw new InvalidOperationException(
                $"{ConnectionStringSourceSetting} must be {KeyVaultSource} or {EnvironmentSource}.");
        }

        Uri? vaultUri = null;
        string? secretName = null;
        if (source == KeyVaultSource)
        {
            var vaultValue = configuration[KeyVaultUriSetting];
            if (!Uri.TryCreate(vaultValue, UriKind.Absolute, out vaultUri)
                || vaultUri.Scheme != Uri.UriSchemeHttps
                || vaultUri.UserInfo.Length > 0)
            {
                throw new InvalidOperationException(
                    $"{KeyVaultUriSetting} must be an absolute https URL without user information when {EnabledSetting} is true.");
            }

            secretName = configuration[SecretNameSetting];
            if (string.IsNullOrEmpty(secretName)
                || secretName.Length > MaxSecretNameLength
                || !secretName.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                throw new InvalidOperationException(
                    $"{SecretNameSetting} must be a Key Vault secret name (1-127 letters, digits or dashes).");
            }
        }

        // Full sampling unless configured: this API's volume is tiny. Production would lower
        // the ratio or set a rate limit to bound ingestion cost.
        var samplingRatio = configuration.GetValue<float?>(SamplingRatioSetting) ?? 1.0F;
        // Written positively so NaN is rejected too.
        if (samplingRatio is not (>= 0.0F and <= 1.0F))
            throw new InvalidOperationException($"{SamplingRatioSetting} must be between 0 and 1.");

        var tracesPerSecond = configuration.GetValue<double?>(TracesPerSecondSetting);
        if (tracesPerSecond is { } rate && !(rate > 0 && double.IsFinite(rate)))
            throw new InvalidOperationException($"{TracesPerSecondSetting} must be a finite number greater than 0 when set.");

        return new AzureMonitorSettings(source, vaultUri, secretName, samplingRatio, tracesPerSecond);
    }

    private sealed record AzureMonitorSettings(
        string Source, Uri? KeyVaultUri, string? SecretName, float SamplingRatio, double? TracesPerSecond);
}
