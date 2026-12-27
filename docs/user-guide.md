# User Guide

Create a repository, deploy it to Azure, then finish setup in Studio. You need access to the GitHub account or organization that owns the repository and to your Azure Static Web App.

## 1. Create a Site Repository

Open [Markazor.Template](https://github.com/cloris-chan/Markazor.Template), choose **Use this template → Create a new repository**, and give your site repository a name.

If you prefer working locally:

```powershell
dotnet new install Markazor.Templates
dotnet new markazor-site -n MarkazorSite
cd MarkazorSite
```

Push the generated site to GitHub before continuing. In Visual Studio, choose **Markazor Site**, set the solution name, and keep **Create in new folder** enabled.

The starter has no posts or settings file yet. Studio creates these when you save settings and write your first draft.

## 2. Deploy to Azure

In the [Azure portal](https://portal.azure.com/), create a **Static Web App**. Choose **GitHub** as the source and select your site repository and deployment branch, usually `main`.

Under **Build Details**, choose the **Blazor** preset and replace its paths with:

| Azure field | Value for a site named `MarkazorSite` |
|---|---|
| App location | `src/MarkazorSite.Web` |
| API location | `src/MarkazorSite.Functions` |
| Output location | `wwwroot` |

Use the actual folder names from your repository if your site has a different name. See Microsoft's [Blazor deployment guide](https://learn.microsoft.com/en-us/azure/static-web-apps/deploy-blazor) for the portal steps.

Create the resource, then open your GitHub repository's **Actions** tab. Wait for the Azure Static Web Apps workflow to succeed. In Azure, open the site's URL from **Overview**.

You can now open `https://your-site.azurestaticapps.net/studio/setup`, or choose **Setup** in Studio. No GitHub sign-in is needed to view Setup.

## 3. Finish Setup in Studio

Follow the four numbered steps on the Setup page. Its header shows your next action, and **Check again** reloads the connection checks.

### Step 1. Create a GitHub App

A GitHub App gives Studio permission to save files to your site repository.

1. In Setup, choose **Create App** for a repository owned by your personal account. The link fills in the site URLs and permissions.
2. On GitHub, choose a unique app name and select **Create GitHub App**. If GitHub says the name is taken, add your account name.
3. On the app's **General** page, copy **Client ID** and paste it into Setup's **GitHub App Client ID** field. **App ID** is a separate value.

For an organization-owned repository, create the app in that organization. Use **Create Org App** when Setup shows it, or go to the organization's **Settings → Developer settings → GitHub Apps → New GitHub App** and enter the values below. GitHub's [registration guide](https://docs.github.com/en/apps/creating-github-apps/registering-a-github-app/registering-a-github-app) explains account and organization registration.

Expand **App settings and organization setup** in Setup to copy your site's exact URLs. For manual registration:

| GitHub field | Value |
|---|---|
| Homepage URL | Your deployed site URL |
| Callback URL | Your site URL followed by `/studio/setup/github-callback` |
| Setup URL | Your site URL followed by `/studio/setup` |
| Redirect on update | Enabled |
| Request user authorization during installation | Unchecked; authorize from Setup in step 3 |
| Webhook / Active | Unchecked |
| Repository permissions / Contents | Read and write |
| Where can this app be installed? | Only on this account |

Leave the other options at their defaults. Setup remembers the public Client ID in this browser and carries it into Settings. It becomes part of your site's public settings when you save.

### Step 2. Add the Secret to Azure

1. In your GitHub App, open **Credentials → Client secrets** and select **New secret**. Create the secret, then copy its value.
2. In Azure, open your **Static Web App → Settings → Environment variables**. Choose **Production** for the live site, or the matching environment if you are setting up a preview.
3. Choose **+ Add** and enter:

   | Field | Value |
   |---|---|
   | Name | `GITHUB_APP_CLIENT_SECRET` |
   | Value | The Client secret copied from GitHub |

4. Select **Apply**, then **Apply** again to save the change.
5. Return to Setup and choose **Check again**. Step 2 should show **Secret found**.

The Client ID is public; the Client secret stays in Azure. Do not paste the secret into Studio Settings or commit it to GitHub. See [Azure environment variables](https://learn.microsoft.com/en-us/azure/static-web-apps/application-settings) for the current portal workflow.

Optional: add `MARKAZOR_AUTH_COOKIE_SECRET` in the same environment with a separate long, random value. Markazor uses it to protect sign-in cookies. If omitted, the Client secret is used instead; it does not block setup.

### Step 3. Connect Your Repository

1. In your GitHub App's settings, open **Install App** and install it on the account that owns your site repository.
2. Choose **Only select repositories**, select the repository you deployed to Azure, and finish installing. GitHub's [installation guide](https://docs.github.com/en/apps/using-github-apps/installing-your-own-github-app) covers this step.
3. Return to Setup and choose **Authorize GitHub**. Sign in with a GitHub account that has write access to the repository and approve the request.

Installing the app gives it repository access. Authorizing GitHub signs this browser in to Studio. After GitHub returns you to Setup, step 3 should show **Signed in** and **Open Settings** should be enabled.

### Step 4. Save Settings and Start Writing

Choose **Open Settings** and fill in your site's details. Setup carries over your Client ID, and Settings suggests the deployed site URL and branch.

| Studio field | What to enter |
|---|---|
| Site Base URLs | Your deployed site URL; put the primary URL first |
| Site Title | The name readers will see |
| Site Description | A short description of your site |
| GitHub App Client ID | The public Client ID from step 1 |
| Repository Owner | For `github.com/alex/journal`, enter `alex` |
| Repository Name | For `github.com/alex/journal`, enter `journal` |
| Default Branch | The branch Azure deploys, usually `main` |
| Theme | Keep **Fieldnotes** to use the built-in theme |

A PNG **Site Icon** is optional (up to 512 KB). It is saved to `assets/site-icon.png`.

Choose **Save Settings** to update `public/markazor.settings.json`. Settings loads the current file from the repository and branch you are editing. When you also choose a new icon, Studio checks both files and saves them in one commit. Saving text alone leaves the icon untouched. If the settings already match and you did not select an icon, Studio skips the commit.

If another author has changed the files, compare the two versions. **Use GitHub settings** replaces your edits and clears the selected icon. **Keep my edits for review** keeps your form and lets you adjust it before saving against the version you reviewed.

After a change, [check the deployment](#check-a-deployment), then choose **Check setup** or return to `/studio/setup` and select **Check again**. When repository checks pass, the page shows **Ready to write** and enables **Open Write**.

## 4. Write Your First Post

1. Open **Write** and expand **New draft**.
2. Enter a title, review the suggested slug and select **New Draft**. The slug becomes part of the public URL.
3. Write in the article editor. Open **Document details** to edit the title, slug, path and other fields.
4. Choose **Save** to commit the draft to GitHub. Choose **Publish** when you want to move it into `posts/`. You can publish directly from the editor.
5. Follow the commit link and use **Check deployment** to verify the public site.

### Keep a browser copy

Studio automatically saves unsent edits in IndexedDB after a short pause. Wait for **Saved in this browser** before closing the tab. The copy includes your text, document fields, path, starting GitHub revision and referenced images awaiting upload. Each tab keeps a separate copy. Renaming a new draft does not create a second one.

On the same site, in the same browser profile, sign in with the same GitHub account and open **Write** for the original repository and branch. **Unsaved browser copies** shows the title, path and save time. Choose **Restore** to resume editing or **Discard copy** to remove that version. Restoring makes no commit. Saving, publishing or deleting successfully clears the corresponding browser copy.

If the account, repository or branch changes, Studio keeps the previous browser copy. Return to the original account and branch and choose **Refresh** to resume. If GitHub cannot confirm the original account, keep the tab open until it can be verified.

Browser storage can be cleared or run out of space. Copies remain on that device after you close the tab, so take care on shared computers. Clearing site data can erase unsaved work. If a warning appears, keep the tab open and save your work to GitHub or copy it elsewhere. Reinsert missing images or remove their references before saving.

### Review changes before publishing

The folder determines the read-only status in **Document details**. New drafts belong directly under `drafts/`. Saving an article in `posts/` keeps it public. Before a public write, Studio checks the slug, category and each tag against the same path rules as the site build. Chinese names are supported. Use at most 120 characters per segment and avoid slashes, trailing dots or spaces, and reserved filenames. For example, replace a tag like `CI/CD` with `CI-CD`. Studio checks for duplicate routes across the current branch, including names that differ only by case. You can still save a draft while correcting a public route warning.

To publish several drafts at once, select the versions you have reviewed, save any changes in the open draft, then choose **Publish selected**. Only selected drafts visible under the current filter are included. If a file changed, disappeared or would replace a published file, the whole batch stops. Review the affected files and select them again.

When GitHub has a newer version, Studio keeps your input for comparison. **Use GitHub version** discards local edits after confirmation. **Save editor over latest** updates the reviewed version and keeps a draft unpublished. **Create draft copy** keeps the local text in a new draft for you to review and save. If you want to delete a changed file, load the current version and confirm **Delete** again.

The article filter searches titles and paths. If a list refresh fails after a commit, use **Refresh** to reload the list. You can check the commit link before trying another write.

### Insert and format content

Select text to show tools for bold, italic, strikethrough, inline code and links. Use **Insert** to add a heading, list, quote, table, code block or divider. You can also type `/` in an empty paragraph, then type a block name and press **Enter**. Hover over a block or tap it on a touch screen to reveal its handle. Use the handle to change the block type, duplicate it, add a paragraph or delete it.

Type `## ` to start a section heading and `- ` to start a list. **Ctrl/Cmd+B** and **Ctrl/Cmd+I** toggle bold and italic. The magnifying glass searches the current article. **Enter** finds the next match and **Escape** closes search. On small screens, the toolbar uses icons for the same actions.

Use **Image** to insert a URL or upload a local PNG, JPEG, WebP or GIF up to 8 MB. You can also paste or drop an image into the editor. Only actual image references trigger an upload. Removing the image from the document before saving cancels that upload. A path inside a code example does not count.

- **Draft images** go into `drafts/assets/` on **Save**. Studio loads them from GitHub when you reopen the draft. The default build excludes them from the website and offline cache. In a public repository anyone can still read the files on GitHub.
- **Publishing** copies referenced draft images into `assets/` and updates their image links in the same commit as the article. The original draft images remain available to other drafts. An unavailable source image or a conflicting destination blocks publication.
- **Public images** in `assets/` are included in the next deployment even if only a draft links to them. This includes uploads saved with an already published article. Existing images and links stay in place. External URLs remain under the control of their hosts.

The editor keeps articles as Markdown files. Opening an article alone does not change it. After editing, Markdown spacing and table formatting may be normalized while preserving the content.

### Check a deployment

A successful write gives you a GitHub commit link. Changes confined to drafts do not update public pages. For a public article or settings change, use **Check deployment** or **Open Actions**. Checking the result does not submit the change again.

Studio shows **Live on the production site** when the primary site serves the matching build identifier. Markazor derives it from the repository, branch and commit of a GitHub push and writes it to `/_markazor/revision.txt`. Studio reads this file directly from the production origin, bypassing the offline cache.

For the standard Azure Static Web Apps workflow, Studio can also report a pending or failed run for the exact branch and commit. This check uses the GitHub App's optional [**Actions** read permission](https://docs.github.com/en/rest/actions/workflow-runs#list-workflow-runs-for-a-repository). If the workflow is custom, run data is inaccessible or the production version cannot be confirmed, Studio shows **Deployment status unknown**. Open Actions and check which commit the deployment used. Open Studio on the primary site to verify the live version.

## 5. Content Layout

The default site uses these folders once you save content or settings.

```text
posts/
  your-post.md
drafts/
  your-draft.md
  assets/
    draft-image.png
assets/
  uploaded-image.png
public/
  markazor.settings.json
  styles/
    site.css
  scripts/
    site.js
```

The default build publishes articles from `posts/**`. It excludes all of `drafts/**`, including staged images.

Repository assets under `assets/**` are published to `/assets/**`. Public Markdown is staged internally under `/_markazor/content/**`, so reader routes like `/posts/{slug}` do not collide with raw Markdown files. The build also renders complete HTML for public pages, including the article body, title, contents links, and metadata. Taxonomy and pagination use path-based routes such as `/tags/design` and `/posts/page/2`.

Set the article title in **Document details** and start body sections with `##`. The editor follows the reading theme. Published articles use the site's safe Markdown renderer. Diagram and math fences remain code blocks. The UI and dates currently use English.

`public/**` is the user-owned web root overlay. Use `public/styles/site.css` and `public/scripts/site.js` for ordinary customization without replacing the shell. A replacement `index.html` must retain `#app` and the resources needed by the application. The builder derives public pages and the Studio/Setup shell from it, adds the reader enhancement module, and preserves deployment headers and route rules while applying the static route contract. Public assets cannot occupy a generated page's `index.html` path.

These `public/**` paths are reserved and rejected:

- `public/_framework/**`
- `public/_content/**`
- `public/_markazor/**`
- `public/assets/**`
- `public/service-worker-assets.js`

Keep the Web project under `src/{SiteName}.Web` so the build can locate the repository root.

## 6. PWA Updates

The public site is a PWA. When a new deployment installs a waiting service worker, Markazor shows a reload prompt.

Reload deliberately stays manual so editing sessions are not interrupted.

## 7. Package Upgrades

In your site's `Directory.Packages.props`, update **`Markazor`, `Markazor.Api`, and `Markazor.Themes` together** to the same release. The packages bring in `Markazor.Core` automatically. Installing a new version of `Markazor.Templates` only affects sites you create later.

Check the Blazor packages against the [site template](https://github.com/cloris-chan/Markazor.Template/tags) for the target release. Keep them on the same patch. To upgrade a default 0.3.1 site to 0.4.0, update these five entries in the existing `ItemGroup`. Keep any newer compatible Blazor patch you already use.

```xml
<PackageVersion Include="Markazor" Version="0.4.0" />
<PackageVersion Include="Markazor.Api" Version="0.4.0" />
<PackageVersion Include="Markazor.Themes" Version="0.4.0" />
<PackageVersion Include="Microsoft.AspNetCore.Components.WebAssembly" Version="10.0.16" />
<PackageVersion Include="Microsoft.AspNetCore.Components.WebAssembly.DevServer" Version="10.0.16" />
```

Run these checks from the site repository root, substituting your solution name.

```powershell
dotnet restore MarkazorSite.slnx
dotnet build MarkazorSite.slnx -c Release --no-restore
```

If restore reports `NU1605`, check for a direct reference that still pins an older package, especially `Markazor.Themes`. For `NU1903`, follow the linked advisory and update the affected package or the dependency that brings it in. Keep NuGet auditing enabled.

When the checks pass, commit the version changes and push to the branch Azure deploys.

For an existing GitHub App, set its Callback URL to `/studio/setup/github-callback` and its Setup URL to `/studio/setup` on your deployed site origin. These registration values must match the URLs shown in Studio Setup.

For template structure changes, compare the target version of `cloris-chan/Markazor.Template` with your site repository and merge the relevant changes manually. Keep your existing `posts/`, `drafts/`, `assets/`, and `public/` files.

Existing `assets/` files remain public. There is no automatic move or deletion. Sites with custom build steps should exclude all of `drafts/` from uploads. If you customized the service worker, bypass the cache for `/_markazor/revision.txt`. A custom workflow can supply the standard [GitHub push variables](https://docs.github.com/en/actions/reference/workflows-and-actions/variables) to the web build so Studio can verify the deployed version.

Stable template releases update the template repository's `main` branch. Prerelease templates update the separate `preview` branch, which is rooted at the repository's initial commit and does not inherit a previous stable skeleton. The `main` branch therefore remains on the latest stable skeleton, and template repository tags align with their package versions.

The versionless NuGet commands in this guide resolve stable packages. To test a prerelease in a new site, run `dotnet new install Markazor.Templates@<version>` with the exact prerelease version.

## Troubleshooting

| What you see | What to do |
|---|---|
| Setup cannot load, or says it could not reach the API | Check the latest Azure workflow in GitHub Actions. Confirm both the Web and Functions projects deployed with the paths in section 2, then choose Check again. Error details contains the technical response. |
| GitHub rejects the app name | Choose a unique name, for example by adding your GitHub account name. |
| Step 2 still says Secret needed | Check the environment you selected in Azure and the exact name `GITHUB_APP_CLIENT_SECRET`. Apply the change, then Check again. |
| GitHub rejects the callback URL | Use the full Callback URL shown in Setup, including `/studio/setup/github-callback`, on the same site origin. Update the app registration if the site's URL changed. |
| Authorization fails or was cancelled | Return to Setup and try again. Confirm that the Client ID and Azure Client secret belong to the same GitHub App. Use Client ID, not App ID. |
| Open Settings is disabled | Complete steps 1–3. If authorization expired, authorize GitHub again. |
| Settings saved, but Write is still unavailable | Wait for the settings deployment to succeed, then return to Setup and Check again. |
| Repository access fails | Check owner/name in Settings and install the app on that repository in step 3. |
| Write permission fails | Set the app's Contents permission to Read and write, approve any updated installation permissions, then authorize with an account that can write to the repository. Branch protection may also require changes through a pull request. |
| Branch access fails | Use an existing branch and the same branch Azure deploys. |
| Public site still shows old content | Open the commit link and check its Azure workflow in Actions. Use **Check deployment** from the primary site. If the site is live but the open page is stale, accept the PWA update. |
| A new title is missing in Write | Choose **Refresh**. A warning means the list or an article title could not be verified. Check GitHub before resubmitting a write. |
| A local draft is missing | Verify the browser profile, site origin, GitHub account, repository and branch. A cleared browser store cannot be recovered from GitHub unless you saved a copy there. |

If the browser cannot remember the Client ID, paste it into Settings once more before saving. Your saved public settings will supply it after deployment.
