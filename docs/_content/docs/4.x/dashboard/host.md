---
title: Dashboard as a container
description: Run the dashboard on its own, from a container image or a .NET tool, with settings only.
moved_from: [/packages/dashboard-host/]
---

You need no web app for the dashboard. The image `ghcr.io/quartznet/quartz-dashboard` is a complete one (4.8 and later). This starts it and attaches it to a database:

```shell
docker run -p 8080:8080 \
  -e Quartz__Dashboard__Authentication__Mode=Token \
  -e Quartz__Dashboard__Authentication__Tokens__Administrator="$ADMIN_TOKEN" \
  -e Quartz__Dashboard__Targets__orders__ConnectionString="Host=db;Database=quartz;Username=quartz;Password=…" \
  ghcr.io/quartznet/quartz-dashboard:4
```

Open `http://localhost:8080/quartz` and sign in with the token. Use a long random one: `openssl rand -hex 32` makes one.

The same program is a .NET tool:

```shell
dotnet tool install --global Quartz.Dashboard.Host
quartz-dashboard --urls http://localhost:5000
```

It reads `appsettings.json` from the current folder, environment variables and arguments. In the container, mount the file at `/app/appsettings.json`.

All settings below are under `Quartz:Dashboard`. If one is wrong, the program logs why, as event `9402`, and exits with code 1.

## Choose how people sign in

`Authentication:Mode` is required.

| Mode | Who gets in | Choose it for |
|---|---|---|
| `OpenIdConnect` | Users of your identity provider, by their role | A team |
| `Token` | Whoever has a token | One person, or a first try |
| `Unsecured` | Everyone, to view. `UnsecuredAccess=Operate` also lets them pause and run | A machine only you can reach |

### OpenID Connect

```json title="appsettings.json"
{
  "Quartz": {
    "Dashboard": {
      "Authentication": {
        "Mode": "OpenIdConnect",
        "Authority": "https://login.example.com",
        "ClientId": "quartz-dashboard"
      },
      "Roles": {
        "Viewers": ["developers"],
        "Operators": ["on-call"],
        "Administrators": ["scheduler-admins"]
      }
    }
  }
}
```

- Set `Authentication:ClientSecret` as an environment variable.
- Register `https://<your host>/signin-oidc` as the redirect address at your provider.
- At least one of the three role lists is required. The role comes from the claim `roles`. `RoleClaimType` changes that.
- `NameClaimType` (`name`), `Scopes` and `RequireHttpsMetadata` (`true`) are optional.

### Tokens

Set `Authentication:Tokens:Viewer`, `:Operator` or `:Administrator`, or several. A token gives its role to everyone who has it. Each needs at least 16 characters, and all must differ. A sign-in lasts eight hours and is renewed while in use.

`AllowTokenInUrl=true` accepts `/login?t=<token>`. It is off by default, because addresses end up in logs and browser histories.

### Roles

[Secure the dashboard, HTTP API and MCP](../operations/security.md) says what each role may do. `Roles:Operations:<operation>` moves one operation to another role: `Roles:Operations:AddCalendar=Operate`.

## Say which schedulers to show

Name each target under `Targets`. A target is a database or an HTTP API, not both.

```json title="appsettings.json" nocheck
"Targets": {
  "orders": {
    "ConnectionStringName": "orders",
    "ExecutionHistory": true
  },
  "billing": {
    "Url": "https://billing.internal/quartz-api/",
    "SchedulerName": "QuartzScheduler",
    "Timeout": "00:00:10"
  }
}
```

[Attach to a database](database.md) and [Schedulers in other processes](remote.md) say what works with each.

| For a database | Default | Meaning |
|---|---|---|
| `ConnectionString` or `ConnectionStringName` | required | The second is a name under `ConnectionStrings` |
| `Provider` | from the connection string | Required when the string fits several databases: `Npgsql`, `SqlServer`, `MySqlConnector`, `OracleODPManaged`, `SQLite-Microsoft` or `Firebird` |
| `TablePrefix` | `QRTZ_` | As in the nodes |
| `Serializer` | `SystemTextJson` | Or `Newtonsoft`, as in the nodes |
| `ExecutionHistory` | `false` | Set it when the nodes keep their history in the database |
| `RediscoveryInterval` | 1 minute | How often to look for new schedulers. Zero looks once |

The program does not have your classes. Job data that contains one shows as unreadable.

| For an HTTP API | Default | Meaning |
|---|---|---|
| `Url` | required | The address of the API |
| `SchedulerName` | required | The scheduler's name in that app |
| `BearerToken`, `Headers:<name>` | none | The credential |
| `Timeout` | 100 seconds | Set it lower, as pages wait for it |

### Accept agents

Set `Agents:Tokens:Primary`, and workers can [connect with the agent](agent.md) to `/quartz/agents`. The other options of `AcceptAgents` have the same names under `Agents`, except `IsJobTypeAllowed` and `AuthorizationPolicy`. Run only one instance of the dashboard then.

## Serve the HTTP API and MCP

The program can also offer the schedulers it shows to scripts and AI agents (4.9 and later). Both are off by default:

| Setting | Default | Meaning |
|---|---|---|
| `HttpApi:Enabled`, `HttpApi:Path` | `false`, `/quartz-api` | The [HTTP API](../http-api/targets.md) for all targets, with `?target=orders` |
| `HttpApi:ReadOnly` | as `ReadOnly` | Refuses changes |
| `Mcp:Enabled`, `Mcp:Path` | `false`, `/quartz-mcp` | The [MCP endpoint](../mcp.md) |
| `Mcp:ReadOnly` | `true` | Refuses changes. It does not follow `ReadOnly` |
| `Authentication:ApiAudience` | none | Required with `OpenIdConnect`: the audience of the token |
| `AllowedOrigins:<n>` | none | Web pages that may call them, as `https://ops.example.com` |

To let AI agents make changes, set both `Quartz:Dashboard:Mcp:Enabled` to `true` and `Quartz:Dashboard:Mcp:ReadOnly` to `false`. They can then do so even when the dashboard itself has `ReadOnly=true`.

Callers send `Authorization: Bearer <token>`: one of the tokens above, or a token of your identity provider. The sign-in cookie does not work here.

:::caution[Set AllowedHosts]
Set the top-level setting `AllowedHosts` to the names the dashboard is reached by, such as `quartz.example.com`. Without it, a malicious web page can use DNS rebinding to read from a dashboard in your network. In `Unsecured` mode, also listen on `127.0.0.1` only.
:::

## Other settings

| Setting | Default | Meaning |
|---|---|---|
| `DashboardPath` | `/quartz` | The address |
| `ReadOnly` | `false` | Nobody can change anything |
| `MaskedJobDataKeys:<n>` | none | Job data keys whose values are hidden, as `*password*` (4.11 and later). The dashboard shows them to nobody. The HTTP API gives them to administrators, unless it is read-only. See [Keep secrets out of job data](../operations/security.md#keep-secrets-out-of-job-data) |
| `DataProtection:KeysPath` | none | A folder for keys. Mount a volume there, so that sign-ins and MCP confirmations survive a restart |
| `ClusterDetectionInterval` | 1 minute | How often to [merge targets of one cluster](remote.md#nodes-of-a-cluster). Zero turns it off |
| `HistoryRetention`, `HistoryMaxEntriesPerScheduler` | 24 hours, 2000 | Bounds of the history in memory. For databases, see [How far back the history goes](database.md#how-far-back-the-history-goes) |

Two environment variables matter as well:

- **`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`** behind a reverse proxy. Sign-in needs the original address.
- **`OTEL_EXPORTER_OTLP_ENDPOINT`** sends traces, metrics and logs to a collector.

## The image

| | |
|---|---|
| Tags | `4.10.1`, `4.10`, `4` and `latest`. A preview has only its full version |
| Platforms | `linux/amd64`, `linux/arm64` |
| Port and user | `8080`, not root |
| Health | `GET /healthz` says that the process answers. It checks no database |

The image has no shell, so let your orchestrator call `/healthz`. To check where an image comes from:

```shell
gh attestation verify oci://ghcr.io/quartznet/quartz-dashboard:4 --owner quartznet
```

## Next

- [Aspire hosting for the dashboard](../integrations/aspire/dashboard.md): the same image in an AppHost
- [Connect workers with the agent](agent.md)
- [Secure the dashboard, HTTP API and MCP](../operations/security.md)
