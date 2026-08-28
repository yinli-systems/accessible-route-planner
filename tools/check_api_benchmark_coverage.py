#!/usr/bin/env python3
"""Check that the latency catalog covers the runtime OpenAPI surface.

This is deliberately a coverage gate, not a substitute for valid business
fixtures. A GET operation that is not in the benchmark catalog is actionable
immediately; mutation and identifier-based operations are reported separately
because they need isolated, disposable fixtures before they can be measured
without changing real data.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path
from urllib.request import Request, urlopen


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))

from benchmark_api_latency import endpoint_catalog  # noqa: E402


METHODS = {"get", "post", "put", "patch", "delete"}
PLACEHOLDER = re.compile(r"\{[^}/]+\}")


def fetch_openapi(url: str, timeout: float) -> dict:
    request = Request(url, headers={"Accept": "application/json"})
    with urlopen(request, timeout=timeout) as response:  # noqa: S310 - explicit operator URL
        return json.load(response)


def operation_entries(document: dict) -> list[dict[str, str]]:
    entries: list[dict[str, str]] = []
    for path, path_item in document.get("paths", {}).items():
        for method, operation in path_item.items():
            if method.lower() not in METHODS or not isinstance(operation, dict):
                continue
            entries.append(
                {
                    "method": method.upper(),
                    "path": path,
                    "operationId": str(operation.get("operationId", "")),
                    "tag": str((operation.get("tags") or [""])[0]),
                    "protected": bool(operation.get("security")),
                }
            )
    return sorted(entries, key=lambda entry: (entry["path"], entry["method"]))


def path_matches(template: str, concrete: str) -> bool:
    template_pattern = PLACEHOLDER.sub(r"[^/]+", template.rstrip("/"))
    return re.fullmatch(template_pattern, concrete.rstrip("/"), flags=re.IGNORECASE) is not None


def catalog_matches(operation: dict[str, str], catalog: list) -> bool:
    return any(
        endpoint.method == operation["method"]
        and path_matches(operation["path"], endpoint.path.split("?", 1)[0])
        for endpoint in catalog
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--base-url",
        default="http://127.0.0.1:8080",
        help="Gateway or staging base URL (without the OpenAPI path)",
    )
    parser.add_argument("--openapi-path", default="/openapi/v1.json")
    parser.add_argument("--timeout", type=float, default=10)
    parser.add_argument(
        "--require-all",
        action="store_true",
        help="Fail for every operation without a valid benchmark fixture",
    )
    args = parser.parse_args()
    if args.timeout <= 0:
        parser.error("--timeout must be positive")

    document_url = args.base_url.rstrip("/") + "/" + args.openapi_path.lstrip("/")
    try:
        document = fetch_openapi(document_url, args.timeout)
    except Exception as exc:
        print(f"could not fetch OpenAPI from {document_url}: {exc}", file=sys.stderr)
        return 2

    catalog = endpoint_catalog()
    operations = operation_entries(document)
    covered = [operation for operation in operations if catalog_matches(operation, catalog)]
    uncovered = [operation for operation in operations if not catalog_matches(operation, catalog)]
    safe_gets = [
        operation
        for operation in uncovered
        if operation["method"] == "GET" and not operation["protected"]
    ]
    fixture_operations = [
        operation
        for operation in uncovered
        if operation["method"] != "GET" or operation["protected"]
    ]

    print(f"openapi={document_url}")
    print(f"operations={len(operations)} catalog_entries={len(catalog)} covered={len(covered)}")
    print(f"uncovered_safe_gets={len(safe_gets)} fixture_required={len(fixture_operations)}")
    if safe_gets:
        print("\nUncovered GET operations:")
        for operation in safe_gets:
            print(f"  {operation['method']} {operation['path']} {operation['operationId']}")
    if fixture_operations:
        print("\nOperations requiring an isolated fixture or mutation scenario:")
        for operation in fixture_operations:
            print(f"  {operation['method']} {operation['path']} {operation['operationId']}")

    if safe_gets or (args.require_all and fixture_operations):
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
