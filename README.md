# Idara-tul-Khalil API

.NET 10 API behind the website. It saves the forms people send (volunteer, admission, help, message, donation request) in SQL Server and serves the admin panel at `/admin` on the website. It does not take payments.

## Run on this computer

```powershell
dotnet user-secrets set "SiteKey" "<long random text, same as API_SITE_KEY in the website>"
dotnet user-secrets set "Jwt:Key" "<another random text, 32+ characters>"
dotnet user-secrets set "Admin:Username" "admin"
dotnet run -- hash-password
dotnet user-secrets set "Admin:PasswordHash" "<the printed value>"
dotnet run
```

It starts on http://localhost:5080 and creates its tables in LocalDB by itself.

## Settings on a server

Set these as environment variables (`__` stands for `:`). Never commit them.

| Setting | Meaning |
| --- | --- |
| `ConnectionStrings__Default` | SQL Server connection string |
| `SiteKey` | Shared key; only the website's server has it |
| `Jwt__Key` | Signs admin sessions; change it to sign everyone out |
| `Admin__Username`, `Admin__PasswordHash` | Admin sign-in; make the hash with `hash-password` |

Serve it over HTTPS only. `GET /health` answers `ok`.

## Routes

`POST /api/enquiries` (website), `POST /api/auth/login`, and for the admin: `GET /api/enquiries?type=&status=&page=`, `PATCH /api/enquiries/{id}`, `DELETE /api/enquiries/{id}`.

After changing `Enquiry.cs`: `dotnet ef migrations add <Name> -o Migrations`.
