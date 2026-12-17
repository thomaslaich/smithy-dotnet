"""Check that the conformance suites fail when a fixture's expectation is wrong.

Usage: python3 -I tests/Conformance/corrupt.py [suite ...]   (from the repository root)

A runner that compares too little passes a case it should fail, and nothing else notices. This
corrupts one kind of fixture value at a time, in every case of a suite's protocol, reruns the
suite against the corrupted model, and lists the cases that still pass on a side that compares
that value: a client request test checks the request it sent, a server request test the input its
handler received, and so on. Any such survivor is a check the runner does not make, and the
script exits 1.

Each suite is built once, then run with --no-build against a corrupted copy of the model in its
Debug output. The original model is restored afterwards.
"""

import copy
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

SUITES = {
    "RestJson1": "aws.protocols#restJson1",
    "SimpleRestJson": "alloy#simpleRestJson",
    "RestXml": "aws.protocols#restXml",
    "AwsJson": "aws.protocols#awsJson1_1",
    "AwsJson10": "aws.protocols#awsJson1_0",
    "AwsQuery": "aws.protocols#awsQuery",
    "Ec2Query": "aws.protocols#ec2Query",
    "RpcV2Cbor": "smithy.protocols#rpcv2Cbor",
    "RpcV2Json": "smithy.protocols#rpcv2Json",
}

REQ = "smithy.test#httpRequestTests"
RESP = "smithy.test#httpResponseTests"


def change(v):
    if isinstance(v, bool):
        return not v
    if isinstance(v, int):
        return v + 1
    if isinstance(v, float):
        return v + 1.5
    return str(v) + "x"


def mutate_leaf(node, last=False, change=change):
    """Change the first (or last) non-null scalar under node in place. Returns whether one was changed."""
    if isinstance(node, dict):
        items = list(node.items())
    elif isinstance(node, list):
        items = list(enumerate(node))
    else:
        return (
            False  # A scalar body, such as a bare JSON string, has no member to change.
        )
    for k, v in reversed(items) if last else items:
        if isinstance(v, (dict, list)):
            if mutate_leaf(v, last, change):
                return True
        elif v is not None:
            node[k] = change(v)
            return True
    return False


def mutate_body(case):
    body = case.get("body")
    if not body:
        return False
    media = (case.get("bodyMediaType") or "").lower()
    if "json" in media:
        try:
            parsed = json.loads(body)
        except ValueError:
            return False
        if not mutate_leaf(parsed):
            return False
        case["body"] = json.dumps(parsed)
        return True
    if "xml" in media:
        new, n = re.subn(
            r">([^<>\s][^<>]*)<", lambda m: ">" + m.group(1) + "x<", body, count=1
        )
    elif "x-www-form-urlencoded" in media or re.match(r"^[A-Za-z0-9_.%-]+=", body):
        new, n = re.subn(r"=([^&]*)", lambda m: "=" + m.group(1) + "x", body, count=1)
    else:
        return False  # CBOR and other binary bodies are left alone.
    if n:
        case["body"] = new
    return bool(n)


def mutate_headers(case):
    headers = case.get("headers") or {}
    for k in headers:
        if k.lower() != "content-length":
            headers[k] = headers[k] + "x"
            return True
    return False


def mutate_query(case):
    q = case.get("queryParams") or []
    if not q:
        return False
    k, _, v = q[0].partition("=")
    q[0] = f"{k}={v}x" if "=" in q[0] else q[0] + "x"
    return True


def mutate_uri(case):
    uri = case.get("uri")
    if uri is None:
        return False
    path, sep, query = uri.partition("?")
    case["uri"] = path.rstrip("/") + "/x" + sep + query
    return True


def mutate_method(case):
    case["method"] = "PUT" if case.get("method") != "PUT" else "PATCH"
    return True


def mutate_host(case):
    if not case.get("resolvedHost"):
        return False
    case["resolvedHost"] = "x" + case["resolvedHost"]
    return True


# A setting with a closed set of values gets another valid one: an invalid one fails the case
# before it sends a request, which shows nothing about the request the setting leads to.
OTHER_SETTING = {"path": "virtual", "virtual": "path"}


def mutate_vendor_params(case):
    # The last setting, since the first is the region, which an S3 Accelerate host does not have.
    return mutate_leaf(
        case.get("vendorParams") or {},
        last=True,
        change=lambda v: (
            OTHER_SETTING.get(v, change(v)) if isinstance(v, str) else change(v)
        ),
    )


def mutate_params(case):
    return mutate_leaf(case.get("params") or {})


def mutate_extra_key(case):
    params = case.setdefault("params", {})
    if not isinstance(params, dict):
        return False
    params["wrongKey"] = 5
    return True


def mutate_code(case):
    case["code"] = case.get("code", 200) + 1
    return True


# Each corruption, and the side whose tests compare the value it changes.
MUTATIONS = {
    REQ: {
        "req-method": (mutate_method, "client"),
        "req-uri": (mutate_uri, "client"),
        "req-headers": (mutate_headers, "client"),
        "req-query": (mutate_query, "client"),
        "req-body": (mutate_body, "client"),
        "req-host": (mutate_host, "client"),
        "req-vendor-params": (mutate_vendor_params, "client"),
        "req-params": (mutate_params, "server"),
        "req-extra-key": (mutate_extra_key, "server"),
    },
    RESP: {
        "resp-params": (mutate_params, "client"),
        "resp-extra-key": (mutate_extra_key, "client"),
        "resp-code": (mutate_code, "server"),
        "resp-headers": (mutate_headers, "server"),
        "resp-body": (mutate_body, "server"),
    },
}

CASE = re.compile(r"\.(\w+ConformanceTests)\.\w+\(caseId: \"([^\"]+)\"")


def side_of(test_class):
    """The trait and side a test class runs, or None for one that runs no fixture side."""
    if "Malformed" in test_class:
        return None
    side = "server" if test_class.startswith("Server") else "client"
    if "HttpRequest" in test_class:
        return REQ, side
    if "HttpResponse" in test_class:
        return RESP, side
    return None


def run(suite, trx):
    subprocess.run(
        [
            "dotnet",
            "test",
            f"tests/Conformance/{suite}/{suite}.Conformance.csproj",
            "--no-build",
            "--logger",
            f"trx;LogFileName={trx}",
        ],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        timeout=900,
    )
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    root = ET.parse(trx).getroot()
    return [
        (r.get("testName"), r.get("outcome"))
        for r in root.iterfind(".//t:UnitTestResult", ns)
    ]


def cases(results, trait, side, mutated, outcome=None):
    """The mutated cases the trait's side ran, with the given outcome if any."""
    found = set()
    for name, actual in results:
        if outcome is not None and actual != outcome:
            continue
        m = CASE.search(name)
        if not m or side_of(m.group(1)) != (trait, side):
            continue
        case_id = m.group(2)
        # xUnit truncates a long string argument in a display name with "···".
        if case_id.endswith("···"):
            hits = [i for i in mutated if i.startswith(case_id[: -len("···")])]
            case_id = hits[0] if len(hits) == 1 else None
        if case_id in mutated:
            found.add(case_id)
    return sorted(found)


def check(suite, workdir):
    protocol = SUITES[suite]
    subprocess.run(
        [
            "dotnet",
            "build",
            f"tests/Conformance/{suite}/{suite}.Conformance.csproj",
            "-v",
            "quiet",
        ],
        check=True,
    )
    path = f"tests/Conformance/{suite}/bin/Debug/net10.0/smithy-model.json"
    with open(path) as f:
        original = json.load(f)
    backup = os.path.join(workdir, f"{suite}.json")
    shutil.copyfile(path, backup)
    failures = []
    try:
        baseline = run(suite, os.path.join(workdir, f"{suite}-baseline.trx"))
        failing = [n for n, o in baseline if o != "Passed"]
        if failing:
            print(
                f"{suite}: {len(failing)} tests fail before any corruption; fix those first."
            )
            return [f"{suite} baseline"]
        for trait, plans in MUTATIONS.items():
            for label, (fn, side) in plans.items():
                model = copy.deepcopy(original)
                mutated = set()
                for shape in model["shapes"].values():
                    for case in (shape.get("traits") or {}).get(trait, []):
                        if case.get("protocol") == protocol and fn(case):
                            mutated.add(case["id"])
                if not mutated:
                    continue
                # A corrupted case the side does not run, such as a known gap, shows nothing.
                ran = cases(baseline, trait, side, mutated)
                not_run = len(mutated) - len(ran)
                skipped = f", {not_run} more not run" if not_run else ""
                if not ran:
                    print(f"{suite} {label}: 0 corrupted{skipped}")
                    continue
                with open(path, "w") as f:
                    json.dump(model, f)
                results = run(suite, os.path.join(workdir, f"{suite}-{label}.trx"))
                survived = cases(results, trait, side, mutated, "Passed")
                print(
                    f"{suite} {label}: {len(ran)} corrupted, {len(survived)} still pass{skipped}"
                )
                for case_id in survived:
                    print(f"  {side} {case_id}")
                failures += [f"{suite} {label} {case_id}" for case_id in survived]
    finally:
        shutil.copyfile(backup, path)
    return failures


def main():
    suites = sys.argv[1:] or list(SUITES)
    unknown = [s for s in suites if s not in SUITES]
    if unknown:
        sys.exit(f"Unknown suite(s): {', '.join(unknown)}. Known: {', '.join(SUITES)}.")
    failures = []
    with tempfile.TemporaryDirectory() as workdir:
        for suite in suites:
            failures += check(suite, workdir)
    if failures:
        print(f"\n{len(failures)} corrupted expectation(s) went unnoticed.")
        sys.exit(1)
    print("\nEvery corrupted expectation failed its test.")


if __name__ == "__main__":
    main()
