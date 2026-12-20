# Idara-tul-Khalil API

.NET 10 API behind the website. It saves the forms people send (volunteer, admission, help, message, donation request) and the news and gallery posts in MySQL or MariaDB, and serves the admin panel at `/admin` on the website. It does not take payments.

## Run on this computer

```powershell
dotnet user-secrets set "ConnectionStrings:Default" "Server=localhost;Port=3306;Database=idara;User=<user>;Password=<password>;"
dotnet user-secrets set "SiteKey" "<long random text, same as API_SITE_KEY in the website>"
dotnet user-secrets set "Jwt:Key" "<another random text, 32+ characters>"
dotnet user-secrets set "Setup:Key" "<10+ characters, typed once on /admin/setup>"
dotnet run
```

It starts on http://localhost:5080 and creates its tables by itself.

## Deploying to Plesk (same as QuranClass)

Every push to `main` builds, tests and uploads the API over encrypted FTP (`.github/workflows/deploy.yml`); the website repository does the same. Set the server up once, the API first:

1. **Subdomain:** add `api.idaratulkhalil.org` with an SSL certificate.
2. **Database:** on that subdomain, Databases > Add Database. Create a database and a user.
3. **FTP users:** one for the folder of `api.idaratulkhalil.org`, one for the folder of `idaratulkhalil.org`.
4. **GitHub secrets:** in each repository, Settings > Secrets and variables > Actions, add `FTP_USERNAME` and `FTP_PASSWORD` of its own FTP user. Then run the workflow (Actions > Deploy > Run workflow).
5. **Settings:** run `dotnet run -- server-settings` on this computer. It prints every variable below. Fill in the database name, user and password, and keep the text private.
6. **API app:** set it up like `api.quranclass.com`, with application root `/api.idaratulkhalil.org`, document root `/api.idaratulkhalil.org/wwwroot` and startup file `Idara.Api.dll` (the last two appear after the first upload). Turn off "Proxy mode" in Apache & nginx Settings, and add the API variables. `https://api.idaratulkhalil.org/health` should answer `ok`.
7. **Website app:** set it up like `quranclass.com`: Node.js 22, startup file `server.js`, document root `public`, and the two website variables.

## Settings on the server

Environment variables (`__` stands for `:`). Never commit them.

| Setting | Meaning |
| --- | --- |
| `ConnectionStrings__Default` | MySQL connection string |
| `SiteKey` | Shared key; only the website's server has it |
| `Jwt__Key` | Signs admin sessions and protects two-step sign-in. Changing it signs everyone out, and people with two-step sign-in then need a recovery code |
| `Setup__Key` | 10 or more characters, typed once on `/admin/setup`. Can be removed afterwards |

Serve it over HTTPS only. `GET /health` answers `ok`.

## Admin accounts

While there is no super admin, `/admin` on the website opens "Create admin account", which asks for the `Setup__Key`. Then setup closes. Every other account is made in Admin > Users. A role has a name, a rank and the pages it may open (`Role.cs`); only a super admin makes and changes roles. People with the Users permission can add and change users whose role is below their own.

Two-step sign-in is turned on by each person on their profile page. A super admin can turn it off for someone who lost their phone, and can give a new password. If the only super admin cannot sign in: in phpMyAdmin delete that row in the table `Admins`, set `Setup__Key`, restart the API and open `/admin` again.

## Routes

Website: `POST /api/enquiries`. Sign-in: `GET|POST /api/auth/setup`, `POST /api/auth/login`, `POST /api/auth/login/code`. The signed-in person: `GET|PUT /api/me`, `/api/me/photo`, `/api/me/password`, `/api/me/two-factor`. Admin: `GET /api/admin/dashboard`, `/api/admin/users`, `/api/admin/roles`, `GET /api/enquiries?type=&status=&q=&page=`, `GET /api/enquiries/all`, `PATCH|DELETE /api/enquiries/{id}`.

Posts (news, photos, posters): `GET /api/posts?kind=&page=&size=` and `GET /api/posts/{id}` (website, published only); for the admin `GET|POST /api/admin/posts`, `GET|PUT|PATCH|DELETE /api/admin/posts/{id}` and `POST /api/admin/pictures` (one JPEG, up to 5 MB). Pictures are kept in `wwwroot/uploads`, which a deploy never touches: back it up together with the database.

After changing `Enquiry.cs`, `Post.cs`, `Account.cs` or `Role.cs`: `dotnet ef migrations add <Name> -o Migrations`.
