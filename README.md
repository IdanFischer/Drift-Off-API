# Drift API

The backend for Drift, a sleep tracker that turns good sleep habits into a game. This is the ASP.NET Core Web API and its PostgreSQL database. The web app lives in its own repository (Drift-Off-web) and talks to this API over REST/JSON.

## Stack

| Layer | Tech | Why |
| --- | --- | --- |
| API | ASP.NET Core 10 Web API, C# | Strongly typed service with all the rules (validation, scoring) in one tested place. |
| Database | PostgreSQL 17 via Entity Framework Core 10 | Standard SQL, free to run and host; schema changes live in versioned migrations. |
| Contract | OpenAPI | The web app generates its request and response types from `/openapi/v1.json`, so a renamed field fails its build. |

## Run it locally

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Docker](https://www.docker.com/).

```bash
# 1. Database and a test inbox
docker compose up -d

# 2. API on http://localhost:5080 (applies migrations on start)
dotnet run --project Drift.Api
```

Interactive API docs are at http://localhost:5080/scalar while the API runs in Development. Every endpoint except sign-up, log-in, password reset and `/health` needs a session: call `POST /api/auth/sign-up` (or `log-in`), then send the returned `token` as `Authorization: Bearer <token>`. `Drift.Api.http` has examples.

### Email

Password reset emails go out over SMTP. In development they go to [Mailpit](https://mailpit.axllent.org), a test inbox that `docker compose` starts: read them at http://localhost:8025. Nothing leaves your machine.

To send real emails, point the `Smtp` settings at any provider. Keep the password in user secrets, which live outside the repository:

```bash
cd Drift.Api
dotnet user-secrets set "Smtp:Host" "smtp.example.com"
dotnet user-secrets set "Smtp:Port" "587"
dotnet user-secrets set "Smtp:Username" "your-username"
dotnet user-secrets set "Smtp:Password" "your-password"
dotnet user-secrets set "Smtp:FromAddress" "you@example.com"
```

A deployed API needs the same settings as environment variables (`Smtp__Host`, `Smtp__Password`, …), plus `Web__BaseUrl`, the web app's public address, which the emailed links start with. The API won't start without a host, a from address and that URL.

## Project layout

```
Drift.Core/            Entities and pure rules (time zones, goal checks, sign-up validation). No framework code.
Drift.Infrastructure/  EF Core DbContext, seed data and migrations; the SMTP email sender.
Drift.Api/             Controllers, request/response contracts, startup.
Drift.Tests/           xUnit: unit tests for the sleep rules and in-memory API tests.
```

## Design decisions

- **Times are stored as UTC instants plus the "night of" date.** The client sends local clock times; the API converts them with the user's time zone, so a 1 AM bedtime still counts for the evening before and nights across a daylight-saving change have their real length.
- **Goals are versioned, not edited.** Changing a goal adds a row, so old nights are always judged against the goal you had then.
- **One log per night is enforced twice:** by the API (a friendly 409) and by a unique index (in case of a race).
- **Sign-in uses server-side sessions, not JWTs.** Log-in returns a random 256-bit token; the API stores only its SHA-256 hash with an expiry (30 days), and looks it up on each request. Logging out deletes the row, so a stolen token can be revoked at once, and there are no signing keys to manage. The web app keeps the token in an HttpOnly cookie and sends it as a Bearer header from its server.
- **Passwords are hashed with ASP.NET Core's `PasswordHasher`** (salted PBKDF2), so no extra package. Emails are trimmed and lower-cased before they're stored or compared, and a unique index catches racing sign-ups. A wrong password and an unknown email get the same answer.
- **Password reset links are random tokens stored as hashes,** like sessions. They work once, for an hour, and using one signs out every device. The request only queues the address and a background service does the rest, so the reply and its timing are the same whether or not an account exists. Each account gets at most one email a minute.
- **The sleep rules live in `Drift.Core`** with no database or web dependencies, which makes them fast to unit test.

## Tests

```bash
dotnet test          # unit + API tests
```
