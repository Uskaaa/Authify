# Authify

Authify is a Blazor authentication library that provides a ready-made auth and user-profile UI for Blazor WASM and Blazor Server projects. Instead of building login, registration and profile pages from scratch, you add the package, configure a few options and the pages are there.

Built on top of ASP.NET Core Identity. Supports OAuth (Google, GitHub, Facebook), two-factor authentication, e-mail confirmation, password reset and more.

---

## What's included

| Area | Details |
|---|---|
| **Auth pages** | Login, Register, OTP verification, Forgot Password, Reset Password, Confirm E-Mail |
| **Profile pages** | Profile Settings, Privacy Settings, Security Settings (password, 2FA, OAuth) |
| **Styling** | Tailwind-based scoped CSS + CSS custom properties for full theme control |
| **Branding** | Logo (icon, SVG or image) + primary color palette — configurable from the host project |
| **Localization** | English and German out of the box |
| **Dark mode** | Via `dark` class on `<html>` |

---

## Packages

```
Authify.UI              → Razor Class Library (pages, components, CSS)
Authify.Client.Wasm     → Blazor WebAssembly integration
Authify.Client.Server   → Blazor Server integration
Authify.Api             → ASP.NET Core backend REST API
```

For a **Blazor WASM** host project reference `Authify.Client.Wasm`.  
For a **Blazor Server** host project reference `Authify.Client.Server`.  
You don't need to reference `Authify.UI` directly.

---

## Quick Start — Blazor WebAssembly

### 1. Add the package

```xml
<PackageReference Include="Authify.Client.Wasm" Version="*" />
```

### 2. Register services (`Program.cs`)

```csharp
builder.Services.AddAuthifyWasmUI(client =>
{
    client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress);
});
```

### 3. Link static assets (`App.razor`)

```html
<link rel="stylesheet" href="_content/Authify.UI/css/authify-theme.css" />
<link rel="stylesheet" href="_content/Authify.UI/authify.bundle.css" />
<!-- Font Awesome — needed for the default icon logo and page icons -->
<link rel="stylesheet" href="https://cdnjs.cloudflare.com/ajax/libs/font-awesome/6.5.0/css/all.min.css" />
```

### 4. Add routes (`App.razor`)

Authify pages live in the `Authify.UI` assembly. Add it to the router:

```razor
<Router AppAssembly="typeof(App).Assembly"
        AdditionalAssemblies="new[] { typeof(Authify.UI.Components.ProfileLayout).Assembly }">
    <Found Context="routeData">
        <RouteView RouteData="routeData" DefaultLayout="typeof(MainLayout)" />
    </Found>
</Router>
```

---

## Quick Start — Blazor Server

### 1. Add the package

```xml
<PackageReference Include="Authify.Client.Server" Version="*" />
```

### 2. Register services (`Program.cs`)

```csharp
builder.Services.AddAuthifyServerUI<AppDbContext, AppUser>(options =>
{
    options.Domain           = "https://yourapp.com";
    options.ConnectionString = builder.Configuration.GetConnectionString("Default")!;

    options.SmtpHost     = "smtp.example.com";
    options.SmtpPort     = 587;
    options.SmtpUsername = "user@example.com";
    options.SmtpPassword = "••••••••";
    options.EnableSsl    = true;

    // OAuth — all optional
    options.GoogleClientId     = builder.Configuration["Auth:Google:ClientId"]!;
    options.GoogleClientSecret = builder.Configuration["Auth:Google:ClientSecret"]!;

    options.GitHubClientId     = builder.Configuration["Auth:GitHub:ClientId"]!;
    options.GitHubClientSecret = builder.Configuration["Auth:GitHub:ClientSecret"]!;

    options.FacebookAppId      = builder.Configuration["Auth:Facebook:AppId"]!;
    options.FacebookAppSecret  = builder.Configuration["Auth:Facebook:AppSecret"]!;
});
```

### 3. Middleware (`Program.cs`)

```csharp
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers(); // required for OAuth callback endpoints
```

### 4. Link static assets

Same as WASM — add the three `<link>` tags to your layout.

### 5. DbContext & User model

```csharp
public class AppUser : ApplicationUser { }

public class AppDbContext : IdentityDbContext<AppUser>, IAuthifyDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }
}
```

---

## Pages

| Route | Page | Description |
|---|---|---|
| `/login` | Login | E-mail + password, remember me, OAuth buttons |
| `/register` | Register | New account with e-mail confirmation |
| `/otp` | OTP | One-time-password input (if 2FA is active) |
| `/forgot-password` | Forgot Password | Sends a reset link via e-mail |
| `/reset-password` | Reset Password | Sets a new password using the token from the link |
| `/confirm-email` | Confirm E-Mail | Verifies the e-mail from the confirmation link |
| `/profile-settings` | Profile Settings | Avatar, display name, account details |
| `/privacy-settings` | Privacy Settings | Data export and account deletion |
| `/security-settings` | Security Settings | Change password, 2FA methods, connected OAuth accounts |

The three profile pages use `ProfileLayout` which includes the branded sidebar and mobile navigation.

---

## InfrastructureOptions (Blazor Server)

| Property | Required | Description |
|---|---|---|
| `Domain` | ✅ | Public base URL — used in e-mail links |
| `ConnectionString` | ✅ | EF Core connection string |
| `SmtpHost` | ✅ | SMTP server hostname |
| `SmtpPort` | ✅ | SMTP port (`587` for STARTTLS) |
| `SmtpUsername` | ✅ | SMTP login username |
| `SmtpPassword` | ✅ | SMTP login password |
| `EnableSsl` | — | Default: `true` |
| `GoogleClientId/Secret` | — | Google OAuth |
| `GitHubClientId/Secret` | — | GitHub OAuth |
| `FacebookAppId/Secret` | — | Facebook OAuth |
| `AccountSid / AuthToken / FromNumber` | — | Twilio for SMS-based 2FA |

---

## Branding

Both `AddAuthifyWasmUI` and `AddAuthifyServerUI` accept an optional second parameter for branding. If you skip it, the default Authify look is used.

```csharp
builder.Services.AddAuthifyWasmUI(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
    brand =>
    {
        brand.AppName = "MyApp"; // shown in the mobile header
        brand.Logo    = /* see below */;

        // primary color palette — override any of the 11 shades (50–950)
        brand.Theme.PrimaryPalette[600] = "#e11d48";
        brand.Theme.PrimaryPalette[500] = "#f43f5e";
    });
```

### Logo

**Option A — Icon + Text** (default style)
```csharp
brand.Logo = AuthifyLogoOptions.FromIcon(
    iconClass:     "fa-solid fa-rocket",
    textPrefix:    "My",
    textHighlight: "App"   // rendered in the primary color
);
```

**Option B — SVG + Text**
```csharp
brand.Logo = AuthifyLogoOptions.FromSvg(
    svgContent:    "<svg xmlns='…'>…</svg>",
    textPrefix:    "My",
    textHighlight: "App"
);
```

**Option C — Image file**
```csharp
brand.Logo = AuthifyLogoOptions.FromImage(
    imageUrl: "/images/logo.svg",
    altText:  "MyApp"
);
```

Desktop sidebar and mobile header always show the **same** logo — no separate configuration needed.

### Theme colors

All primary color shades reference CSS custom properties, so changing the palette takes effect at runtime without any CSS rebuild.

```csharp
brand.Theme.PrimaryPalette[50]  = "#fff1f2";
brand.Theme.PrimaryPalette[100] = "#ffe4e6";
// … shades 200–500 …
brand.Theme.PrimaryPalette[600] = "#e11d48"; // main buttons, links
brand.Theme.PrimaryPalette[700] = "#be123c"; // hover state
// … shades 800–950 …

// optional semantic overrides
brand.Theme.LightBackground     = "#fff1f2";
brand.Theme.DarkBackground      = "#0c0a09";
brand.Theme.LightCardBackground = "#ffffff";
brand.Theme.DarkCardBackground  = "#1c1917";
```

---

## Localization

English and German resource files are included. Set the culture in `Program.cs`:

```csharp
CultureInfo.DefaultThreadCurrentCulture   = new CultureInfo("de-DE");
CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("de-DE");
```

---

## Dark Mode

Add or remove the `dark` class on `<html>`:

```js
document.documentElement.classList.add('dark');    // on
document.documentElement.classList.remove('dark'); // off
document.documentElement.classList.toggle('dark'); // toggle
```

A built-in `applyTheme` script restores the user's last preference from `localStorage` on first render automatically.

---

## Closed registration (optional)

By default anyone can create an account on `/register` or with a first Google, GitHub or Facebook sign-in.
A self-hosted app (like Nextcloud or Open WebUI) usually lets only the first admin register and adds everyone else
by invitation, by admin-created accounts or via LDAP. Register an `IRegistrationPolicy` for that:

```csharp
public sealed class FirstAdminOnly(AppDbContext db) : IRegistrationPolicy
{
    public async Task<bool> IsSelfRegistrationOpenAsync(CancellationToken ct = default) =>
        !await db.Users.AnyAsync(ct);   // open until the first account exists
}

builder.Services.AddScoped<IRegistrationPolicy, FirstAdminOnly>();
```

When the policy says closed:

| Path | Behaviour |
|---|---|
| `/register`, `POST …/register` | page shows "registration closed"; the API refuses |
| First external sign-in (no account for that e-mail) | back to `/login?error=registration_closed`; existing accounts can still link a provider |
| Login page | "Register" link is hidden |
| Invitation links, admin-created members, LDAP | unchanged |

The UI asks `GET api/user/registrationstatus` (WASM) or the policy directly (Server). Without a policy, nothing changes.

---

## Team Account Features (optional)

Team features are **opt-in**. When disabled (the default), nothing changes for solo-account apps — the UI pages and nav items simply don't appear. Enable them per project by following the steps below.

### What you get when enabled

| Route | Page |
|---|---|
| `/admin/team-settings` | Create / edit / delete your company team |
| `/admin/team-members` | List employees, add new member accounts |
| `/admin/team-invitations` | Generate invitation links (single-person or multi-use) |
| `/accept-invitation?token=…` | Public registration page for invited users |

The profile sidebar automatically shows an **Admin-Einstellungen** section for the team admin. Non-admin team members see a restricted nav (no Privacy / Billing items, no admin section).

---

### Setup — Blazor Server with Teams

#### 1. Extend your DbContext

Your `AppDbContext` must implement **both** `IAuthifyDbContext` and `ITeamDbContext`:

```csharp
using Authify.Application.Data;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

public class AppDbContext : IdentityDbContext<AppUser>, IAuthifyDbContext, ITeamDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    // ITeamDbContext
    public DbSet<Team> Teams { get; set; } = null!;
    public DbSet<TeamMember> TeamMembers { get; set; } = null!;
    public DbSet<TeamInvitation> TeamInvitations { get; set; } = null!;
}
```

#### 2. Register services (`Program.cs`)

Call `AddAuthifyServerTeams` **after** `AddAuthifyServerUI`:

```csharp
// Base auth (unchanged)
builder.Services.AddAuthifyServerUI<AppDbContext, AppUser>(options => { /* … */ });

// Enable team features
builder.Services.AddAuthifyServerTeams<AppDbContext, AppUser>();
```

#### 3. Add & run the migration

```bash
dotnet ef migrations add AddTeamFeatures --project YourHostProject
dotnet ef database update
```

---

### Setup — Blazor WebAssembly + separate API with Teams

#### 1. Backend — extend DbContext (same as above)

```csharp
public class AppDbContext : IdentityDbContext<AppUser>, IAuthifyDbContext, ITeamDbContext
{
    public DbSet<Team> Teams { get; set; } = null!;
    public DbSet<TeamMember> TeamMembers { get; set; } = null!;
    public DbSet<TeamInvitation> TeamInvitations { get; set; } = null!;
}
```

#### 2. Backend — register services (`Program.cs`)

```csharp
// Base (unchanged)
builder.Services.AddAuthifyApplication<AppDbContext, AppUser>(options => { /* … */ });

// Enable team features on the API side
builder.Services.AddAuthifyTeams<AppDbContext, AppUser>();
```

#### 3. Frontend — register services (`Program.cs` of the WASM project)

Call `AddAuthifyWasmTeams` **after** `AddAuthifyWasmUI`:

```csharp
// Base (unchanged)
builder.Services.AddAuthifyWasmUI(client =>
    client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));

// Enable team features in the UI
builder.Services.AddAuthifyWasmTeams(client =>
    client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));
```

#### 4. Add & run the migration

```bash
dotnet ef migrations add AddTeamFeatures --project YourApiProject
dotnet ef database update
```

---

### How the invitation flow works

1. Admin opens **Admin-Einstellungen → Einladungslinks** and creates a link
   - Optional: restrict to a specific e-mail address (single-person invite)
   - Optional: set a maximum number of uses (e.g. `10`) or leave unlimited
   - Optional: set an expiry (days) — default 7 days
2. Authify generates a **256-bit cryptographically random token** (URL-safe Base64, ~43 chars) — not guessable
3. The generated link looks like: `https://yourapp.com/accept-invitation?token=<token>`
4. The invited person opens the link, fills in their name, e-mail and password, and clicks **Team beitreten**
5. After success they are redirected to `/reset-password?…&invited=true` to confirm their password

---

### How admin-created member accounts work

The admin can also create accounts directly (**Mitarbeiter → Mitarbeiter hinzufügen**):
- Requires only **Full Name** and **E-Mail**
- A secure temporary password is auto-generated server-side
- The account is created with `EmailConfirmed = true` (no confirmation e-mail needed)
- The member logs in normally — they should use **Security Settings** to change their password

---

### Modularity guarantee

| Scenario | Behaviour |
|---|---|
| `AddAuthifyServerTeams` / `AddAuthifyWasmTeams` **not called** | `TeamFeatureOptions.IsEnabled = false`; all admin pages return early, nav items hidden, `NullTeamDataService` registered as fallback — no DI errors |
| `AddAuthifyServerTeams` / `AddAuthifyWasmTeams` **called** | `TeamFeatureOptions.IsEnabled = true`; all pages and nav items active |

Call order matters: always call the Teams extension **after** the base UI extension.

---

## LDAP / Active Directory Integration (optional)

LDAP support is an optional add-on that allows a team admin to connect a corporate Active Directory / LDAP server so that employees can log in with their domain credentials.

### How it works (Just-in-Time Provisioning)

No bulk import — users are **created on first login**:

1. User enters `hans@company.com` + domain password on the Authify login page
2. Authify extracts the domain (`company.com`) and looks up an active `LdapConfiguration` for that domain
3. If found: Authify performs a **Search-Bind** against the configured domain controller
   - Service account binds with `BindDn` + `BindPassword`
   - Searches for the user's DN via `SearchFilter` (e.g. `(&(objectClass=user)(mail={0}))`)
   - Re-binds with the found DN + the user's actual password
4. On success: a local ASP.NET Identity user is created (`IsLdapUser=true`, no password hash) and automatically assigned to the team via the `LdapConfiguration.TeamId`
5. On subsequent logins the existing local user is found and LDAP bind is re-verified

The `BindPassword` is stored encrypted using the ASP.NET Data Protection API — it is never returned in API responses.

### Setup — Blazor Server with Teams + LDAP

LDAP ist automatisch Teil von Teams — kein separater Aufruf nötig.

#### 1. Extend your DbContext

```csharp
public class MyDbContext : DbContext, IAuthifyDbContext, ITeamDbContext, ILdapDbContext
{
    public DbSet<ApplicationUser> Users { get; set; }
    public DbSet<Team> Teams { get; set; }
    public DbSet<TeamMember> TeamMembers { get; set; }
    public DbSet<InvitationLink> InvitationLinks { get; set; }
    public DbSet<LdapConfiguration> LdapConfigurations { get; set; }
}
```

#### 2. Register services (`Program.cs`)

```csharp
builder.Services
    .AddAuthifyServer<MyDbContext, ApplicationUser>(options =>
    {
        options.ConnectionString = builder.Configuration.GetConnectionString("Default")!;
    })
    .AddAuthifyServerTeams<MyDbContext, ApplicationUser>();  // LDAP wird automatisch mitaktiviert

builder.Services
    .AddAuthifyUI();
```

#### 3. Add & run the migration

```bash
dotnet ef migrations add AddTeamsAndLdap --project YourDataProject
dotnet ef database update
```

### Setup — Blazor WebAssembly + separate API with Teams + LDAP

#### Backend (`Program.cs`)

```csharp
builder.Services
    .AddAuthifyServer<MyDbContext, ApplicationUser>(options => { ... })
    .AddAuthifyServerTeams<MyDbContext, ApplicationUser>();  // LDAP inklusive
```

#### Frontend (`Program.cs` of the WASM project)

```csharp
builder.Services
    .AddAuthifyWasm(options => { options.BaseApiUrl = "https://your-api.com"; })
    .AddAuthifyWasmTeams(options => { options.BaseApiUrl = "https://your-api.com"; }); // LDAP inklusive

builder.Services
    .AddAuthifyUI();
```

### Using the LDAP admin UI

Once Teams are enabled, team admins see a new **"LDAP / Active Directory"** entry in the Admin Settings section of the profile navigation. From there they can:

- Create one or more LDAP configurations (multiple domains supported)
- Set the domain (e.g. `company.com`), DC host, port, Base DN, Bind DN, search filter
- Toggle SSL / LDAPS
- Test the connection with a live button (shows found entries)
- Enable / disable individual configurations without deleting them

### Modularity guarantee

If `AddAuthifyServerTeams` / `AddAuthifyWasmTeams` are **not** called:

- `NullLdapService` is registered — `GetConfigurationForDomainAsync` always returns `null`
- Login flow skips LDAP entirely with zero overhead
- The LDAP nav item and admin page are hidden from all users

---

## Project Structure

```
Authify.sln
├── Authify.Core            → Shared models, interfaces, DTOs
├── Authify.Application     → Business logic, Identity, EF Core
├── Authify.Api             → ASP.NET Core backend REST API
├── Authify.UI              → Razor Class Library (pages + components + CSS)
├── Authify.Client.Wasm     → WASM integration (services, auth state)
└── Authify.Client.Server   → Blazor Server integration (controllers, cookie auth)
```

---

## License

Authify is source-available under the [PolyForm Shield License 1.0.0](LICENSE.md): you may use, self-host and change it, also commercially for your own work, but not to offer a product that competes with Authify or with a product of the licensor. This is not an OSI open-source license.

---

*This README was automatically generated with the assistance of GitHub Copilot.*
