# Markazor

**Markazor is a browser-first, self-owned Blazor WebAssembly site framework for articles and static publishing on GitHub and Azure Static Web Apps.**

Markazor generates complete public HTML at build time, with a Blazor WebAssembly Studio for setup, settings, and writing, and an Azure Functions setup/auth API. `Markazor.SourceGen` indexes public Markdown; the packaged static builder renders the shared reader components with article content and search/share metadata. After the first Azure Static Web Apps deployment, the rest of the setup and daily writing flow can happen from the browser.

Your repository holds the site source, articles, media and settings. Studio saves unsent work in this browser and writes to GitHub only when you request it. Public pages are generated from `posts/`. The default site and its offline cache exclude `drafts/`, including draft images. Anyone who can read the repository can still read those files on GitHub.

Keep content outside the generated `src/` tree. Store public media in `assets/` and site overrides and settings in `public/`. The site uses standard Blazor and Functions projects that you can customize locally.

## Quick Start

### 1. Create a Site Repository

Use the [Markazor.Template](https://github.com/cloris-chan/Markazor.Template) GitHub template.

Or create a site locally:

```powershell
dotnet new install Markazor.Templates
dotnet new markazor-site -n MarkazorSite
cd MarkazorSite
```

If you created the site locally, push it to GitHub before creating the Static Web App.

### 2. Create Azure Static Web Apps

Create an Azure Static Web Apps resource for the site repository. Choose the **Blazor** build preset. For a site named `MarkazorSite`, use:

```text
app_location: src/MarkazorSite.Web
api_location: src/MarkazorSite.Functions
output_location: wwwroot
```

For a differently named site, replace `MarkazorSite` with your site name.

Wait for the first deployment to complete.

### 3. Finish Setup in the Browser

Open `/studio/setup` on the deployed site, or choose **Setup** in Studio. Follow the four numbered steps:

1. **Create a GitHub App.** The Create App button fills in the required settings. Paste the app's public Client ID into Setup.
2. **Add the secret to Azure.** In your GitHub App, open **Credentials → Client secrets → New secret** and create a secret. Save its value as `GITHUB_APP_CLIENT_SECRET` under the Static Web App's **Settings → Environment variables**, then choose **Check again** in Setup.
3. **Connect your repository.** Install the app on the site repository and choose **Authorize GitHub**.
4. **Save settings and start writing.** Open Settings, enter your site details and repository, then Save Settings. Wait for deployment, return to Setup, and Check again to enable Write.

The Client ID carries over to Settings in the same browser. A separate `MARKAZOR_AUTH_COOKIE_SECRET` is optional. Keep secrets in Azure environment variables.

For field examples and help with each step, see the [User Guide](https://github.com/cloris-chan/Markazor/blob/main/docs/user-guide.md#3-finish-setup-in-studio).

## How It Works

### Site Creation and First Setup

Both creation paths produce a user-owned site repository. Azure deploys that repository first, then Studio Setup guides GitHub App authorization before Studio Settings and Write handle public settings and writing.

```mermaid
flowchart LR
    T["Use template<br/>Markazor.Template"] --> R["User-owned<br/>site repository"]
    N["dotnet new<br/>markazor-site"] --> R
    R --> A["Azure Static Web Apps<br/>first deployment<br/>src/*.Web + src/*.Functions"]
    A --> S["/studio/setup<br/>GitHub App + SWA secret"]
    S --> M["/studio/settings<br/>save public settings"]
    M --> E["/studio/write<br/>write content"]
```

The Static Web Apps secret step is intentionally explicit. Markazor does not ask for broad Azure permissions and does not mutate the Azure management plane from the site.

### Build-Time Site Assembly

Generated Web projects opt into `MarkazorEnableSiteBuild`. During build, Markazor assembles the final web root under `src/{SiteName}.Web/obj/<Configuration>/<TargetFramework>/markazor/site/`, then lets the Blazor Static Web Assets pipeline publish that tree as `wwwroot`.

```mermaid
flowchart LR
    P["public/**<br/>user overlay"] --> G["generated site root<br/>obj/.../markazor/site"]
    A["assets/**<br/>repository media"] --> G
    C["posts/**<br/>public Markdown"] --> SG["Markazor.SourceGen<br/>content index"]
    C --> G
    D["Markazor defaults<br/>index, manifest, service worker,<br/>staticwebapp.config.json"] --> G
    S["public/markazor.settings.json"] --> G
    S --> F["Functions publish output<br/>settings copy"]
    SG --> W["Blazor WebAssembly app"]
    G --> O["Azure SWA output<br/>wwwroot"]
```

`public/**` is copied first, then Markazor fills missing shell files from package defaults. Repository assets are published under `/assets/**`, public Markdown is staged under `/_markazor/content/**`, and drafts are excluded from both publish output and service worker assets. Public routes receive physical `index.html` files containing the full reader page. Studio and Setup retain the application shell.

### Daily Writing and Publishing

Studio Write uses the live GitHub repository tree as its source of truth. Public pages use the last deployed build-time index, so a successful browser commit becomes visible after Azure Static Web Apps rebuilds and deploys the site.

Write uses a styled Markdown editor powered by Muya. Studio can recover unsaved text, metadata and pending images from IndexedDB. A draft save puts new images in `drafts/assets/`. Publishing copies the referenced images to `assets/` and updates the article in the same commit. See [writing and recovery](docs/user-guide.md#4-write-your-first-post).

```mermaid
sequenceDiagram
    participant B as Browser /studio/write
    participant GH as GitHub API
    participant R as User repo
    participant W as SWA workflow
    participant SG as Markazor.SourceGen
    participant S as Azure Static Web Apps

    B->>GH: Save Markdown or publish drafts
    GH->>R: Create ordinary Git commit
    R->>W: Push triggers deployment workflow
    W->>SG: Build Web project and generate content index
    SG-->>W: Public articles index
    W->>S: Deploy static app and Functions API
    S-->>B: Public reader updates after deployment
```

Studio checks file revisions before writing and shows a comparison when a newer version is available. Selected drafts keep the exact versions the author reviewed. Publishing validates public paths against the target branch and commits a batch atomically. Studio links the resulting commit and [checks deployment separately](docs/user-guide.md#check-a-deployment).

### Ownership and Secret Boundaries

Markazor keeps secrets in Azure Static Web Apps environment variables, public settings in the repository, and browser authorization scoped to the selected GitHub App installation.

| Boundary | Contains | Write path |
|---|---|---|
| User browser | Temporary GitHub App Client ID, short-lived access token, protected refresh cookie and local drafts in IndexedDB | Contacts Functions for setup and authentication, then uses GitHub for repository operations. Studio keeps authentication data out of recovery records. |
| Azure Static Web Apps | Functions API, `GITHUB_APP_CLIENT_SECRET`, `MARKAZOR_AUTH_COOKIE_SECRET` | Exchanges OAuth codes and issues/verifies protected cookies. |
| GitHub App | Selected repository, Contents read/write and optional Actions read permission | Grants the authorized account scoped repository access. |
| GitHub repository | posts, drafts, assets, `public/markazor.settings.json`, public overlays, source code, workflow | Receives ordinary commits for content, assets, and public settings changes. |

The GitHub App Client ID is not a secret and can be stored in `public/markazor.settings.json`. The Client Secret belongs in Static Web Apps environment variables. `MARKAZOR_AUTH_COOKIE_SECRET` is recommended as a separate long random value for OAuth cookie protection.

## Repository Model

Generated sites use fixed repository-root folders:

```text
src/{SiteName}.Web/        Blazor WebAssembly reader and Studio UI
src/{SiteName}.Functions/  Azure Functions API for setup status and GitHub OAuth
posts/                     Public posts, created when content is written
drafts/                    Unpublished Markdown files
drafts/assets/             Staged draft images excluded from site output
assets/                    Public media and site icon
public/                    Public web root overlay and markazor.settings.json
```

The starter template begins with the source skeleton only. Content roots, assets, and `public/markazor.settings.json` are created later by Studio Write and Studio Settings, which keeps template updates away from user-owned content.

Generated Web projects do not keep a source-controlled `wwwroot`. The final web root is built from `public/**`, repository assets, public Markdown, and Markazor package defaults during build.

## Packages

| Package | Purpose |
|---|---|
| `Markazor` | Main runtime package, UI, client services, build targets, and analyzer packaging. |
| `Markazor.Core` | Shared contracts, setup settings, GitHub client, and content path policy. |
| `Markazor.Api` | Functions-side GitHub OAuth, setup status, and endpoint implementation. |
| `Markazor.SourceGen` | Incremental source generator for public Markdown metadata. |
| `Markazor.Themes` | Built-in theme registry and build-time theme output. |
| `Markazor.Templates` | `dotnet new` template package. |

For an existing site, follow the [package upgrade guide](docs/user-guide.md#7-package-upgrades) to update the Web and Functions projects together.

### Custom Studio integrations in 0.4.0

- Pass a `MarkazorDraftSelection` for each batch item, including its repository, branch, path and blob SHA. Keep the SHA from selection until the author reviews a different version.
- Load settings with `IMarkazorSettingsSyncService.LoadAsync` and pass its `Version` to `SaveAsync`. Use the returned version for subsequent edits. Handle a failed load separately from an absent file.
- Register Studio through `AddMarkazor` to provide the Markdown image and deployment services. The `MarkazorEditorService` constructor now takes `IMarkazorMarkdownImages`. Custom content catalogs expose a nullable `Warning` when a refresh cannot be verified.
- Keep the file SHA for concurrency checks and use `CommitSha` for commit links and deployment tracking.

## Local Verification

Pushing a tag such as `vX.Y.Z` or `vX.Y.Z-preview.1` sets the release version for the assemblies, NuGet packages and generated site template. No version bump in the project files is needed. Local builds and the verify workflow use the .NET SDK default when no version is supplied. A manual release from a branch requires an explicit version.

Source projects, tests, and the MinimalSite sample use `ProjectReference` to build against this checkout. The root `Directory.Packages.props` manages third-party package versions. Generated site repositories use NuGet references to `Markazor`, `Markazor.Api`, and `Markazor.Themes`; `Markazor.Core` is supplied through their package dependencies.

The verify workflow also runs weekly on Monday at 06:17 UTC. It audits direct and transitive NuGet dependencies and the npm lockfile before building. Use the .NET 10 SDK and Node.js 24 to reproduce the checks locally.

```powershell
dotnet restore Markazor.slnx --force --no-http-cache -p:NuGetAudit=true -p:NuGetAuditMode=all
npm --prefix src/Markazor audit
dotnet build Markazor.slnx -c Release --no-restore
dotnet test Markazor.slnx -c Release --no-build
node --test tests/service-worker.test.mjs
npm --prefix src/Markazor exec -- playwright install chromium firefox webkit
npm --prefix src/Markazor run test:editor
$version = dotnet msbuild src/Markazor.Core/Markazor.Core.csproj -getProperty:PackageVersion -nologo
./build/Pack-Markazor.ps1 -Version $version
./build/Test-MarkazorTemplate.ps1 -Version $version -PackageSource artifacts/packages
node --test tests/studio-published.test.mjs
```
