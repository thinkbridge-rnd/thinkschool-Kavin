# Targeted mutation checks: apply ONE deliberate breakage, build, run only the tests that must
# catch it, record, restore the file. Run from QuotesApi/. Files are restored in a finally block.
import subprocess, sys
def sh(cmd):
    return subprocess.run(["C:/Program Files/Git/bin/bash.exe", "-c", cmd], capture_output=True, text=True).stdout.strip()
M = [
 ("M1 Entra backchannel not wired to the resilience client", "Extensions/EntraIdAuthenticationExtensions.cs",
  "options.BackchannelHttpHandler = EntraMetadataHttpClient.CreateBackchannelHandler(provider);", "",
  "EntraMetadataResilienceTests"),
 ("M2 backchannel caches one handler chain (defeats rotation)", "Extensions/EntraMetadataHttpClient.cs",
  "using var invoker = new HttpMessageInvoker(factory.CreateHandler(clientName), disposeHandler: false);",
  "_chain ??= factory.CreateHandler(clientName); using var invoker = new HttpMessageInvoker(_chain, disposeHandler: false);",
  "EntraBackchannel_After"),
 ("M3 break duration setting ignored", "Extensions/HttpResilienceExtensions.cs",
  "BreakDuration = settings.BreakerBreakDuration,", "BreakDuration = HttpResilience.BreakerBreakDuration,",
  "PersistentMetadataOutage|OpenCircuit_AfterTheBreakDuration"),
 ("M4 handler lifetime setting not applied", "Extensions/HttpResilienceExtensions.cs",
  "factory.HandlerLifetime = resilience.Value.HandlerLifetime);", "{ });",
  "HandlerLifetime_From|ConfigurationOverride_ReachesTheEntra|EntraBackchannel_After"),
 ("M5 attempt-vs-total timeout compatibility check removed", "Services/HttpResilienceOptions.cs",
  "o.AttemptTimeout >= o.TotalTimeout", "false",
  "HttpResilienceOptionsTests|Startup_InvalidResilienceSetting"),
 ("M6 startup validation (ValidateOnStart) removed", "Extensions/EntraMetadataHttpClient.cs",
  ".Bind(configuration.GetSection(HttpResilienceOptions.SectionName))\n            .ValidateOnStart();",
  ".Bind(configuration.GetSection(HttpResilienceOptions.SectionName));",
  "Startup_InvalidResilienceSetting"),
 ("M7 Polly meter not registered with OpenTelemetry", "Extensions/TelemetryExtensions.cs",
  ".WithMetrics(metrics => metrics.AddMeter(HttpResilience.PollyMeterName))", ".WithMetrics(metrics => { })",
  "PollyMetrics_Are"),
 ("M8 total timeout setting ignored", "Extensions/HttpResilienceExtensions.cs",
  "Timeout = settings.TotalTimeout,", "Timeout = HttpResilience.TotalTimeout,",
  "EveryAttemptHangs_TotalTimeout"),
 ("M9 half-open trial logging removed", "Extensions/HttpResilienceExtensions.cs",
  'logger.LogWarning("HTTP circuit half-open', 'logger.LogTrace("HTTP circuit half-open',
  "HalfOpen_AfterBreakDuration|OpenCircuit_AfterTheBreakDuration"),
]
only = sys.argv[1:]
for name, path, old, new, flt in M:
    if only and name.split()[0] not in only: continue
    src = open(path, encoding="utf-8").read()
    if old not in src: print(f"{name}: PATTERN NOT FOUND"); continue
    mutated = src.replace(old, new, 1)
    if "_chain ??=" in new: mutated = mutated.replace("internal sealed class FactoryChainHandler(IHttpMessageHandlerFactory factory, string clientName)\n        : HttpMessageHandler\n    {", "internal sealed class FactoryChainHandler(IHttpMessageHandlerFactory factory, string clientName)\n        : HttpMessageHandler\n    {\n        private HttpMessageHandler? _chain;")
    try:
        open(path, "w", encoding="utf-8").write(mutated)
        b = sh("dotnet build ../QuotesApi.slnx -c Release 2>&1 | grep -E ' error |Build succ' | sort -u | head -2")
        if "succeeded" not in b: print(f"{name}: BUILD FAILED {b}"); continue
        res = []
        for proj in ("Quotes.Tests.Unit", "Quotes.Tests.Integration"):
            f = flt.replace("|", "|FullyQualifiedName~")
            r = sh(f'dotnet test {proj}/{proj}.csproj -c Release --no-build --filter "FullyQualifiedName~{f}" 2>&1 | grep -E "^(Passed|Failed)!|No test matches"')
            res.append(r or "no tests matched")
        caught = any(x.startswith("Failed!") for x in res)
        print(f"{name}: {'CAUGHT' if caught else 'SURVIVED'}  | " + " | ".join(x[:60] for x in res))
    finally:
        open(path, "w", encoding="utf-8").write(src)
