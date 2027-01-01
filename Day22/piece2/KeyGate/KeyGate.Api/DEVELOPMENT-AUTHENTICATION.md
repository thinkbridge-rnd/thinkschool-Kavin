# Development-only header authentication

KeyGate has no real developer authentication yet (JWT bearer comes in a later phase). Until
then the management endpoints (`/clients/...`) answer **401 in every environment except
Development**.

In **Development only**, a caller identifies itself with a header:

```
X-Developer-Id: 3f2b8c1e-6a4d-4b7e-9c10-5d2a7e8f9b01
```

The GUID becomes the `developer_id` claim. Ownership is still enforced: a developer can only
manage clients registered with their own id.

## What this is not

- **It is not authentication.** Anyone who can send the header can act as any developer.
- It must never run as a deployed service. KeyGate logs a warning at start-up when it is on.
- `POST /keys/validate` does not use it: the API key is that endpoint's credential.

## Why it cannot leak into Production

- `Program.cs` registers the scheme only when `ASPNETCORE_ENVIRONMENT` is exactly `Development`.
  In any other environment (Production, Staging, unset) the scheme does not exist and the
  placeholder scheme authenticates nobody, so the host is closed.
- Integration tests (`DevelopmentHeaderAuthenticationTests`) check that the header works in
  Development and is ignored in Production, Staging and Testing, and that the scheme is only
  registered in Development.

## Try it

```bash
cd Day22/piece2/KeyGate
dotnet run --project KeyGate.Api          # launchSettings.json sets Development, port 5281
curl -X POST http://localhost:5281/clients \
  -H "X-Developer-Id: 3f2b8c1e-6a4d-4b7e-9c10-5d2a7e8f9b01" \
  -H "Content-Type: application/json" -d '{"name":"Billing service"}'
```

The first run creates `keygate-access.db` in the working directory (git ignores `*.db`).
