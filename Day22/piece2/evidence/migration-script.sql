-- Output of: dotnet ef migrations script --project KeyGate.Access --startup-project KeyGate.Api
-- (read-only; applies nothing)
CREATE TABLE IF NOT EXISTS "__access_migrations_history" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___access_migrations_history" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;
CREATE TABLE "access_api_clients" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_access_api_clients" PRIMARY KEY,
    "OwnerId" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "Version" INTEGER NOT NULL
);

CREATE TABLE "access_api_keys" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_access_api_keys" PRIMARY KEY,
    "KeyHash" TEXT NOT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "ExpiresAtUtc" TEXT NULL,
    "RevokedAtUtc" TEXT NULL,
    "ApiClientId" TEXT NOT NULL,
    CONSTRAINT "FK_access_api_keys_access_api_clients_ApiClientId" FOREIGN KEY ("ApiClientId") REFERENCES "access_api_clients" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_access_api_keys_ApiClientId" ON "access_api_keys" ("ApiClientId");

CREATE UNIQUE INDEX "IX_access_api_keys_KeyHash" ON "access_api_keys" ("KeyHash");

INSERT INTO "__access_migrations_history" ("MigrationId", "ProductVersion")
VALUES ('20270101104809_InitialAccess', '10.0.16');

COMMIT;

