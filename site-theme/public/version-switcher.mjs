function isVersionId(id) {
  return (
    typeof id === "string" &&
    /^[0-9]+(?:\.[0-9]+)*(?:-[0-9A-Za-z.-]+)?$/.test(id) &&
    !id.includes("..")
  );
}

export function readVersions(data) {
  if (data?.enabled !== true) {
    return null;
  }
  if (
    !isVersionId(data?.latest) ||
    !Array.isArray(data.versions) ||
    data.versions.length === 0 ||
    data.versions.length > 100
  ) {
    return null;
  }

  const versions = new Map();
  for (const entry of data.versions) {
    if (
      !isVersionId(entry?.id) ||
      entry.path !== `/v/${entry.id}/` ||
      versions.has(entry.id)
    ) {
      return null;
    }
    versions.set(entry.id, entry.id === data.latest ? "/" : entry.path);
  }

  return versions.has(data.latest) ? { latest: data.latest, versions } : null;
}

export function currentPage(pathname, latest) {
  const match = /^\/v\/([0-9]+(?:\.[0-9]+)*(?:-[0-9A-Za-z.-]+)?)\/(.*)$/.exec(pathname);
  return match
    ? { version: match[1], page: match[2] }
    : { version: latest, page: pathname.replace(/^\/+/, "") };
}

const sameOrigin = { mode: "same-origin", credentials: "same-origin" };

function isInVersion(url, home) {
  return (
    url.origin === home.origin &&
    (home.pathname === "/"
      ? url.pathname !== "/v" && !url.pathname.startsWith("/v/")
      : url.pathname.startsWith(home.pathname))
  );
}

export async function versionDestination(fetchFn, location, versionPath, page) {
  const home = new URL(versionPath, location.origin);
  const target = new URL(versionPath + page, location.origin);
  if (!isInVersion(target, home) || target.pathname === home.pathname) {
    return home.href;
  }

  let response = await fetchFn(target.href, {
    ...sameOrigin,
    redirect: "follow",
    method: "HEAD",
  });
  if (response.status === 405) {
    response = await fetchFn(target.href, {
      ...sameOrigin,
      redirect: "follow",
      method: "GET",
    });
  }

  const result = new URL(response.url || target.href, location.origin);
  if (!isInVersion(result, home)) {
    return null;
  }
  if (response.status === 404 || response.status === 410) {
    return home.href;
  }
  if (!response.ok) {
    return null;
  }
  result.search = location.search;
  result.hash = location.hash;
  return result.href;
}

function insertOlderVersionBanner(header, version, latest, page) {
  if (!header || document.querySelector(".spo-version-banner")) {
    return;
  }

  const banner = document.createElement("div");
  banner.className = "spo-version-banner";
  banner.setAttribute("role", "note");
  banner.setAttribute("aria-label", "Documentation version notice");

  const inner = document.createElement("div");
  inner.className = "container-xxl spo-version-banner-inner";

  const text = document.createElement("span");
  text.append(document.createTextNode("You are viewing documentation for version "));
  const strong = document.createElement("strong");
  strong.textContent = version;
  text.append(strong, document.createTextNode("."));

  const link = document.createElement("a");
  link.className = "spo-version-banner-link";
  link.href = "/";
  link.textContent = `Switch to the current version (${latest}) →`;

  inner.append(text, link);
  banner.append(inner);
  header.insertAdjacentElement("afterend", banner);

  // Resolve to the matching page in the latest version if it exists, otherwise keep "/".
  versionDestination(fetch, window.location, "/", page)
    .then((destination) => {
      if (destination) {
        link.href = destination;
      }
    })
    .catch(() => {
      // Keep link pointing to "/" if probing fails.
    });
}

export async function installVersionSwitcher(anchorEl) {
  const anchor = anchorEl || document.querySelector("header .navbar-brand");
  if (!anchor || document.querySelector("header .docs-version")) {
    return;
  }

  let response;
  try {
    response = await fetch("/versions.json", { ...sameOrigin, redirect: "error" });
  } catch {
    return;
  }
  if (!response || !response.ok) {
    return;
  }

  let data;
  try {
    data = await response.json();
  } catch {
    return;
  }

  const registry = readVersions(data);
  if (!registry) {
    return;
  }

  const { version, page } = currentPage(window.location.pathname, registry.latest);
  const group = document.createElement("div");
  group.className = "docs-version";
  const label = document.createElement("label");
  label.htmlFor = "docs-version";
  label.className = "visually-hidden";
  label.textContent = "Version";
  const select = document.createElement("select");
  select.id = label.htmlFor;
  select.className = "docs-version-select";
  select.setAttribute("aria-label", "Documentation version");

  if (!registry.versions.has(version)) {
    const current = new Option();
    current.textContent = version;
    current.value = version;
    current.disabled = true;
    select.append(current);
  }
  for (const id of registry.versions.keys()) {
    const option = new Option();
    option.textContent = id;
    option.value = id;
    select.append(option);
  }
  select.value = version;

  let change = 0;
  select.addEventListener("change", async () => {
    const request = ++change;
    const versionPath = registry.versions.get(select.value);
    if (!versionPath || select.value === version) {
      return;
    }
    try {
      const destination = await versionDestination(fetch, window.location, versionPath, page);
      if (request === change && destination) {
        window.location.assign(destination);
        return;
      }
    } catch {
      // Keep reading the current page if the selected version cannot be reached.
    }
    if (request === change) {
      select.value = version;
    }
  });

  group.append(label, select);
  anchor.after(group);

  if (version !== registry.latest) {
    insertOlderVersionBanner(document.querySelector("header"), version, registry.latest, page);
  }
}
