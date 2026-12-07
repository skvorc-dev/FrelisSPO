# Build and publish documentation

The documentation uses [DocFX](https://dotnet.github.io/docfx/) and GitHub Pages.

## Build locally

Install a supported .NET SDK and run from the repository root:

```bash
dotnet tool install -g docfx
docfx docfx.json
```

The generated static website appears in `_site/`.

## Deployment

The `Publish documentation` GitHub Actions workflow publishes the site on every push to `main` that changes `site/`, `branding/` or `docfx.json`; it can also be run by hand from **Actions → Publish documentation → Run workflow**. A fork needs **Settings → Pages → Source: GitHub Actions** once.

Custom domain: `spo.frelis.dev`. Register the subdomain as a CNAME to `skvorc-dev.github.io` with the authoritative DNS host. In **Settings → Pages**, enter the same custom domain; wait until DNS and certificate provisioning have completed before enforcing HTTPS.

A checked-in CNAME file does not configure the domain when using GitHub Actions for Pages. The custom domain must be configured in repository settings.
