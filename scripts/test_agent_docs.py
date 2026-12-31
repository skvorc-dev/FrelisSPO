"""Regression checks for the documentation index and bundle."""

import tempfile
import unittest
from pathlib import Path

from generate_agent_docs import render_agent_docs


class AgentDocsTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.site = Path(directory.name)
        self.write("toc.yml", "- name: Home\n  href: index.md\n")
        self.write("index.md", (
            "---\ntitle: Page metadata\n---\n\n"
            "# Project home\n\n"
            "[Guide](guide.md#topic) and [this page](#start).\n\n"
            '<a class="button" href="guide.md#topic">Guide</a> <a href="https://example.org/a.md">Other</a>\n\n'
            "\x60\x60\x60markdown\n[sample link](guide.md)\n\x60\x60\x60\n"
        ))
        self.write("guide.md", "# Guide\n\nSince \x60alpha.1\x60\n")

    def write(self, name, content):
        (self.site / name).write_text(content, encoding="utf-8")

    def test_index_and_full_bundle_include_pages_outside_the_toc(self):
        generated = render_agent_docs(self.site)
        index = generated["llms.txt"].decode()
        full = generated["llms-full.txt"].decode()
        self.assertIn("[Project home](https://spo.frelis.dev/index.html)", index)
        self.assertIn("[Guide](https://spo.frelis.dev/guide.html)", index)
        self.assertLess(index.index("index.html"), index.index("guide.html"))
        self.assertIn("[Guide](https://spo.frelis.dev/guide.html#topic)", full)
        self.assertIn('<a class="button" href="https://spo.frelis.dev/guide.html#topic">Guide</a> <a href="https://example.org/a.md">Other</a>', full)
        self.assertIn("[this page](https://spo.frelis.dev/index.html#start)", full)
        self.assertIn("\x60\x60\x60markdown\n[sample link](guide.md)\n\x60\x60\x60", full)
        self.assertIn("Since \x60alpha.1\x60", full)
        self.assertNotIn("Page metadata", full)
        self.assertEqual(generated, render_agent_docs(self.site))

    def test_a_page_without_a_title_is_named(self):
        self.write("guide.md", "No title\n")
        with self.assertRaisesRegex(ValueError, "guide.md"):
            render_agent_docs(self.site)


if __name__ == "__main__":
    unittest.main()
