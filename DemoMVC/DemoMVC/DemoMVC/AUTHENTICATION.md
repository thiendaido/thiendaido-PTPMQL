# Authentication and authorization

The project uses ASP.NET Core Identity with SQLite. The existing `students.db` schema and rows are retained; the initial migration adds the Identity tables and creates the student/department tables only when they are not already present.

## Packages

These packages are referenced by `DemoMVC.csproj`:

```powershell
dotnet add package Microsoft.AspNetCore.Identity.EntityFrameworkCore --version 10.0.15
dotnet add package Microsoft.AspNetCore.Identity.UI --version 10.0.15
dotnet add package Microsoft.EntityFrameworkCore.Design --version 10.0.15
dotnet add package MailKit --version 5.0.0
```

SQLite remains the configured database provider:

```powershell
dotnet add package Microsoft.EntityFrameworkCore.Sqlite --version 10.0.15
```

## Secrets and SMTP

Do not put real passwords in `appsettings.json`. From this project directory, initialize User Secrets once and set the bootstrap admin and SMTP values:

```powershell
dotnet user-secrets init
dotnet user-secrets set "AdminBootstrap:Password" "<strong-admin-password>"
dotnet user-secrets set "Smtp:UserName" "<smtp-account>"
dotnet user-secrets set "Smtp:Password" "<smtp-app-password>"
dotnet user-secrets set "Smtp:FromEmail" "<verified-sender-address>"
```

For Gmail, use `smtp.gmail.com`, port `587`, `UseSslOnConnect: false` (STARTTLS), and a Google App Password rather than the account password. `AdminBootstrap:Email` defaults to `admin@humg.edu.vn`. The first startup creates this account with a confirmed email and the `Admin` role; later startups do not reset its password. SMTP failures are surfaced so confirmation and reset messages are not silently discarded.

For deployment, supply the same configuration through environment variables, for example `AdminBootstrap__Password` and `Smtp__Password`.

## Database migration

The checked-in `AddIdentitySchema` migration is applied automatically at startup. It is also possible to apply it explicitly from this directory:

```powershell
dotnet ef database update
```

After model changes, create and apply a new migration:

```powershell
dotnet ef migrations add <MigrationName>
dotnet ef database update
```

Back up `students.db` before applying schema changes in production. The checked-in first migration is SQLite-specific so it can upgrade the existing `EnsureCreated` database without dropping its students or departments.

## Authorization and smoke tests

1. Start the app after configuring the bootstrap password and SMTP secrets. Sign in at `/Identity/Account/Login` using the bootstrap admin email and password.
2. Register at `/Identity/Account/Register`; the new account is assigned `SinhVien`. Follow the confirmation link delivered by email before signing in. The built-in Identity pages provide resend-confirmation and forgot/reset-password flows.
3. Use `/Identity/Account/ForgotPassword`, follow the email link, and set a new password at the reset page.
4. `Admin`, `GiangVien`, and `NhanVien` can access the student-management controller; its create/update/delete endpoints require `Admin`. `SinhVien` is denied access to the student registry because the current model has no account-to-student ownership relationship. Unauthorized access redirects to `/Account/AccessDenied`.

The `GiangVien`, `NhanVien`, and `SinhVien` roles are created idempotently at startup. Assigning staff roles to users should be performed by a trusted administrator workflow; public registration never accepts a role from user input.
