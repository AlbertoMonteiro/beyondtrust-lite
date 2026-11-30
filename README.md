# BeyondTrust Lite 🔐

A local simulator of the part of the BeyondTrust Password Safe / Secrets Safe public API that an integration uses to
provision application users, groups, safes and secrets. Develop and test against it without a tenant and without any
real credential.

> **Unofficial.** This project is not affiliated with, endorsed by or supported by BeyondTrust. BeyondTrust and
> Password Safe are trademarks of their owner.
>
> **Development and CI only.** It is not a vault: there is no encryption, and every secret is stored **in plain text**.
> Never put a real secret in it. It refuses to start in `Production`.

## 📦 NuGet Package

[![NuGet](https://img.shields.io/nuget/v/AlbertoMonteiro.BeyondTrustLite.Aspire.Hosting.svg)](https://www.nuget.org/packages/AlbertoMonteiro.BeyondTrustLite.Aspire.Hosting/)
[![Downloads](https://img.shields.io/nuget/dt/AlbertoMonteiro.BeyondTrustLite.Aspire.Hosting.svg)](https://www.nuget.org/packages/AlbertoMonteiro.BeyondTrustLite.Aspire.Hosting/)

## ✨ Features

- OAuth client credentials, application users, groups, safes, folders and secrets.
- The permission model: features per group, grants per safe, expiration, and administrators without implicit access.
- State in a SQLite file, so whatever you create survives a restart.
- Fault injection: status codes, delays, and writes that are applied but answered with an error.
- API documentation to browse and try out on `/_lite/docs`, served by the simulator itself.
- Anything outside the contract answers 501 and logs what is missing. See [ENDPOINTS.md](https://github.com/AlbertoMonteiro/beyondtrust-lite/blob/main/ENDPOINTS.md).

## 🚀 Getting Started

### Option 1: Aspire

```powershell
dotnet add package AlbertoMonteiro.BeyondTrustLite.Aspire.Hosting
```

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var beyondTrust = builder.AddBeyondTrustLite("beyondtrust")
                         .WithDataVolume();

builder.AddDotnetProject("api", "../Api/Api.csproj")
       .WithEnvironment(beyondTrust)
       .WaitFor(beyondTrust);

await builder.Build().RunAsync();
```

`WithEnvironment(beyondTrust)` sets `BeyondTrust__BaseUrl`, `BeyondTrust__ClientId` and `BeyondTrust__ClientSecret`.
`BaseUrl` is only the origin; the API is under `/BeyondTrust/api/public/v3`. Choose another client or section with
`.WithEnvironment(beyondTrust, BeyondTrustLiteClient.ReadOnly, "Vault")`.

| Method | Effect |
|---|---|
| `AddBeyondTrustLite(name, port)` | Adds the container, with a health check. Without `port`, the host port is random |
| `WithHostPort(port)` | Changes the host port |
| `WithDataVolume(name)` | Keeps the state in a named volume |
| `WithDataBindMount(path)` | Keeps the state in a host directory, writable by the container user (UID 1654) |
| `WithSeed(path)` | Uses your own seed file |

The dashboard gets a **Reset to seed** command on the resource. After a confirmation, it permanently deletes all safes,
secrets, users, groups, tokens and scheduled faults, and restores the seed. It is available while the resource is
running, even if it is unhealthy, because it also repairs a deleted database. When running the simulator as a project
instead of the container, add it with `WithResetCommand()`.

The dashboard also has a **Docs** link to the API documentation. For a project, add it with `WithDocsLink()`.

Each version of the package runs the image of the same version. Use `WithImageTag` to choose another.

### Option 2: Docker

```powershell
docker run --rm -p 7080:8080 -v beyondtrust-lite:/data ghcr.io/albertomonteiro/beyondtrust-lite:latest
```

### Option 3: Docker Compose

```yaml
services:
  beyondtrust-lite:
    image: ghcr.io/albertomonteiro/beyondtrust-lite:latest
    ports:
      - "7080:8080"
    volumes:
      - beyondtrust-lite:/data

volumes:
  beyondtrust-lite:
```

### Option 4: From source

Requires the .NET 11 SDK.

```powershell
dotnet run --project BeyondTrust.Lite
```

The API is on `https://localhost:7443` and `http://localhost:7080`. HTTPS needs the development certificate: run
`dotnet dev-certs https --trust` once, or use `--launch-profile http-only`. The sample AppHost runs the project, or the
container built from this repository:

```powershell
dotnet run --project BeyondTrust.Lite.AppHost
```

```powershell
dotnet run --project BeyondTrust.Lite.AppHost -- --UseContainer=true
```

## 👤 Clients of the default seed

| Client | Secret | Profile |
|---|---|---|
| `lite-provisioner` | `lite-secret-provisioner` | User Accounts Management and Secrets Safe with full control; administrator |
| `lite-operator` | `lite-secret-operator` | Secrets Safe with full control; safes `ci-alpha` and `ci-beta`, without Manage |
| `lite-readonly` | `lite-secret-readonly` | Secrets Safe read; only reads `ci-alpha` |
| `lite-no-group` | `lite-secret-no-group` | No group, so it does not authenticate |

No profile has access to the safe `restricted`: even an administrator needs an explicit grant.

## 📖 API documentation

Open `/_lite/docs` on the simulator, such as `http://localhost:7080/_lite/docs`, to browse the API and send requests.
The OpenAPI document is on `/_lite/openapi.json`.

- **Profiles:** the authentication menu has `provisioner`, `operator` and `readonly`, with the client of the default
  seed filled in, and `Bearer` for a token of your own. Select **Authorize** to sign in. The menu is multi-select: to
  switch, clear the previous profile.
- **Privacy:** nothing leaves your machine. The page and its scripts come from the simulator, the proxy, telemetry and
  remote features of the viewer are off, and a Content Security Policy stops the browser from loading or calling other
  hosts.
- **Custom seed:** its clients never reach the page, so type yours over the ones filled in.

## ⚙️ Configuration

| Variable | Default | Effect |
|---|---|---|
| `Lite__TokenLifetimeSeconds` | `3600` | Token lifetime; use 30 to test renewal |
| `Lite__ExposeSecretsInState` | `false` | Shows secrets in clear in `/_lite/state` |
| `Lite__SeedPath` | `Seed/seed.json` | Seed file, relative to the content root |
| `Lite__DatabasePath` | `.data/beyondtrust-lite.db` (`/data/beyondtrust-lite.db` in the image) | Database file, relative to the content root |
| `Lite__AllowKubernetes` | `false` | Allows starting on a CI runner inside Kubernetes |

The content root is the project folder with `dotnet run` and `/app` in the image. The paths in use are logged at
startup. The simulator never starts in `Production`, not even with the flag; the image sets `Development`.

## 💾 Persistence

Users, groups, safes, secrets and tokens survive restarts. If your application loses its own database, the safes it
created are still there to be found and reused.

- **Seed:** applied only when the database is created. If you edit it, call `POST /_lite/reset`, which reads the file
  again and discards the current state.
- **Catalog:** `Permissions` and `AccessLevels` map the numeric IDs, which are synthetic. Make them match the IDs your
  application uses. They are read at every startup, but groups already stored keep their old IDs, so changing the
  catalog also requires a reset; until then those permissions grant nothing and a warning is logged.
- **Starting over:** call `POST /_lite/reset`, or stop the simulator and delete the file or the volume.
- **Unusable file:** if the file is corrupted, has another schema or is not from BeyondTrust Lite, the simulator does
  not start and says so. It never deletes the file by itself.

Use one instance per file.

## 💥 Reset, state and faults

| Call | Effect |
|---|---|
| `GET /_lite/health` | 200, or 503 if the database is gone or unusable |
| `GET /_lite/state` | Dump of the state |
| `POST /_lite/reset` | Goes back to the seed, and clears tokens and faults. Also repairs a deleted database |
| `GET`, `POST`, `DELETE /_lite/faults` | Lists, schedules and clears faults |

```jsonc
// 429 on the next two Secrets Safe calls
{ "path": "/Secrets-Safe/*", "status": 429, "count": 2 }
// timeout when requesting a token
{ "path": "/Auth/connect/token", "delayMs": 30000 }
// the safe is created, but the answer is 503
{ "path": "/secrets-safe/safes", "method": "POST", "status": 503, "afterProcessing": true }
```

`path` is relative to the base path, and `*` crosses slashes. `count` defaults to 1. To fail a single request, use the
headers `X-Lite-Fault: 503` and `X-Lite-Delay-Ms: 5000`.

## 🧪 Tests

```powershell
dotnet test
```

Aspire runs the simulator for the tests, as processes and as containers of the image built from the `Dockerfile`. They
require the .NET 11 SDK, Docker and the [Aspire CLI](https://aspire.dev/get-started/install-cli/) 17; if the CLI is not
on the `PATH`, the build gets the one of the same version as the packages from nuget.org. No certificate is needed.

The `ContractTests` class can also run against a **non-production** tenant, to find where the simulator differs, with
`dotnet test --project BeyondTrust.Contract.Tests`; it does not start the simulator then. Set `BT_TARGET=real`,
`BT_BASE_URL`, `BT_CLIENT_ID` and `BT_CLIENT_SECRET`. It creates and deletes `ci-contract-*` safes.
The test that creates users and groups only runs with `BT_ALLOW_PROVISIONING=true`, `BT_SECRETS_SAFE_PERMISSION_ID`,
`BT_READ_ACCESS_LEVEL_ID` and `BT_ACCESS_POLICY_ID`. Never use it on a production tenant.

## 📁 Project Structure

| Project | Content |
|---|---|
| `BeyondTrust.Lite` | The simulator |
| `BeyondTrust.Lite.Aspire.Hosting` | The Aspire integration (NuGet package `AlbertoMonteiro.BeyondTrustLite.Aspire.Hosting`) |
| `BeyondTrust.Lite.AppHost` | Sample AppHost |
| `BeyondTrust.Contract.Tests` | Tests of the simulator |
| `BeyondTrust.Lite.Aspire.Hosting.Tests` | Tests of the integration |

Pushing a `vX.Y.Z` tag of a commit on `main` releases the image and then the package with that version. It needs a
nuget.org trusted publishing policy for the workflow `nuget-publish.yml` and the environment `production`, and the GHCR
package must be public: the NuGet package expects to pull it anonymously.

## 📄 License

[MIT](https://github.com/AlbertoMonteiro/beyondtrust-lite/blob/main/LICENSE.txt)
