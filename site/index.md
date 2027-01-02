---
title: Frelis SPO — Modern ORM for .NET
---

<div class="spo-home">

<div class="spo-notice">
<strong>In development: no stable release yet.</strong> Development builds are GitHub pre-releases; see the <a href="status.md">development status</a> and <a href="comparison.md">feature comparison</a> for what is tested. Source and updates live in the <a href="https://github.com/skvorc-dev/FrelisSPO" target="_blank" rel="noopener noreferrer">GitHub repository ↗</a>.
</div>

<section class="spo-hero">
<div class="spo-hero-copy">
<span class="spo-pill">Open Source · Early Development</span>
<a href="https://github.com/skvorc-dev/FrelisSPO/pulls?q=is%3Apr+is%3Amerged" target="_blank" rel="noopener noreferrer" class="spo-pill">Reviewed by CodeRabbit ↗</a>

# Frelis SPO

<p class="spo-hero-lead">Modern ORM for .NET with source-generated models and an ObjectSpace unit-of-work API. SQLite and PostgreSQL support Native AOT; the SQL Server provider is experimental.</p>
<div class="spo-hero-actions">
<a href="first-steps.md" class="spo-btn-azure">First steps</a>
<a href="coming-from-ef-core.md" class="spo-btn-outline">Coming from EF Core</a>
<a href="benchmarks.md" class="spo-btn-outline">Benchmarks</a>
<a href="https://github.com/skvorc-dev/FrelisSPO" target="_blank" rel="noopener noreferrer" class="spo-btn-outline">GitHub ↗</a>
</div>
</div>
<div class="spo-hero-code">
<div class="spo-code-bar"><span>Quickstart · Template CLI</span><span>first-steps.md</span></div>
<pre><code class="lang-text">dotnet new install \
  ./Frelis.SPO.Templates.*.nupkg
dotnet new spo-app -n Notes
dotnet restore Notes \
  --source https://api.nuget.org/v3/index.json \
  --source /path/to/local/feed
dotnet run --project Notes --no-restore</code></pre>
</div>
</section>

<section>
<div class="spo-section-head">
<h2>Frelis SPO family</h2>
<p>Components inside the same repository and brand identity.</p>
</div>
<div class="spo-family-grid">
<article class="spo-card">
<div class="spo-card-top">
<img src="assets/family/core.svg" alt="" width="28" height="28" />
<span class="spo-badge">Pre-release</span>
</div>
<h3>Frelis SPO</h3>
<p>The ORM core: source-generated models, ObjectSpace unit-of-work, migrations, multi-tenancy, and providers for SQLite, PostgreSQL, and SQL Server (experimental).</p>
<div class="spo-card-links">
<a href="first-steps.md">First steps →</a>
<a href="provider-guide.md">Provider guide</a>
<a href="status.md">Status</a>
</div>
</article>

<article class="spo-card">
<div class="spo-card-top">
<img src="assets/family/server.svg" alt="" width="28" height="28" />
<span class="spo-badge">Experimental</span>
</div>
<h3>SPO MiddleTier</h3>
<p>A remote ObjectSpace over HTTP and JSON, experimental, in the same repository.</p>
<div class="spo-card-links">
<a href="middle-tier.md">MiddleTier docs →</a>
</div>
</article>

<article class="spo-card">
<div class="spo-card-top">
<img src="assets/family/webapi.svg" alt="" width="28" height="28" />
<span class="spo-badge spo-badge-planned">Planned</span>
</div>
<h3>SPO WebAPI</h3>
<p>OData and GraphQL endpoints, planned after <code>10.0.0-preview.1</code>, also in this repository.</p>
<div class="spo-card-links">
<span class="spo-muted-note">No public docs yet</span>
</div>
</article>
</div>
</section>

<section>
<div class="spo-section-head">
<h2>Documentation topics</h2>
<p>Browse by area here or use the full grouped navigation in the sidebar.</p>
</div>
<div class="spo-hub-grid">
<article class="spo-card">
<h3>Getting started</h3>
<ul class="spo-hub-list">
<li><a href="first-steps.md">First steps</a></li>
<li><a href="coming-from-ef-core.md">Coming from EF Core</a></li>
<li><a href="status.md">Development status</a></li>
<li><a href="comparison.md">Feature comparison</a></li>
</ul>
</article>

<article class="spo-card">
<h3>Databases &amp; platforms</h3>
<ul class="spo-hub-list">
<li><a href="postgresql.md">PostgreSQL</a></li>
<li><a href="sql-server.md">SQL Server</a></li>
<li><a href="shipping-sqlite-apps.md">Shipping an app on SQLite</a></li>
<li><a href="aot.md">Trimming and Native AOT</a></li>
</ul>
</article>

<article class="spo-card">
<h3>Modelling &amp; querying</h3>
<ul class="spo-hub-list">
<li><a href="querying.md">Querying</a></li>
<li><a href="associations.md">Associations</a></li>
<li><a href="inheritance.md">Inheritance mapping</a></li>
<li><a href="bulk.md">Bulk update and delete</a></li>
</ul>
</article>

<article class="spo-card">
<h3>ObjectSpace &amp; persistence</h3>
<ul class="spo-hub-list">
<li><a href="objectspace.md">ObjectSpace</a></li>
<li><a href="tracking.md">Change tracking</a></li>
<li><a href="transactions.md">Transactions and concurrency</a></li>
<li><a href="nested.md">Nested ObjectSpace</a></li>
</ul>
</article>

<article class="spo-card">
<h3>Multi-tenancy &amp; security</h3>
<ul class="spo-hub-list">
<li><a href="tenant-mode.md">Tenant mode</a> &amp; <a href="company-mode.md">Company mode</a></li>
<li><a href="security.md">Security</a></li>
<li><a href="passkeys.md">Passkeys</a> &amp; <a href="authenticator.md">Authenticator</a></li>
<li><a href="audit.md">Audit trail</a></li>
</ul>
</article>

<article class="spo-card">
<h3>Migrations, tooling &amp; speed</h3>
<ul class="spo-hub-list">
<li><a href="migrations.md">Migrations</a> &amp; <a href="existing-databases.md">Existing databases</a></li>
<li><a href="tooling.md">Entity and migration tooling</a></li>
<li><a href="mcp.md">MCP server</a></li>
<li><a href="benchmarks.md">Benchmarks</a> &amp; <a href="performance.md">Speed</a></li>
</ul>
</article>
</div>
</section>

<section>
<div class="spo-section-head">
<h2>AI &amp; agent tooling</h2>
<p>Local tooling and machine-readable Markdown for editors, assistants, and scripts.</p>
</div>
<div class="spo-two-grid">
<article class="spo-card">
<div class="spo-card-top">
<h3>MCP server</h3>
<span class="spo-badge">Pre-release</span>
</div>
<p><code>Frelis.SPO.Mcp</code> is a local Model Context Protocol tool (stdio, development only) for editors and AI clients: offline documentation search, model inspection and validation, and SQLite development SQL tools.</p>
<div class="spo-card-links">
<a href="mcp.md">MCP server guide →</a>
</div>
</article>

<article class="spo-card">
<div class="spo-card-top">
<h3><code>llms.txt</code> &amp; <code>llms-full.txt</code></h3>
<span class="spo-badge">Markdown</span>
</div>
<p>Machine-readable Markdown documentation published at the site root for AI assistants and scripts — a linked page index and a full single-file documentation bundle.</p>
<div class="spo-card-links">
<a href="llms.txt">llms.txt →</a>
<a href="llms-full.txt">llms-full.txt →</a>
</div>
</article>
</div>
</section>

</div>
