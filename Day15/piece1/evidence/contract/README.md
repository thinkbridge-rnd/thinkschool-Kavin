# Contract evidence (real API, nothing mocked)

Files here are sanitised real responses written by the characterization test (`traceId` redacted; no passwords or tokens). `test-run.txt` is the actual output of the run that produced them.

## Reproduce (PowerShell, from the repository root)

```powershell
# 1. Throwaway credentials and signing key, in this shell only. Nothing is written to disk.
$env:CONTRACT_EMAIL = 'contract@example.test'
$env:CONTRACT_PASSWORD = 'contract-' + [guid]::NewGuid().ToString('N')
$key = [byte[]]::new(48); [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($key)

# 2. Start the real API on an isolated port with an isolated database file (not 5171, not quotes.db).
$db = Join-Path $env:TEMP 'quotes-contract.db'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5199'
$env:ConnectionStrings__DefaultConnection = "Data Source=$db"
$env:SeedUser__Email = $env:CONTRACT_EMAIL
$env:SeedUser__Password = $env:CONTRACT_PASSWORD
$env:Jwt__SigningKey = [Convert]::ToBase64String($key)
dotnet run --project QuotesApi/QuotesApi.csproj --configuration Release --no-launch-profile

# 3. In a second shell with the same CONTRACT_* variables: run the test (Node 24, no dependencies).
$env:API_URL = 'http://127.0.0.1:5199'
$env:CONTRACT_EVIDENCE_DIR = 'Day15/piece1/evidence/contract'   # optional: re-save the responses
node --test Day15/piece1/tests/quotes-api.contract.test.mjs
```

The database must be fresh or at least migrated: the test seeds its own quotes through the API, so it does not depend on existing data.
