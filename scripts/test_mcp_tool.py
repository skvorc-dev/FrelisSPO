"""Drive a locally installed Frelis.SPO.Mcp package over its stdio transport."""

import argparse
import json
import subprocess
import sys
import tempfile
import unittest
import uuid
from pathlib import Path

LEGACY = "2025-11-25"
MODERN = "2026-07-28"
CLIENT = {"name": "frankenspo-package-check", "version": "1.0"}
META_PREFIX = "io.modelcontextprotocol/"
TOOL_NAMES = {"search_docs", "fetch_doc", "list_model", "next_field_number", "new_entity_id", "validate_model"}
CUSTOMER = "SpoExample.Module.Customer"
CUSTOMER_ID = "3c0a1f7e-5b2d-4e8a-9f61-7d2c4b8e0a15"


def request(id, method, params=None):
    message = {"jsonrpc": "2.0", "id": id, "method": method}
    if params is not None:
        message["params"] = params
    return message


def modern_request(id, method, params=None, version=MODERN):
    return request(id, method, {
        **(params or {}),
        "_meta": {
            META_PREFIX + "protocolVersion": version,
            META_PREFIX + "clientInfo": CLIENT,
            META_PREFIX + "clientCapabilities": {},
        },
    })


def legacy_initialize():
    return request(1, "initialize", {"protocolVersion": LEGACY, "clientInfo": CLIENT, "capabilities": {}})


class McpToolTests(unittest.TestCase):
    def exchange(self, messages, args=()):
        lines = [message if isinstance(message, str) else json.dumps(message) for message in messages]
        with tempfile.TemporaryDirectory() as working_directory:
            (Path(working_directory) / "private-note.md").write_text("Local-only sentinel", encoding="utf-8")
            process = subprocess.run(
                [str(self.tool), *args],
                cwd=working_directory,
                input="\n".join(lines) + "\n",
                capture_output=True,
                text=True,
                encoding="utf-8",
                timeout=20,
            )
        self.assertEqual(0, process.returncode, process.stderr)
        self.assertEqual("", process.stderr)
        replies = [json.loads(line) for line in process.stdout.splitlines()]
        self.assertTrue(all(reply["jsonrpc"] == "2.0" for reply in replies))
        return replies

    def test_legacy_client_lists_searches_and_fetches_embedded_pages(self):
        initialized, listing, search, article = self.exchange([
            legacy_initialize(),
            {"jsonrpc": "2.0", "method": "notifications/initialized"},
            request(2, "tools/list"),
            request(3, "tools/call", {"name": "search_docs", "arguments": {"query": "non-persistent classes"}}),
            request(4, "tools/call", {"name": "fetch_doc", "arguments": {"page": "first-steps"}}),
        ])
        self.assertEqual([1, 2, 3, 4], [reply["id"] for reply in (initialized, listing, search, article)])
        self.assertEqual(LEGACY, initialized["result"]["protocolVersion"])
        tools = listing["result"]["tools"]
        self.assertEqual(TOOL_NAMES, {tool["name"] for tool in tools})
        self.assertTrue(all(tool["annotations"]["readOnlyHint"] for tool in tools))
        self.assertIn("https://spo.frelis.dev/non-persistent.html", search["result"]["content"][0]["text"])
        text = article["result"]["content"][0]["text"]
        self.assertIn("https://spo.frelis.dev/first-steps.html", text)
        self.assertIn("# First steps", text)
        self.assertIn("public partial class Customer", text)

    def test_modern_client_discovers_the_server_and_uses_tools_without_a_handshake(self):
        discovery, listing, article, empty = self.exchange([
            modern_request("discover", "server/discover"),
            modern_request("list", "tools/list"),
            modern_request("fetch", "tools/call", {"name": "fetch_doc", "arguments": {"page": "middle-tier"}}),
            modern_request("empty", "tools/call", {"name": "search_docs", "arguments": {"query": "frankenspo-no-such-topic"}}),
        ])
        self.assertEqual([MODERN], discovery["result"]["supportedVersions"])
        self.assertEqual("Frelis.SPO.Mcp", discovery["result"]["_meta"][META_PREFIX + "serverInfo"]["name"])
        self.assertEqual("list", listing["id"])
        self.assertEqual(TOOL_NAMES, {tool["name"] for tool in listing["result"]["tools"]})
        self.assertIn("# Middle tier", article["result"]["content"][0]["text"])
        self.assertEqual("No documentation pages match.", empty["result"]["content"][0]["text"])
        self.assertTrue(all(reply["result"]["resultType"] == "complete" for reply in (discovery, listing, article, empty)))

    def test_invalid_requests_preserve_framing_and_refuse_unknown_paths_and_tools(self):
        malformed, wrong_version, missing, outside, wrong_argument, unknown = self.exchange([
            "{unclosed",
            modern_request(1, "server/discover", version="1900-01-01"),
            modern_request(2, "tools/call", {"name": "fetch_doc", "arguments": {"page": "missing-guide"}}),
            modern_request(3, "tools/call", {"name": "fetch_doc", "arguments": {"page": "./private-note.md"}}),
            modern_request(4, "tools/call", {"name": "search_docs", "arguments": {"query": 5}}),
            modern_request(5, "tools/call", {"name": "not_a_tool"}),
        ])
        self.assertEqual(-32700, malformed["error"]["code"])
        self.assertIsNone(malformed["id"])
        self.assertEqual(-32022, wrong_version["error"]["code"])
        self.assertIn(MODERN, wrong_version["error"]["data"]["supported"])
        for reply in (missing, outside):
            self.assertTrue(reply["result"]["isError"])
            self.assertNotIn("Local-only sentinel", reply["result"]["content"][0]["text"])
        self.assertEqual(-32602, wrong_argument["error"]["code"])
        self.assertEqual(-32602, unknown["error"]["code"])


    def model_call(self, id, name, arguments=None):
        params = {"name": name}
        if arguments is not None:
            params["arguments"] = arguments
        return modern_request(id, "tools/call", params)

    def model_result(self, response, is_error=False):
        self.assertEqual(is_error, response["result"]["isError"], response["result"]["content"][0]["text"])
        return json.loads(response["result"]["content"][0]["text"])

    def sample_args(self):
        if self.sample is None:
            self.skipTest("Pass --sample with the built SpoExample.Console assembly.")
        return [
            "--model-assembly", str(self.sample),
            "--model-factory", "SpoExample.ConsoleApp.Program::DefineDocumentationModel",
        ]

    def test_configured_model_lists_and_validates_actual_generated_metadata(self):
        items, validation, field, unknown, unexpected = self.exchange([
            self.model_call(1, "list_model", {}),
            self.model_call(2, "validate_model"),
            self.model_call(3, "next_field_number", {"entity": CUSTOMER}),
            self.model_call(4, "next_field_number", {"entity": "Missing.Customer"}),
            self.model_call(5, "list_model", {"assembly": "private-note.md"}),
        ], self.sample_args())
        data = self.model_result(items)
        customer = next(entity for entity in data["entities"] if entity["name"] == CUSTOMER)
        self.assertEqual(CUSTOMER_ID, customer["id"])
        self.assertTrue(any(field["number"] == 1 and field["name"] == "Name" for field in customer["fields"]))
        self.assertTrue(any(view["name"].endswith(".OpenSalesOrderView") for view in data["views"]))
        self.assertEqual({"valid": True}, self.model_result(validation))
        self.assertEqual({"entity": CUSTOMER, "number": 5}, self.model_result(field))
        self.assertIn("list_model", self.model_result(unknown, is_error=True)["message"])
        self.assertEqual(-32602, unexpected["error"]["code"])

    def test_registry_reserves_active_and_retired_fields_across_root_renames(self):
        assembly = "SpoExample.Module"
        old = "SpoExample.Module.PreviousCustomer"
        def field(number, root, status, root_assembly=None):
            data = {
                "kind": "field", "owner": root, "root": root, "number": number,
                "name": f"Remembered{number}", "status": status,
            }
            if root_assembly is not None:
                data["rootAssembly"] = root_assembly
            return data
        records = [
            {"kind": "entity", "id": CUSTOMER_ID, "class": old, "assembly": assembly, "status": "active"},
            {"kind": "entity", "id": "01910abc-1234-7000-8000-0123456789ab", "class": "Retired", "assembly": assembly, "status": "retired"},
            field(5, old, "retired", assembly),
            field(6, CUSTOMER, "active", assembly),
            field(7, CUSTOMER, "retired"),
            field(8, CUSTOMER, "retired", "Unrelated.Assembly"),
        ]
        with tempfile.TemporaryDirectory() as directory:
            registry = Path(directory) / "spo-ids.json"
            content = json.dumps({"version": 1, "records": records}, separators=(",", ":"))
            registry.write_text(content, encoding="utf-8")
            next_field, one_id, two_id = self.exchange([
                self.model_call(1, "next_field_number", {"entity": CUSTOMER}),
                self.model_call(2, "new_entity_id"),
                self.model_call(3, "new_entity_id"),
            ], [*self.sample_args(), "--id-registry", str(registry)])
            self.assertEqual(content, registry.read_text(encoding="utf-8"))
        self.assertEqual(8, self.model_result(next_field)["number"])
        proposed = [uuid.UUID(self.model_result(reply)["id"]) for reply in (one_id, two_id)]
        self.assertEqual([7, 7], [id.version for id in proposed])
        self.assertEqual(2, len(set(proposed)))
        self.assertFalse(set(proposed) & {uuid.UUID(record["id"]) for record in records if record["kind"] == "entity"})

    def test_missing_and_malformed_registry_fail_closed(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "spo-ids.json"
            args = [*self.sample_args(), "--id-registry", str(path)]
            missing, = self.exchange([self.model_call(1, "new_entity_id")], args)
            self.assertIn("could not be read", self.model_result(missing, is_error=True)["message"])
            path.write_text("{", encoding="utf-8")
            invalid, = self.exchange([self.model_call(1, "next_field_number", {"entity": CUSTOMER})], args)
            self.assertEqual("SPO0097", self.model_result(invalid, is_error=True)["code"])

    def test_invalid_definition_returns_the_library_code_and_preserves_framing(self):
        if self.invalid_model is None:
            self.skipTest("Pass --invalid-model with the compiled MCP negative fixture.")
        args = [
            "--model-assembly", str(self.invalid_model),
            "--model-factory", "McpFixtures.InvalidModel::Define",
        ]
        invalid, ping = self.exchange([self.model_call(1, "validate_model"), modern_request(2, "ping")], args)
        self.assertEqual("SPO1002", self.model_result(invalid, is_error=True)["code"])
        self.assertEqual(2, ping["id"])

    def test_docs_work_without_a_configured_model(self):
        invalid, proposed, article = self.exchange([
            self.model_call(1, "validate_model"),
            self.model_call(2, "new_entity_id"),
            self.model_call(3, "fetch_doc", {"page": "first-steps"}),
        ])
        self.assertIn("--model-factory", self.model_result(invalid, is_error=True)["message"])
        self.assertEqual(7, uuid.UUID(self.model_result(proposed)["id"]).version)
        self.assertIn("# First steps", article["result"]["content"][0]["text"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tool", type=Path)
    parser.add_argument("--sample", type=lambda path: Path(path).resolve())
    parser.add_argument("--invalid-model", type=lambda path: Path(path).resolve())
    options = parser.parse_args()
    McpToolTests.tool = options.tool.resolve()
    McpToolTests.sample = options.sample
    McpToolTests.invalid_model = options.invalid_model
    unittest.main(argv=[sys.argv[0]])
