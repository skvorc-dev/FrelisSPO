#!/usr/bin/env python3
"""Generate the Markdown index and bundle served at the root of the docs site. The site workflow runs it before DocFX; its output is not committed."""

import posixpath
import re
from pathlib import Path
from urllib.parse import urljoin, urlsplit

SITE_URL = "https://spo.frelis.dev/"
PAGE_TITLE = re.compile(r"^# (.+)$", re.MULTILINE)
TOC_PAGE = re.compile(r"^[ \t]*href:[ \t]+([^\s#]+\.md)[ \t]*$", re.MULTILINE)
LINK = re.compile(r"(?<=\]\()[^)\s]+(?=\))|(?<=\bhref=\")[^\"\s]+(?=\")")
FENCE = re.compile(r"^ {0,3}(`{3,}|~{3,})(.*)$")


def page_links(content, page, urls):
    """Point references in the bundle at their original published pages."""
    def absolute_link(match):
        target = urlsplit(match[0])
        if target.scheme or target.netloc or target.path.startswith("/"):
            return match[0]
        if target.path:
            key = posixpath.normpath(posixpath.join(posixpath.dirname(page), target.path))
        else:
            key = page
        if key not in urls:
            return match[0]
        return urljoin(urls[key], target._replace(path="").geturl())

    lines = []
    fence = ""
    for line in content.splitlines():
        marker = FENCE.match(line)
        if marker:
            if not fence:
                fence = marker[1]
            elif marker[1][0] == fence[0] and len(marker[1]) >= len(fence) and not marker[2].strip():
                fence = ""
        elif not fence:
            line = LINK.sub(absolute_link, line)
        lines.append(line)
    return "\n".join(lines)


def render_agent_docs(site):
    """Return both site files as UTF-8 bytes with stable LF line endings."""
    pages = {path.relative_to(site).as_posix(): path for path in sorted(site.rglob("*.md"))}
    if not pages:
        raise ValueError(f"{site}: no documentation pages found")
    toc = TOC_PAGE.findall((site / "toc.yml").read_text(encoding="utf-8"))
    order = dict.fromkeys([page for page in toc if page in pages] + sorted(pages))
    urls = {page: SITE_URL + Path(page).with_suffix(".html").as_posix() for page in pages}
    heading = "# Frelis SPO\n\n> Documentation for Frelis SPO, a .NET ORM with source-generated models and an ObjectSpace API.\n"
    index = [heading, "## Documentation", ""]
    bundle = [heading.rstrip(), f"[Documentation index]({SITE_URL}llms.txt)"]

    for page in order:
        content = pages[page].read_text(encoding="utf-8").strip()
        if content.startswith("---\n"):
            _, separator, body = content[4:].partition("\n---\n")
            if separator:
                content = body.lstrip()
        title = PAGE_TITLE.search(content)
        if not title:
            raise ValueError(f"{page}: add a level-one heading for the documentation index")
        index.append(f"- [{title[1]}]({urls[page]})")
        bundle.extend(["---", f"[Source page]({urls[page]})", page_links(content, page, urls)])

    return {
        "llms.txt": ("\n".join(index) + "\n").encode("utf-8"),
        "llms-full.txt": ("\n\n".join(bundle) + "\n").encode("utf-8"),
    }


if __name__ == "__main__":
    site = Path(__file__).resolve().parents[1] / "site"
    for name, content in render_agent_docs(site).items():
        (site / name).write_bytes(content)
