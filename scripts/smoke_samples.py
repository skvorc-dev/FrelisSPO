#!/usr/bin/env python3
"""Build and exercise the sample applications with isolated databases and headless clients."""

import argparse
from contextlib import contextmanager
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import signal
import socket
import subprocess
import tempfile
import time


ROOT = Path(__file__).resolve().parents[1]
PROJECTS = {
    "model": "SpoExample.Module/SpoExample.Module.csproj",
    "console": "SpoExample.Console/SpoExample.Console.csproj",
    "migrate": "SpoExample.Migrate/SpoExample.Migrate.csproj",
    "onboarding": "SpoExample.Onboarding/SpoExample.Onboarding.csproj",
    "scaffold": "SpoExample.Scaffold/SpoExample.Scaffold.csproj",
    "scaffold-verify": "SpoExample.Scaffold/Verify/SpoExample.Scaffold.Verify.csproj",
    "middle-server": "MiddleTier/Server/SpoExample.MiddleTier.Server.csproj",
    "middle-client": "MiddleTier/Client/SpoExample.MiddleTier.Client.csproj",
    "platform-model": "MiddleTier.Platforms/Platforms.Shared/Platforms.Shared.csproj",
    "platform-server": "MiddleTier.Platforms/Platforms.Server/Platforms.Server.csproj",
    "desktop": "MiddleTier.Platforms/Platforms.Desktop/Platforms.Desktop.csproj",
    "wasm": "MiddleTier.Platforms/Platforms.Wasm/Platforms.Wasm.csproj",
    "android": "MiddleTier.Platforms/Platforms.Android/Platforms.Android.csproj",
    "browser-sqlite": "Browser.Sqlite/Browser.Sqlite.csproj",
}
ANDROID_APP = "dev.frankenspo.platforms"


def validate_inventory(root=ROOT):
    samples = root / "samples"
    found = {path.relative_to(samples).as_posix() for path in samples.rglob("*.csproj")
             if not {"obj", "bin"}.intersection(path.relative_to(samples).parts)}
    expected = set(PROJECTS.values())
    if found != expected or len(PROJECTS) != len(expected):
        missing = ", ".join(sorted(found - expected)) or "none"
        stale = ", ".join(sorted(expected - found)) or "none"
        raise ValueError(f"Sample smoke inventory is out of sync. Uncovered projects: {missing}. Missing projects: {stale}.")


def stop(process):
    if process.poll() is not None:
        return
    try:
        if os.name == "posix":
            os.killpg(process.pid, signal.SIGTERM)
        else:
            process.terminate()
    except ProcessLookupError:
        return
    try:
        process.wait(timeout=10)
    except subprocess.TimeoutExpired:
        if os.name == "posix":
            os.killpg(process.pid, signal.SIGKILL)
        else:
            process.kill()
        process.wait()


@contextmanager
def running(command, path, *, directory=ROOT, environment=None, standard_input=None):
    with path.open("w", encoding="utf-8") as log:
        process = subprocess.Popen(command, cwd=directory, env=environment,
                                   stdin=standard_input, stdout=log, stderr=subprocess.STDOUT,
                                   start_new_session=os.name == "posix")
        try:
            yield process
        finally:
            stop(process)


def run(command, path, *, directory=ROOT, environment=None, stdin=None, timeout=600):
    with running(command, path, directory=directory, environment=environment,
                 standard_input=subprocess.PIPE if stdin is not None else subprocess.DEVNULL) as process:
        try:
            process.communicate(input=stdin, timeout=timeout)
        except subprocess.TimeoutExpired:
            raise RuntimeError(f"{path.stem} timed out after {timeout} seconds. See {path}.") from None
        if process.returncode:
            raise RuntimeError(f"{path.stem} exited with status {process.returncode}. See {path}.")
    return path.read_text(encoding="utf-8", errors="replace")


def expect(text, marker, name):
    if not re.search(marker, text, re.MULTILINE):
        raise RuntimeError(f"{name} output is missing the expected line {marker!r}.")


def output_build(name, work, *properties):
    project = ROOT / "samples" / PROJECTS[name]
    output = work / name
    run(["dotnet", "build", str(project), "-c", "Release", "-m:2", "-p:RestoreLockedMode=true", *properties],
        work / f"{name}-build.log")
    shutil.copytree(project.parent / "bin/Release/net10.0", output)
    return output / f"{project.stem}.dll"


def wait_for_log(process, log, pattern, seconds):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise RuntimeError(f"{log.stem} exited before it became ready. See {log}.")
        match = re.search(pattern, log.read_text(encoding="utf-8", errors="replace"))
        if match:
            return match[1]
        time.sleep(0.2)
    raise RuntimeError(f"{log.stem} did not become ready in {seconds} seconds. See {log}.")


@contextmanager
def web_server(name, assembly, work, extra_environment=None):
    port_log = work / f"{name}.log"
    environment = {**os.environ, "ASPNETCORE_ENVIRONMENT": "Production",
                   "DOTNET_ENVIRONMENT": "Production", "TMPDIR": str(work),
                   "Logging__LogLevel__Microsoft.Hosting.Lifetime": "Information",
                   **(extra_environment or {})}
    with running(["dotnet", str(assembly), "--urls", "http://127.0.0.1:0"], port_log,
                 directory=work, environment=environment) as process:
        yield wait_for_log(process, port_log, r"Now listening on: (http://127\.0\.0\.1:\d+)", 60)


def managed_samples(work):
    console = output_build("console", work)
    expect(run(["dotnet", str(console)], work / "console.log", directory=work),
           r"^Legacy\s+Margaret Hamilton, tier Gold, in the snake_case table \(CheckOnly\)$", "console")
    print("PASS console and shared model")

    migrate = output_build("migrate", work)
    migration(migrate, work, "sqlite")

    onboarding = output_build("onboarding", work)
    expect(run(["dotnet", str(onboarding)], work / "onboarding.log", directory=work),
           r"^Completed first sign-in and verified administrator access in \d+ companies\.$", "onboarding")
    print("PASS built-in user onboarding")

    scaffold = output_build("scaffold", work)
    database, generated = work / "scaffold-demo.sqlite", work / "scaffold-generated"
    generated.mkdir()
    expect(run(["dotnet", str(scaffold), str(database), str(generated), "--demo"], work / "scaffold.log", directory=work),
           r"^Wrote \d+ source files and the identifier registry to .+\.$", "scaffold")
    verify = output_build("scaffold-verify", work, f"-p:ScaffoldedSource={generated}")
    expect(run(["dotnet", str(verify), str(database)], work / "scaffold-verify.log", directory=work),
           r"^CheckOnly verified the generated model against the existing database\.$", "scaffold verification")
    print("PASS scaffold and verification of an existing database")

    server = output_build("middle-server", work)
    client = output_build("middle-client", work)
    settings = {"Jwt__Key": secrets.token_urlsafe(48), "Spo__ConnectionString": "Data Source=middle-smoke.db"}
    with web_server("middle-tier-server", server, work, settings) as address:
        result = run(["dotnet", str(client), address], work / "middle-tier-client.log", directory=work)
        expect(result, r"^Outcome\s+answer lost, request .+: the server says Committed$", "middle-tier outcome")
        expect(result, r"^Action\s+MarkPaid: order #\d+ is now Paid, total .+$", "middle-tier action")
        expect(result, r"^Refusal\s+InternalNote is not exposed: SPO1215$", "middle-tier refusal")
    print("PASS middle-tier server and console client")
    return console, migrate


def migration(assembly, work, provider):
    first = run(["dotnet", str(assembly)], work / f"migrate-{provider}-first.log", directory=work)
    expect(first, r"^Before: Empty$", f"{provider} empty migration database")
    expect(first, r"^After: Current$", f"{provider} installed schema")
    second = run(["dotnet", str(assembly)], work / f"migrate-{provider}-second.log", directory=work)
    expect(second, r"^Nothing pending: the database is current\.$", f"{provider} repeat migration")
    print(f"PASS migration ({provider})")


def emulator_port_available(port):
    with socket.socket() as console, socket.socket() as adb:
        try:
            console.bind(("127.0.0.1", port))
            adb.bind(("127.0.0.1", port + 1))
            return True
        except OSError:
            return False


def loopback_port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


def android_sample(work, address):
    sdk = Path(os.environ.get("ANDROID_HOME") or os.environ.get("ANDROID_SDK_ROOT") or Path.home() / "Android/Sdk")
    android_tools = sdk / "cmdline-tools/latest/bin/avdmanager"
    adb = sdk / "platform-tools/adb"
    emulator = sdk / "emulator/emulator"
    for tool in (android_tools, adb, emulator):
        if not tool.is_file():
            raise RuntimeError(f"Android tooling is missing: {tool}. Set ANDROID_HOME to an installed SDK.")
    environment = {**os.environ, "ANDROID_HOME": str(sdk), "CI": "true",
                   "SPO_PLATFORMS_WORK": str(work / "android")}
    run(["bash", str(ROOT / "scripts/platforms/android-build.sh")], work / "android-build.log", environment=environment)
    packages = list((work / "android/android").glob("*-Signed.apk"))
    if len(packages) != 1:
        raise RuntimeError(f"Expected one signed Android sample in {work / 'android/android'}.")

    with tempfile.TemporaryDirectory(prefix="avd-", dir=work) as avd:
        android_round_trip(work, address, sdk, packages[0], {**environment, "ANDROID_AVD_HOME": avd})
    print("PASS headless Android round trip")


def android_round_trip(work, address, sdk, package, environment):
    android_tools = sdk / "cmdline-tools/latest/bin/avdmanager"
    adb = sdk / "platform-tools/adb"
    emulator = sdk / "emulator/emulator"
    name = f"spo_smoke_{secrets.token_hex(4)}"
    image = os.environ.get("SPO_ANDROID_SYSTEM_IMAGE", "system-images;android-36;default;x86_64")
    run([str(android_tools), "create", "avd", "--name", name, "--package", image],
        work / "android-avd.log", environment=environment, stdin=b"no\n", timeout=60)
    port = next((p for p in range(5554, 5682, 2) if emulator_port_available(p)), None)
    if port is None:
        raise RuntimeError("No free Android emulator port pair is available.")
    serial = [str(adb), "-s", f"emulator-{port}"]
    run([str(adb), "start-server"], work / "android-adb.log", timeout=30)
    with running([str(emulator), "-avd", name, "-port", str(port), "-no-window", "-no-audio",
                  "-no-snapshot", "-no-boot-anim", "-gpu", "swiftshader"],
                 work / "android-emulator.log", environment=environment) as process:
        wait_for_android(process, serial, name, work)
        run([*serial, "install", str(package)], work / "android-install.log", timeout=60)
        android_address = address.replace("127.0.0.1", "10.0.2.2") + "/spo/"
        run([*serial, "shell", "am", "start", "-W", "-n", f"{ANDROID_APP}/.MainActivity",
             "--es", "server", android_address], work / "android-start.log", timeout=60)
        results = work / "android-client.log"
        deadline = time.monotonic() + 60
        while time.monotonic() < deadline:
            pid = adb_output([*serial, "shell", "pidof", "-s", ANDROID_APP]).strip()
            if pid.isdigit():
                text = adb_output([*serial, "logcat", "-d", f"--pid={pid}", "-s", "SpoPlatforms:I"])
                results.write_text(text, encoding="utf-8")
                if "ROUNDTRIP FAILED" in text:
                    raise RuntimeError(f"Android sample reported a failure. See {results}.")
                if re.search(r"ROUNDTRIP OK number=\d+$", text, re.MULTILINE):
                    break
            time.sleep(1)
        else:
            raise RuntimeError(f"Android sample did not finish its round trip. See {results}.")


def adb_output(command):
    try:
        result = subprocess.run(command, capture_output=True, text=True, timeout=6, check=False)
        return result.stdout if result.returncode == 0 else ""
    except subprocess.TimeoutExpired:
        return ""


def wait_for_android(process, serial, name, work):
    deadline = time.monotonic() + 180
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise RuntimeError(f"Android emulator exited. See {work / 'android-emulator.log'}.")
        if (adb_output([*serial, "emu", "avd", "name"]).splitlines()[:1] == [name]
                and adb_output([*serial, "shell", "getprop", "sys.boot_completed"]).strip() == "1"):
            return
        time.sleep(2)
    raise RuntimeError(f"Android emulator did not boot. See {work / 'android-emulator.log'}.")


def platform_samples(work):
    server = output_build("platform-server", work)
    desktop = output_build("desktop", work)
    with web_server("platform-server-run", server, work) as address:
        result = run(["dotnet", str(desktop), address + "/spo/"], work / "desktop-run.log", directory=work)
        expect(result, r"^ROUNDTRIP OK number=\d+$", "desktop")
        print("PASS platform server, shared model and desktop client")
        android_sample(work, address)
    script_environment = {**os.environ, "CI": "true", "SPO_PLATFORMS_PORT": str(loopback_port())}
    for script, marker in (("wasm-roundtrip", r"^wasm-roundtrip OK$"), ("wasm-sqlite", r"^BROWSER SQLITE OK$")):
        result = run(["bash", str(ROOT / "scripts/platforms" / f"{script}.sh")], work / f"{script}.log",
                     environment={**script_environment, "SPO_PLATFORMS_WORK": str(work / script)})
        expect(result, marker, script)
        print(f"PASS {script}")


def provider_gate_samples(console, migrate, work):
    connection = os.environ.get("FRANKENSPO_PG")
    migration_connection = os.environ.get("FRANKENSPO_SAMPLE_MIGRATE_PG")
    if not connection or not migration_connection or connection == migration_connection:
        raise RuntimeError("The provider gate needs FRANKENSPO_PG and a separate empty FRANKENSPO_SAMPLE_MIGRATE_PG database.")
    result = run(["dotnet", str(console), connection], work / "console-postgresql.log", directory=work)
    expect(result, r"^Legacy\s+Margaret Hamilton, tier Gold, in the snake_case table \(CheckOnly\)$", "PostgreSQL console")
    print("PASS console (PostgreSQL)")
    settings = migrate.parent / "appsettings.json"
    original = settings.read_text(encoding="utf-8")
    config = json.loads(original)
    config["Spo"].update(Database="postgresql", ConnectionString=migration_connection)
    settings.chmod(0o600)
    try:
        settings.write_text(json.dumps(config), encoding="utf-8")
        migration(migrate, work, "postgresql")
    finally:
        settings.write_text(original, encoding="utf-8")
    print("SKIP SQL Server: the sample projects do not register that provider.")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--managed-only", action="store_true", help="Run only the console, migration, onboarding, scaffolding and middle-tier samples.")
    parser.add_argument("--provider-gate", action="store_true", help="Also exercise PostgreSQL sample paths on disposable gate databases.")
    parser.add_argument("--work-dir", type=Path, help="Parent directory for the isolated run and its diagnostic logs.")
    options = parser.parse_args(argv)
    validate_inventory()
    if options.work_dir is not None:
        options.work_dir.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="spo-sample-smoke-", dir=options.work_dir)).resolve()
    print(f"Sample smoke logs: {work}", flush=True)
    try:
        console, migrate = managed_samples(work)
        if options.managed_only:
            print("SKIP standalone platform samples: --managed-only.")
        else:
            platform_samples(work)
        if options.provider_gate:
            provider_gate_samples(console, migrate, work)
        else:
            print("SKIP live PostgreSQL and SQL Server sample paths: provider gate only.")
        print("Sample smoke passed.")
    except (OSError, RuntimeError, subprocess.TimeoutExpired) as error:
        raise SystemExit(f"Sample smoke failed: {error}") from error


if __name__ == "__main__":
    main()
