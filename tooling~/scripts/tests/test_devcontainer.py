"""The devcontainer lifecycle contract, verified end to end (issue #220).

Ports `test-devcontainer.sh` to typed stdlib Python: the OpenCode verifier
gate, the baked configuration contract, the npm range resolver, the shell
delegator, and the full post-start lifecycle with stubbed CLIs. The lifecycle
flow itself (`post_start.py`) is typed too; the suite drives it through the
real `.devcontainer` entries via subprocesses with a sanitized PATH, so a
regression fails here before a container build does.
"""
from __future__ import annotations

import contextlib
import hashlib
import importlib.util
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import unittest
import zipfile
from pathlib import Path
from types import ModuleType
from typing import Dict, Iterable, List, Tuple
from unittest import mock

REPO_ROOT = Path(__file__).parents[3]
DEVCONTAINER = REPO_ROOT / ".devcontainer" / "devcontainer.json"
DOCKERFILE = REPO_ROOT / ".devcontainer" / "Dockerfile"
INSTALLER = REPO_ROOT / ".devcontainer" / "install-agent-clis.sh"
INSTALLER_PY = REPO_ROOT / ".devcontainer" / "install_agent_clis.py"
POST_CREATE = REPO_ROOT / ".devcontainer" / "post-create.sh"
POST_CREATE_PY = REPO_ROOT / ".devcontainer" / "post_create.py"
POST_START = REPO_ROOT / ".devcontainer" / "post-start.sh"
POST_START_PY = REPO_ROOT / ".devcontainer" / "post_start.py"
DEVCONTAINER_SCRIPTS = DEVCONTAINER.parent
CACHE_CONTRACT = DEVCONTAINER_SCRIPTS / "cache_contract.py"
NATIVE_TOOLS = DEVCONTAINER_SCRIPTS / "install_native_tools.py"
VERIFY_SCRIPT = DEVCONTAINER_SCRIPTS / "verify_opencode.py"

# The checkout's credentials and the loader's own control variables must not
# leak in from the caller, or process precedence hides what the lifecycle did.
LIFECYCLE_UNSET = (
    "ZAI_API_KEY",
    "Z_AI_API_KEY",
    "ZHIPU_API_KEY",
    "OPENROUTER_API_KEY",
    "GEMINI_API_KEY",
    "GITHUB_TOKEN",
    "GH_TOKEN",
    "GITHUB_PERSONAL_ACCESS_TOKEN",
    "GITHUB_PAT",
    "GITHUB_MCP_PAT",
    "UNITY_MCP_BEARER_TOKEN",
    "UNITY_MCP_ENABLED",
    "AI_BACKENDS_REPO_ROOT",
    "DXT_WORKSPACE_ROOT",
    "DXT_ENV_AUTOLOAD_DISABLED",
    "DXT_ENV_AUTOLOAD_ACTIVE",
    "BASH_ENV",
    # The one lifecycle variable post-create retargets work with; an ambient
    # value would silently move safe.directory and the autoload block.
    "containerWorkspaceFolder",
)

# The lifecycle sandbox only resolves the stubbed CLIs plus the core utilities
# the scripts reach for (flock, grep, and friends).
LIFECYCLE_PATH = "/usr/bin:/bin:/usr/sbin:/sbin"

CREDENTIAL_NAMES = (
    "GITHUB_TOKEN",
    "GH_TOKEN",
    "GITHUB_PERSONAL_ACCESS_TOKEN",
    "GITHUB_PAT",
    "GITHUB_MCP_PAT",
    "ZAI_API_KEY",
    "Z_AI_API_KEY",
    "ZHIPU_API_KEY",
    "OPENROUTER_API_KEY",
)

SKIP_ON_WINDOWS = unittest.skipIf(sys.platform == "win32", "the lifecycle scripts are bash")

FAKE_OPENCODE_V2 = """#!/usr/bin/env bash
printf '%s\\n' "${DXT_FAKE_OPENCODE_VERSION:-opencode v2.0.16}"
"""

FAKE_OPENCODE2_V2 = """#!/usr/bin/env bash
printf '%s\\n' "${DXT_FAKE_OPENCODE2_VERSION:-opencode v2.0.16}"
"""

FAKE_NPM_REGISTRY = """#!/usr/bin/env bash
printf '%s\\n' "${DXT_FAKE_NPM_VIEW:-[\\"2.0.0\\",\\"2.0.16\\",\\"2.0.15\\"]}"
"""

STUB_NPM_OK = """#!/bin/bash
exit 0
"""

# Mirrors `agy`: a bare version line, and an `update` subcommand whose
# result decides whether the installed copy survives.
FAKE_AGY = """#!/usr/bin/env bash
if [[ "${1:-}" == "--version" ]]; then
    printf '%s\\n' "${DXT_FAKE_AGY_VERSION:-1.5.17}"
    exit 0
fi
if [[ "${1:-}" == "update" ]]; then
    printf '%s\\n' "$*" >> "${DXT_FAKE_AGY_LOG}"
    exit "${DXT_FAKE_AGY_UPDATE_RESULT:-0}"
fi
exit 0
"""

STUB_CACHE_CONTRACT = r"""from pathlib import Path

def repair_cache_permissions(checkout: Path) -> bool:
    with (checkout / "cache-calls.txt").open("a", encoding="utf-8") as calls:
        calls.write("repair\n")
    return True
"""

STUB_INSTALLER = """import os
import sys
import tarfile
from pathlib import Path

with Path("installer-calls.txt").open("a", encoding="utf-8") as calls:
    print("installer", *sys.argv[1:], file=calls)
sys.exit(int(os.environ.get("DXT_FAKE_INSTALLER_RESULT", "0")))
"""

STUB_AI_BACKENDS = """#!/usr/bin/env python3
import os
import sys
import tarfile
from pathlib import Path

with Path("ai-backends-calls.txt").open("a", encoding="utf-8") as log:
    print(*sys.argv[1:], file=log)
with Path("ai-backends-bash-env.txt").open("a", encoding="utf-8") as log:
    print("BASH_ENV=" + os.environ.get("BASH_ENV", "<unset>"), file=log)
"""


STUB_DOTNET = """#!/usr/bin/env bash
printf '%s\\n' "$*" >> dotnet-calls.txt
printf '%s\\n' '9.0.100'
"""

STUB_PREK = """#!/usr/bin/env bash
printf '%s\\n' "$*" >> prek-calls.txt
"""

# Answers the summary's `node --version` probe and records the MCP configure
# run; the flip makes the optional configure step fail mid-bootstrap.
STUB_NODE_CONFIGURE = """#!/usr/bin/env bash
if [[ "${1:-}" == "--version" ]]; then
    printf '%s\\n' 'v24.0.0'
    exit 0
fi
if [[ "$*" == *"configure --offline"* ]]; then
    if [[ "${DXT_FAKE_NODE_CONFIGURE:-0}" == "1" ]]; then
        exit 1
    fi
    printf '%s\\n' "$*" >> node-calls.txt
fi
"""

# Records every call and answers the prefix read-back the typed flow verifies.
STUB_NPM_PREFIX = """#!/usr/bin/env bash
printf '%s\\n' "$*" >> npm-calls.txt
if [[ "${1:-} ${2:-}" == "config get" ]]; then
    printf '%s\\n' "${NPM_FAKE_PREFIX:-$HOME/.local}"
fi
"""

# A legacy global loader: every non-interactive bash child sources it when
# BASH_ENV names it. The path is filled in per sandbox at write time.
BASH_ENV_LOADER = """#!/usr/bin/env bash
printf 'sourced\\n' >> '$ROOT/bash-env-marker.txt'
"""

STUB_NODE = "#!/usr/bin/env bash\nexit 0\n"

STUB_OPENCODE = """#!/usr/bin/env bash
printf '%s\\n' "$*" >> opencode-calls.txt
case "${1:-}" in
    --version) printf '%s\\n' 'opencode v2.0.16' ;;
    service)
        case "${2:-}" in
            status) printf '%s\\n' 'http://127.0.0.1:49374' ;;
            restart)
                {
                    printf 'UNITY=%s\\n' "${UNITY_MCP_BEARER_TOKEN-<unset>}"
                    printf 'GITHUB=%s\\n' "${GITHUB_TOKEN-<unset>}"
                    printf 'ZAI=%s\\n' "${ZAI_API_KEY-<unset>}"
                    printf 'BASH_ENV=%s\\n' "${BASH_ENV-<unset>}"
                } > service-token.txt
                ;;
            stop) : ;;
        esac
        ;;
    mcp)
        if [[ "${2:-}" == "list" ]]; then
            if [[ "${DXT_FAKE_MCP_STDERR:-0}" == "1" ]]; then
                # The CLI reports the failed server on stderr, exit nonzero.
                printf '%s\\n' '✗ unity-mcp failed: Unauthorized' >&2
                exit 1
            elif [[ "${DXT_FAKE_MCP_MULTIROW:-0}" == "1" ]]; then
                # A healthy project row next to a rejected stale one.
                printf '%s\\n' '✓ unity-mcp connected'
                printf '%s\\n' '✗ unity-mcp failed: Unauthorized'
            elif [[ "${DXT_FAKE_MCP_FAILURE:-0}" == "1" ]]; then
                printf '%s\\n' '✗ unity-mcp failed: Unauthorized'
            elif [[ "${DXT_FAKE_OTHER_MCP_FAILURE:-0}" == "1" ]]; then
                # A healthy unity bridge next to a failing optional server.
                printf '%s\\n' '✗ github failed: Unauthorized'
                printf '%s\\n' '✓ unity-mcp connected'
            else
                printf '%s\\n' '✓ unity-mcp connected'
            fi
        fi
        ;;
esac
"""

STUB_OPENCODE_V1 = """#!/usr/bin/env bash
case "${1:-}" in
    --version) printf '%s\\n' 'opencode v1.18.32' ;;
    mcp) [[ "${2:-}" == "list" ]] && printf '%s\\n' '✓ unity-mcp connected' ;;
esac
"""


def write_script(path: Path, body: str) -> None:
    path.write_text(body, encoding="utf-8")
    path.chmod(0o755)


def sanitize_env(unset: Iterable[str] = LIFECYCLE_UNSET) -> Dict[str, str]:
    return {key: value for key, value in os.environ.items() if key not in unset}


def line_count(text: str, needle: str) -> int:
    return sum(1 for line in text.splitlines() if needle in line)


def import_devcontainer_script(path: Path) -> ModuleType:
    spec = importlib.util.spec_from_file_location(path.stem, path)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    with mock.patch.object(sys, "path", [str(DEVCONTAINER_SCRIPTS), *sys.path]):
        spec.loader.exec_module(module)
    return module


@SKIP_ON_WINDOWS
class OpenCodeVerifierContract(unittest.TestCase):
    """A v1-only or mismatched pair must never pass the verifier gate."""

    def setUp(self) -> None:
        self.work = Path(tempfile.mkdtemp(prefix="dxt-verify-"))
        self.addCleanup(shutil.rmtree, self.work, True)
        self.bin = self.work / "bin"
        self.bin.mkdir()
        write_script(self.bin / "opencode", FAKE_OPENCODE_V2)
        write_script(self.bin / "opencode2", FAKE_OPENCODE2_V2)
        # Exclude the host's real CLIs so the alias-absent case cannot see one.
        self.verify_path = f"{self.bin}:/usr/bin:/bin"

    def run_verifier(self, **env_overrides: str) -> subprocess.CompletedProcess[str]:
        env = sanitize_env()
        env["PATH"] = self.verify_path
        env.update(env_overrides)
        return subprocess.run(
            [sys.executable, str(VERIFY_SCRIPT)],
            capture_output=True,
            text=True,
            env=env,
            timeout=120,
        )

    def test_v2_pair_verifies_the_alias(self) -> None:
        result = self.run_verifier()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("opencode and opencode2 agree", result.stdout)

    def test_a_valid_v2_command_passes_without_the_optional_alias(self) -> None:
        (self.bin / "opencode2").unlink()
        result = self.run_verifier()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("OpenCode opencode v2.0.16", result.stdout)

    def test_v1_output_is_rejected(self) -> None:
        result = self.run_verifier(
            DXT_FAKE_OPENCODE_VERSION="opencode v1.18.32",
            DXT_FAKE_OPENCODE2_VERSION="opencode v1.18.32",
        )
        self.assertNotEqual(result.returncode, 0)

    def test_later_major_passes_with_matching_alias(self) -> None:
        result = self.run_verifier(
            DXT_FAKE_OPENCODE_VERSION="opencode v10.0.0",
            DXT_FAKE_OPENCODE2_VERSION="opencode v10.0.0",
        )
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_mismatched_aliases_are_rejected(self) -> None:
        result = self.run_verifier(
            DXT_FAKE_OPENCODE_VERSION="opencode v2.0.16",
            DXT_FAKE_OPENCODE2_VERSION="opencode v1.18.32",
        )
        self.assertNotEqual(result.returncode, 0)


@SKIP_ON_WINDOWS
class BakedConfigurationContract(unittest.TestCase):
    """The image and its lifecycle wiring keep the documented shape."""

    def test_devcontainer_json_mounts_the_workspace_and_defers_bash_env(self) -> None:
        text = DEVCONTAINER.read_text(encoding="utf-8")
        for expected in (
            '"workspaceMount": "source=${localWorkspaceFolder},target=/workspaces/package,'
            'type=bind,consistency=consistent"',
            '"workspaceFolder": "/workspaces/package"',
            '"UV_PROJECT_ENVIRONMENT": '
            '"${localEnv:UV_PROJECT_ENVIRONMENT:/workspaces/package/tooling~/.venv-container-linux}"',
            '"updateContentCommand": ["python3", ".devcontainer/post_start.py", "--prepare"]',
            '"postCreateCommand": ["python3", ".devcontainer/post_create.py"]',
            '"postStartCommand": ["python3", ".devcontainer/post_start.py"]',
            '"postAttachCommand": ["python3", ".devcontainer/post_start.py", "--attach"]',
            '"waitFor": "postCreateCommand"',
        ):
            with self.subTest(expected=expected):
                self.assertIn(expected, text)
        self.assertNotIn("source=${localWorkspaceFolder}/../..", text)
        self.assertNotIn('"BASH_ENV"', text, "devcontainer must not inject credentials into every Bash subprocess")

    def test_image_precreates_all_cache_mounts(self) -> None:
        devcontainer = DEVCONTAINER.read_text(encoding="utf-8")
        workspace = re.search(r'"workspaceFolder": "([^"]+)"', devcontainer)
        assert workspace is not None
        targets = re.findall(r'"source=dxt-[^,]+,target=([^,]+),type=volume"', devcontainer)
        self.assertTrue(targets)
        paths = [Path(target.replace("${containerWorkspaceFolder}", workspace[1])) for target in targets]
        contract = import_devcontainer_script(CACHE_CONTRACT)
        self.assertCountEqual(contract.cache_mounts(Path(workspace[1])), paths)
        image = DOCKERFILE.read_text(encoding="utf-8")
        for path in paths:
            with self.subTest(path=path):
                self.assertIn(f"mkdir -p {path} \\", image)

    def test_post_start_delegates_to_the_typed_flow(self) -> None:
        shim = POST_START.read_text(encoding="utf-8")
        self.assertIn("exec python3", shim, "post-start.sh must stay a thin shim over the typed entry")
        self.assertIn("post_start.py", shim)
        text = POST_START_PY.read_text(encoding="utf-8")
        for expected in (
            '"BASH_ENV"',
            '"ai_backends.py"',
            '"configure", "--offline"',
            '"service", "status"',
            '"service", "restart"',
            "Unauthorized|Authorization header|401|forbidden",
        ):
            with self.subTest(expected=expected):
                self.assertIn(expected, text)

    def test_installer_queries_the_registry_without_sort_v(self) -> None:
        text = INSTALLER_PY.read_text(encoding="utf-8")
        self.assertIn('"version", "--json"', text)
        self.assertNotIn("sort -V", text, "the npm range parser still sorts package-name-prefixed output")

    def test_dockerfile_installs_latest_clis_and_checks_opencode_twice(self) -> None:
        text = DOCKERFILE.read_text(encoding="utf-8")
        self.assertIn("WORKDIR /workspaces/package", text)
        self.assertIn("COPY .devcontainer/verify_opencode.py /tmp/verify_opencode.py", text)
        self.assertEqual(
            line_count(text, "python3 /tmp/verify_opencode.py"),
            2,
            "the verifier must run in the install and verification layers",
        )
        specs = re.findall(
            r"^\s+(@(?:opencode/cli|nanocollective/nanocoder|anthropic-ai/claude-code)@\S+)\s+\\$",
            text,
            re.MULTILINE,
        )
        self.assertCountEqual(specs, [
            "@opencode/cli@latest",
            "@nanocollective/nanocoder@latest",
            "@anthropic-ai/claude-code@latest",
        ])

    def test_dockerfile_bakes_the_antigravity_cli_for_the_target_arch(self) -> None:
        text = DOCKERFILE.read_text(encoding="utf-8")
        self.assertIn("source=.devcontainer/install_native_tools.py", text)
        self.assertIn('install_native_tools.py antigravity --arch "$TARGETARCH"', text)
        self.assertIn('install_native_tools.py powershell --arch "$TARGETARCH"', text)
        self.assertIn('install_native_tools.py dprint --arch "$TARGETARCH"', text)
        self.assertIn("agy --version", text)
        self.assertIn("dprint --version", text)
        self.assertIn("pwsh --version", text)
        lines = text.splitlines()
        stage_start = next(index for index, line in enumerate(lines) if line.startswith("FROM "))
        self.assertIn(
            "ARG TARGETARCH",
            [line.strip() for line in lines[stage_start:]],
            "a platform ARG must be re-declared inside the stage before use",
        )


@SKIP_ON_WINDOWS
class NativeArchiveContract(unittest.TestCase):
    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.installer = import_devcontainer_script(NATIVE_TOOLS)

    @staticmethod
    def archive(member: str, content: bytes, *, symlink: bool = False) -> bytes:
        stream = io.BytesIO()
        with tarfile.open(fileobj=stream, mode="w:gz") as package:
            entry = tarfile.TarInfo(member)
            if symlink:
                entry.type = tarfile.SYMTYPE
                entry.linkname = "../external"
                package.addfile(entry)
            else:
                entry.size = len(content)
                package.addfile(entry, io.BytesIO(content))
        return stream.getvalue()

    def agy_replies(self, archive: bytes, digest: str | None = None) -> tuple[io.BytesIO, io.BytesIO]:
        url = "https://fixtures.example.test/antigravity.tar.gz"
        manifest = json.dumps({
            "version": "fixture-version", "url": url,
            "sha512": digest if digest is not None else hashlib.sha512(archive).hexdigest(),
        }).encode()
        return ArchiveResponse(manifest, url), ArchiveResponse(archive, url)

    def test_antigravity_archive_uses_target_arch_digest_and_executable_path(self) -> None:
        installer = self.installer
        destination = self.root / ".local/bin/agy"
        archive = self.archive("antigravity", b"fixture-antigravity")
        with mock.patch.object(installer, "urlopen", side_effect=self.agy_replies(archive)) as request:
            installer.install_antigravity("arm64", destination, None)
        self.assertIn("linux_arm64.json", request.call_args_list[0].args[0])
        self.assertEqual(destination.read_bytes(), b"fixture-antigravity")
        self.assertEqual(destination.stat().st_mode & 0o777, 0o755)
        self.assertEqual(list(destination.parent.iterdir()), [destination])
        self.assertEqual(str(installer.AGY), "/home/vscode/.local/bin/agy")

    def test_invalid_checksum_and_archive_member_leave_installed_binary_intact(self) -> None:
        installer = self.installer
        destination = self.root / "agy"
        destination.write_bytes(b"existing binary")
        bad_digest = self.agy_replies(self.archive("antigravity", b"new binary"), "0" * 128)
        bad_member = self.agy_replies(self.archive("antigravity", b"", symlink=True))
        for replies, error in ((bad_digest, "sha512 checksum mismatch"), (bad_member, "regular file")):
            with self.subTest(error=error), mock.patch.object(installer, "urlopen", side_effect=replies):
                with self.assertRaisesRegex(ValueError, error):
                    installer.install_antigravity("amd64", destination, None)
                self.assertEqual(destination.read_bytes(), b"existing binary")
        self.assertEqual(list(self.root.iterdir()), [destination])

    def test_powershell_extracts_only_after_its_digest_passes(self) -> None:
        installer = self.installer
        archive = self.archive("pwsh", b"fixture-powershell")
        destination = self.root / "opt/powershell"
        url = "https://github.com/PowerShell/PowerShell/releases/download/fixture"
        digest = hashlib.sha256(archive).hexdigest()
        with mock.patch.dict(installer.POWERSHELL_ARCHIVES, {"amd64": ("x64", digest)}):
            with mock.patch.object(installer, "urlopen", return_value=ArchiveResponse(archive, url)) as request:
                installer.install_powershell("amd64", destination)
        self.assertTrue(request.call_args.args[0].endswith(f"powershell-{installer.POWERSHELL_VERSION}-linux-x64.tar.gz"))
        self.assertEqual((destination / "pwsh").read_bytes(), b"fixture-powershell")
        self.assertTrue(os.access(destination / "pwsh", os.X_OK))
        with mock.patch.object(installer, "urlopen", return_value=ArchiveResponse(archive, url)):
            with self.assertRaisesRegex(ValueError, "sha256 checksum mismatch"):
                installer.install_powershell("amd64", self.root / "unverified")
        self.assertFalse((self.root / "unverified").exists())

    def test_dprint_installs_only_after_its_digest_passes(self) -> None:
        installer = self.installer
        stream = io.BytesIO()
        with zipfile.ZipFile(stream, "w") as package:
            package.writestr("dprint", b"fixture-dprint")
        archive = stream.getvalue()
        destination = self.root / "bin/dprint"
        url = "https://github.com/dprint/dprint/releases/download/fixture"
        digest = hashlib.sha256(archive).hexdigest()
        with mock.patch.dict(installer.DPRINT_ARCHIVES, {"arm64": ("aarch64", digest)}):
            with mock.patch.object(installer, "urlopen", return_value=ArchiveResponse(archive, url)) as request:
                installer.install_dprint("arm64", destination)
        self.assertTrue(request.call_args.args[0].endswith(f"{installer.DPRINT_VERSION}/dprint-aarch64-unknown-linux-gnu.zip"))
        self.assertEqual(destination.read_bytes(), b"fixture-dprint")
        self.assertEqual(destination.stat().st_mode & 0o777, 0o755)
        with mock.patch.object(installer, "urlopen", return_value=ArchiveResponse(archive, url)):
            with self.assertRaisesRegex(ValueError, "sha256 checksum mismatch"):
                installer.install_dprint("arm64", self.root / "unverified/dprint")
        self.assertFalse((self.root / "unverified").exists())
        self.assertEqual(set(installer.DPRINT_ARCHIVES), set(installer.POWERSHELL_ARCHIVES))

    def test_architecture_table_rejects_unverified_targets(self) -> None:
        self.assertEqual(self.installer.architecture("arm64"), "arm64")
        with self.assertRaisesRegex(ValueError, "unsupported target architecture"):
            self.installer.architecture("i386")


class ArchiveResponse(io.BytesIO):
    def __init__(self, data: bytes, url: str) -> None:
        super().__init__(data)
        self.url = url

    def geturl(self) -> str:
        return self.url


@SKIP_ON_WINDOWS
class CacheRepairContract(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory(prefix="dxt cache & ")
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.home = self.root / "home"
        self.home.mkdir()
        self.cache = import_devcontainer_script(CACHE_CONTRACT)
        cache_home = mock.patch.object(self.cache, "CACHE_HOME", self.home)
        cache_home.start()
        self.addCleanup(cache_home.stop)
        environment = mock.patch.dict(os.environ, {"HOME": str(self.home), "WORKSPACE_FOLDER": ""})
        environment.start()
        self.addCleanup(environment.stop)

    def run_sudo(self, args: list[str], *, check: bool = False) -> subprocess.CompletedProcess[str]:
        self.assertEqual(check, args[2] != "chown")
        if args[2] == "install":
            Path(args[-1]).mkdir(parents=True)
        return subprocess.CompletedProcess(args, 0)

    def test_only_managed_directories_are_walked_and_probes_are_cleaned(self) -> None:
        workspace = self.root / "workspace"
        with mock.patch.object(subprocess, "run", side_effect=self.run_sudo) as sudo:
            for override in ("", str(workspace)):
                sudo.reset_mock()
                os.environ["WORKSPACE_FOLDER"] = override
                self.assertTrue(self.cache.repair_cache_permissions(self.root if override else workspace))
                walked = [call.args[0] for call in sudo.call_args_list if call.args[0][2] == "find"]
                targets = (*self.cache.cache_mounts(workspace), self.home / ".local")
                uid, gid = os.getuid(), os.getgid()
                self.assertEqual(walked, [
                    ["sudo", "-n", "find", str(path), "-xdev", "!", "-uid", str(uid),
                     "-exec", "chown", "-h", f"{uid}:{gid}", "{}", "+"]
                    for path in targets
                ])
                self.assertEqual(list(self.root.rglob(".dxt-write-probe-*")), [])
                installs = [call for call in sudo.call_args_list if call.args[0][2] == "install"]
                self.assertEqual(len(installs), 0 if override else len(targets) - 1)

    def test_command_failure_stops_before_later_paths(self) -> None:
        failed = subprocess.CalledProcessError(1, ["sudo", "-n", "install"])
        with mock.patch.object(subprocess, "run", side_effect=failed) as sudo:
            with contextlib.redirect_stderr(io.StringIO()) as stderr:
                self.assertFalse(self.cache.repair_cache_permissions(self.root))
        sudo.assert_called_once()
        self.assertIn(str(self.home / ".nuget"), stderr.getvalue())

    def test_existing_npm_file_must_be_writable_after_repair(self) -> None:
        target = self.root / "package.json"
        target.touch()
        for repaired in (False, True):
            with self.subTest(repaired=repaired):
                with mock.patch.object(subprocess, "run", side_effect=self.run_sudo) as sudo:
                    with mock.patch.object(os, "access", side_effect=[False, repaired]):
                        with contextlib.redirect_stderr(io.StringIO()) as stderr:
                            self.assertEqual(self.cache.repair_cache_permissions(self.root), repaired)
                sudo.assert_called_with(["sudo", "-n", "chown", "-h", f"{os.getuid()}:{os.getgid()}", str(target)])
                if not repaired:
                    self.assertIn(str(target), stderr.getvalue())


@SKIP_ON_WINDOWS
class EnvExportParsingContract(unittest.TestCase):
    """The autoload parses `ai-backends.sh env` output as data, never sourced."""

    @classmethod
    def setUpClass(cls) -> None:
        cls.post_start = import_devcontainer_script(POST_START_PY)

    def parse(self, text: str) -> Dict[str, str]:
        environment: Dict[str, str] = {}
        self.post_start.apply_env_exports(text, environment)
        return environment

    def test_single_quoted_values_apply_with_escaped_quotes_decoded(self) -> None:
        self.assertEqual(self.parse("export KEY='a'\\''b'\n"), {"KEY": "a'b"})

    def test_a_multi_line_value_is_skipped_whole(self) -> None:
        # The producer wraps a newline-bearing value across lines; applying
        # the first fragment would corrupt the credential, so the record is
        # refused in full.
        self.assertEqual(self.parse("export GOOD='a'\nexport BAD='b'\\''\nc'\n"), {"GOOD": "a"})

    def test_non_export_lines_are_ignored(self) -> None:
        self.assertEqual(self.parse("# comment\nnope=1\nexport OK='v'\n"), {"OK": "v"})


@SKIP_ON_WINDOWS
class RunOutputTimeoutContract(unittest.TestCase):
    """run_output keeps what a probe printed before its deadline, like bash
    command substitution kept what `timeout` did not stop in time."""

    @classmethod
    def setUpClass(cls) -> None:
        cls.post_start = import_devcontainer_script(POST_START_PY)

    def write_stub(self, stdout_line: str, stderr_line: str) -> Path:
        stub = Path(tempfile.mkdtemp(prefix="dxt-run-output-")) / "stub.sh"
        self.addCleanup(shutil.rmtree, stub.parent, True)
        write_script(
            stub,
            "#!/usr/bin/env bash\n"
            f"printf '%s\\n' '{stdout_line}'\n"
            f"printf '%s\\n' '{stderr_line}' >&2\n"
            "sleep 30\n",
        )
        return stub

    def test_stdout_printed_before_the_deadline_is_returned(self) -> None:
        stub = self.write_stub("http://127.0.0.1:49374", "ignored: stderr discarded")
        result = self.post_start.run_output([str(stub)], timeout=1, merge_stderr=False)
        self.assertEqual(result, "http://127.0.0.1:49374", "a status URL printed before the deadline was discarded")

    def test_stderr_merged_output_printed_before_the_deadline_is_returned(self) -> None:
        stub = self.write_stub("ignored: stdout merged", "✗ unity-mcp failed: Unauthorized")
        result = self.post_start.run_output([str(stub)], timeout=1, merge_stderr=True)
        self.assertEqual(
            result,
            "ignored: stdout merged\n✗ unity-mcp failed: Unauthorized",
            "a rejection printed before the deadline was discarded",
        )

    def test_a_missing_binary_is_empty(self) -> None:
        self.assertEqual(self.post_start.run_output(["dxt-definitely-missing-binary"], timeout=1, merge_stderr=True), "")


@SKIP_ON_WINDOWS
class NpmRangeResolverContract(unittest.TestCase):
    """Exercise the real resolver against a stubbed registry."""

    @classmethod
    def setUpClass(cls) -> None:
        spec = importlib.util.spec_from_file_location("dxt_install_agent_clis", INSTALLER_PY)
        assert spec is not None and spec.loader is not None
        cls.installer = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.installer)

    def resolve(self, fake_view: str) -> str:
        registry = Path(tempfile.mkdtemp(prefix="dxt-registry-"))
        self.addCleanup(shutil.rmtree, registry, True)
        write_script(registry / "npm", FAKE_NPM_REGISTRY)
        env = sanitize_env()
        env["PATH"] = f"{registry}:/usr/bin:/bin"
        env["DXT_FAKE_NPM_VIEW"] = fake_view
        saved_path = os.environ.get("PATH")
        saved_view = os.environ.get("DXT_FAKE_NPM_VIEW")
        os.environ["PATH"] = env["PATH"]
        os.environ["DXT_FAKE_NPM_VIEW"] = fake_view
        try:
            return self.installer.resolve_latest_version("@opencode/cli@2")
        finally:
            if saved_path is None:
                os.environ.pop("PATH", None)
            else:
                os.environ["PATH"] = saved_path
            if saved_view is None:
                os.environ.pop("DXT_FAKE_NPM_VIEW", None)
            else:
                os.environ["DXT_FAKE_NPM_VIEW"] = saved_view

    def test_unordered_versions_resolve_to_the_highest(self) -> None:
        # `npm view <range> version` returns an array whose entries are not in
        # version order, and an exact spec returns a bare string.
        self.assertEqual(self.resolve('["2.0.0","2.0.16","2.0.15"]'), "2.0.16")

    def test_exact_spec_passes_through(self) -> None:
        self.assertEqual(self.resolve('"2.0.16"'), "2.0.16")


@SKIP_ON_WINDOWS
class AntigravityRefreshContract(unittest.TestCase):
    """The native CLI refreshes through its own updater, never through npm."""

    @classmethod
    def setUpClass(cls) -> None:
        spec = importlib.util.spec_from_file_location("dxt_install_agent_clis_agy", INSTALLER_PY)
        assert spec is not None and spec.loader is not None
        cls.installer = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.installer)

    def setUp(self) -> None:
        self.work = Path(tempfile.mkdtemp(prefix="dxt-agy-"))
        self.addCleanup(shutil.rmtree, self.work, True)
        self.bin = self.work / "bin"
        self.bin.mkdir()
        write_script(self.bin / "agy", FAKE_AGY)
        self.log = self.work / "agy-calls.txt"

    def run_refresh(self, include_fake: bool = True, **env_overrides: str) -> Tuple[int, str]:
        saved = {key: os.environ.get(key) for key in ("PATH", "DXT_FAKE_AGY_LOG", "DXT_FAKE_AGY_UPDATE_RESULT", "DXT_FAKE_AGY_VERSION")}
        os.environ["PATH"] = f"{self.bin}:/usr/bin:/bin" if include_fake else str(self.work / "empty")
        os.environ["DXT_FAKE_AGY_LOG"] = str(self.log)
        for key, value in env_overrides.items():
            os.environ[key] = value
        stderr = io.StringIO()
        try:
            with contextlib.redirect_stderr(stderr):
                code = self.installer.refresh_antigravity()
        finally:
            for key, value in saved.items():
                if value is None:
                    os.environ.pop(key, None)
                else:
                    os.environ[key] = value
        return code, stderr.getvalue()

    def calls(self) -> List[str]:
        return self.log.read_text(encoding="utf-8").splitlines() if self.log.exists() else []

    def test_version_parsing_reads_the_bare_semantic_version(self) -> None:
        saved = os.environ.get("PATH")
        os.environ["PATH"] = f"{self.bin}:/usr/bin:/bin"
        try:
            self.assertEqual(self.installer.command_version("agy"), "1.5.17")
        finally:
            if saved is None:
                os.environ.pop("PATH", None)
            else:
                os.environ["PATH"] = saved

    def test_update_runs_the_vendor_updater(self) -> None:
        code, stderr = self.run_refresh()
        self.assertEqual(code, 0, stderr)
        self.assertEqual(self.calls(), ["update"], "the refresh must use agy's own updater")

    def test_a_missing_binary_is_a_warning_not_a_failure(self) -> None:
        (self.work / "empty").mkdir()
        code, stderr = self.run_refresh(include_fake=False)
        self.assertEqual(code, 0)
        self.assertIn("not installed", stderr)

    def test_a_failed_update_keeps_the_installed_copy_and_warns(self) -> None:
        code, stderr = self.run_refresh(DXT_FAKE_AGY_UPDATE_RESULT="1")
        self.assertEqual(code, 0, "an updater failure must not fail the CLI refresh")
        self.assertIn("failed", stderr)
        self.assertIn("1.5.17", stderr, "the warning should name the copy that remains usable")


@SKIP_ON_WINDOWS
class InstallerDelegatorContract(unittest.TestCase):
    """The tracked entry point must run the refresh through its delegator."""

    def test_empty_registry_fails_closed_with_every_refresh_counted(self) -> None:
        work = Path(tempfile.mkdtemp(prefix="dxt-delegator-"))
        self.addCleanup(shutil.rmtree, work, True)
        delegation = work / "delegation"
        delegation.mkdir()
        write_script(delegation / "npm", STUB_NPM_OK)
        # The PATH holds only the delegation directory: a python3 symlink
        # serves the delegator, the stub's /bin/bash shebang needs nothing
        # else, and no real CLI can leak a different answer.
        for command in ("python3", "dirname"):
            resolved = shutil.which(command)
            assert resolved is not None, command
            (delegation / command).symlink_to(resolved)
        env = sanitize_env()
        env.update(
            {
                "PATH": str(delegation),
                "HOME": str(work / "home"),
                "TMPDIR": str(work),
                "NPM_CONFIG_PREFIX": "",
                "BASH_ENV": "",
            }
        )
        (work / "home").mkdir()
        result = subprocess.run(
            ["/bin/bash", str(INSTALLER)],
            capture_output=True,
            text=True,
            env=env,
            timeout=120,
        )
        combined = result.stdout + result.stderr
        # An empty registry with no installed CLIs fails closed with every
        # refresh counted (four packages plus the OpenCode readiness gate).
        self.assertIn("5 agent CLI refresh(es) failed", combined)


@SKIP_ON_WINDOWS
class LifecycleContract(unittest.TestCase):
    """post-start loads, normalizes, and rotates credentials; failures stop it."""

    def setUp(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="dxt-lifecycle-"))
        self.addCleanup(shutil.rmtree, self.root, True)
        self.devcontainer = self.root / ".devcontainer"
        self.devcontainer.mkdir()
        self.bin = self.root / "bin"
        self.bin.mkdir()
        self.home = self.root / "home"
        self.home.mkdir()
        (self.root / "tooling~/scripts/mcp").mkdir(parents=True)
        (self.root / "tooling~/node_modules").mkdir()
        for name in (
            POST_START_PY.name,
            "env-autoload.sh",
            "install_env_autoload.py",
            "lifecycle_lock.py",
            VERIFY_SCRIPT.name,
            "ai_backends.py",
            "backend_credentials.py",
            "backend_profiles.py",
        ):
            shutil.copy2(REPO_ROOT / ".devcontainer" / name, self.devcontainer / name)
        write_script(self.devcontainer / CACHE_CONTRACT.name, STUB_CACHE_CONTRACT)
        write_script(self.devcontainer / INSTALLER_PY.name, STUB_INSTALLER)
        write_script(self.bin / "node", STUB_NODE)
        write_script(self.bin / "opencode", STUB_OPENCODE)
        (self.home / ".bashrc").touch()
        (self.home / ".profile").touch()
        (self.root / "package.json").write_text("", encoding="utf-8")

    def calls(self) -> List[str]:
        calls = self.root / "opencode-calls.txt"
        if not calls.exists():
            return []
        return calls.read_text(encoding="utf-8").splitlines()

    def service_tokens(self) -> str:
        return (self.root / "service-token.txt").read_text(encoding="utf-8")

    def seed(self, *lines: str) -> None:
        (self.root / ".env.local").write_text("".join(f"{line}\n" for line in lines), encoding="utf-8")

    def run_lifecycle(self, *args: str, **env_overrides: str) -> subprocess.CompletedProcess[str]:
        env = sanitize_env()
        env.update(
            {
                "DXT_FAKE_MCP_FAILURE": env_overrides.pop("mcp_failure", "0"),
                "DXT_FAKE_MCP_STDERR": env_overrides.pop("mcp_stderr", "0"),
                "DXT_FAKE_MCP_MULTIROW": env_overrides.pop("mcp_multirow", "0"),
                "DXT_FAKE_OTHER_MCP_FAILURE": env_overrides.pop("other_failure", "0"),
                "HOME": str(self.home),
                "WORKSPACE_FOLDER": str(self.root),
                "TMPDIR": str(self.root),
                "PATH": f"{self.bin}:{LIFECYCLE_PATH}",
                **env_overrides,
            }
        )
        return subprocess.run(
            [sys.executable, str(self.devcontainer / POST_START_PY.name), *args],
            capture_output=True,
            text=True,
            env=env,
            timeout=120,
        )

    def test_first_run_loads_bridge_credentials_and_reaches_the_service_twice(self) -> None:
        self.seed("UNITY_MCP_ENABLED=1", "UNITY_MCP_BEARER_TOKEN=workstation-token",
                  "Z_AI_API_KEY=zai-file-key", "GITHUB_PERSONAL_ACCESS_TOKEN=github-file-key")
        result = self.run_lifecycle()
        self.assertEqual(result.returncode, 0, result.stderr)
        # Each MCP probe follows a completed restart and token file write.
        deadline = time.monotonic() + 30
        while self.calls().count("mcp list") < 2:
            if time.monotonic() >= deadline:
                self.fail(f"the background OpenCode refresh never finished ({len(self.calls())} call(s) seen)")
            time.sleep(0.2)
        self.assertEqual((self.root / "installer-calls.txt").read_text(encoding="utf-8"), "installer\n")
        self.assertIn("UNITY=workstation-token", self.service_tokens(), "post-start passes the workstation bearer token to OpenCode")
        self.assertIn("GITHUB=github-file-key", self.service_tokens(), "post-start normalizes the GitHub alias")
        self.assertIn("ZAI=zai-file-key", self.service_tokens(), "post-start normalizes the Z.AI alias")

    def test_attach_passes_the_github_mcp_alias_through(self) -> None:
        self.seed("GITHUB_MCP_PAT=github-mcp-key")
        result = self.run_lifecycle("--attach")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("GITHUB=github-mcp-key", self.service_tokens(), "post-start normalizes the GITHUB_MCP_PAT alias")

    def test_env_exports_the_supplying_alias_alongside_the_canonical_name(self) -> None:
        # `env` must export a credential under the alias that supplied it as
        # well as the canonical name: generated OpenCode configs reference the
        # alias ({env:GITHUB_MCP_PAT}, {env:Z_AI_API_KEY}), and a {env:NAME}
        # lookup resolves only when that exact name is exported.
        self.seed("GITHUB_MCP_PAT=github-mcp-key", "Z_AI_API_KEY=zai-underscore-key")
        env = sanitize_env(CREDENTIAL_NAMES)
        env["AI_BACKENDS_REPO_ROOT"] = str(self.root)
        result = subprocess.run(
            [sys.executable, "-I", str(self.devcontainer / "ai_backends.py"), "env"],
            capture_output=True,
            text=True,
            env=env,
            timeout=120,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        for expected in (
            "export GITHUB_TOKEN='github-mcp-key'",
            "export GITHUB_MCP_PAT='github-mcp-key'",
            "export ZAI_API_KEY='zai-underscore-key'",
            "export Z_AI_API_KEY='zai-underscore-key'",
        ):
            with self.subTest(expected=expected):
                self.assertIn(expected, result.stdout)

    def test_attach_refreshes_a_rotated_token(self) -> None:
        self.seed(
            "UNITY_MCP_BEARER_TOKEN=rotated-token",
            "Z_AI_API_KEY=zai-file-key",
            "GITHUB_PERSONAL_ACCESS_TOKEN=github-file-key",
        )
        result = self.run_lifecycle("--attach")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("UNITY=rotated-token", self.service_tokens(), "post-attach refreshes the OpenCode service token")

    def test_standalone_attach_restarts_service_without_polling_unity(self) -> None:
        result = self.run_lifecycle("--attach")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("service restart", self.calls())
        self.assertNotIn("mcp list", self.calls())

    def test_unauthorized_unity_service_is_rejected_and_stopped(self) -> None:
        result = self.run_lifecycle("--attach", UNITY_MCP_ENABLED="1", mcp_failure="1")
        self.assertIn("rejected the Unity credentials", result.stderr)
        self.assertIn("service stop", self.calls(), "post-attach did not stop the unusable OpenCode service")

    def test_optional_server_failure_keeps_the_healthy_service(self) -> None:
        # Another server failing must never stop a healthy service (issue: a
        # global Unauthorized match in the readiness probe).
        result = self.run_lifecycle("--attach", UNITY_MCP_ENABLED="1", other_failure="1")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertNotIn("service stop", self.calls(), "an unauthorized optional server stopped a healthy OpenCode service")
        self.assertNotIn("rejected the Unity credentials", result.stderr, "an unauthorized optional server was reported as a Unity credential failure")
        self.assertIn(f"DXT_WORKSPACE_ROOT='{self.root}'", (self.home / ".bashrc").read_text(encoding="utf-8"), "post-attach did not migrate the interactive autoload block")

    def run_autoload_installer(self) -> subprocess.CompletedProcess[str]:
        env = sanitize_env()
        env["HOME"] = str(self.home)
        env["TMPDIR"] = str(self.root)
        env["PATH"] = f"{self.bin}:{LIFECYCLE_PATH}"
        return subprocess.run(
            [sys.executable, str(self.devcontainer / "install_env_autoload.py"), str(self.root)],
            capture_output=True,
            text=True,
            env=env,
            timeout=120,
        )

    def write_rc(self, *lines: str) -> None:
        (self.home / ".bashrc").write_text("".join(f"{line}\n" for line in lines), encoding="utf-8")

    def test_unterminated_autoload_marker_fails_and_keeps_the_tail(self) -> None:
        self.write_rc(
            "export EDITOR=code",
            "# >>> dxcommandterminal .env.local autoload >>>",
            f"DXT_WORKSPACE_ROOT='{self.root}'",
            'alias ll="ls -la"',
        )
        result = self.run_autoload_installer()
        self.assertNotEqual(result.returncode, 0, "an unterminated autoload block was reported as installed")
        self.assertIn('alias ll="ls -la"', (self.home / ".bashrc").read_text(encoding="utf-8").splitlines(), "an unterminated autoload block truncated the rest of the rc file")

    def test_reversed_autoload_marker_fails_and_keeps_the_tail(self) -> None:
        self.write_rc(
            "export KEEPME=1",
            "# <<< dxcommandterminal .env.local autoload <<<",
            "# >>> dxcommandterminal .env.local autoload >>>",
            f"DXT_WORKSPACE_ROOT='{self.root}'",
        )
        result = self.run_autoload_installer()
        self.assertNotEqual(result.returncode, 0, "a reversed autoload block was reported as installed")
        self.assertIn("export KEEPME=1", (self.home / ".bashrc").read_text(encoding="utf-8").splitlines(), "a reversed autoload block truncated the rest of the rc file")

    def test_autoload_block_lands_after_the_interactive_guard_without_leaking(self) -> None:
        self.write_rc(
            "# If not running interactively, do not do anything",
            "case $- in",
            "    *i*) ;;",
            "      *) return;;",
            "esac",
        )
        result = self.run_autoload_installer()
        self.assertEqual(result.returncode, 0, "a clean rc file could not receive the autoload block")
        self.assertIn("# >>> dxcommandterminal .env.local autoload >>>", (self.home / ".bashrc").read_text(encoding="utf-8").splitlines(), "the autoload block was not installed")
        # The inner shell must expand $HOME and the credentials, not this one.
        self.seed("Z_AI_API_KEY=zai-file-key", "GITHUB_TOKEN=github-key")
        env = sanitize_env((*CREDENTIAL_NAMES, "UNITY_MCP_BEARER_TOKEN", "DXT_WORKSPACE_ROOT"))
        env["HOME"] = str(self.home)
        env["PATH"] = f"{self.bin}:{LIFECYCLE_PATH}"
        leaked = subprocess.run(
            ["/bin/bash", "-c", '. "$HOME/.bashrc"; env | grep -cE "^(ZAI_API_KEY|GITHUB_TOKEN)=" || true'],
            capture_output=True,
            text=True,
            env=env,
            timeout=120,
        )
        self.assertEqual(leaked.stdout.strip(), "0", f"a non-interactive .bashrc source imported {leaked.stdout.strip()} credential(s)")

    def test_attach_rejects_a_v1_only_opencode(self) -> None:
        # The gate this change exists for: a v1-only image must not reach the
        # attach point. The stub reports v1 through the same commands the
        # verifier reads.
        write_script(self.bin / "opencode", STUB_OPENCODE_V1)
        result = self.run_lifecycle("--attach")
        self.assertNotEqual(result.returncode, 0, "post-start attached with a v1-only OpenCode")
        self.assertEqual(result.stderr.count("OpenCode v2 or later is required"), 2)
        self.assertEqual((self.root / "installer-calls.txt").read_text(encoding="utf-8"), "installer\n")

    def test_a_legacy_bash_env_loader_never_reaches_the_service(self) -> None:
        # post-start strips BASH_ENV before any child runs: a global loader
        # would hand every agent subprocess the file's contents.
        self.seed("UNITY_MCP_BEARER_TOKEN=rotated-token")
        result = self.run_lifecycle("--attach", BASH_ENV="/tmp/leak-loader.sh")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn(
            "BASH_ENV=<unset>",
            self.service_tokens(),
            "a legacy BASH_ENV loader reached the restarted OpenCode service",
        )

    def test_the_autoload_disable_flag_keeps_credentials_from_the_service(self) -> None:
        # The same flag agent launchers set to scrub inherited secrets must
        # also keep the checkout's own credentials out of this lifecycle.
        self.seed("UNITY_MCP_BEARER_TOKEN=scrubbed-token")
        result = self.run_lifecycle("--attach", DXT_ENV_AUTOLOAD_DISABLED="1")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn(
            "UNITY=<unset>",
            self.service_tokens(),
            "DXT_ENV_AUTOLOAD_DISABLED did not keep the seeded credential from the service",
        )

    def test_a_rejection_reported_on_stderr_still_stops_the_service(self) -> None:
        # The probe reads the mcp list the way bash command substitution did:
        # stderr merged, output used whatever the exit code was.
        result = self.run_lifecycle("--attach", UNITY_MCP_ENABLED="1", mcp_stderr="1")
        self.assertIn("rejected the Unity credentials", result.stderr)
        self.assertIn("service stop", self.calls(), "a stderr-reported rejection did not stop the OpenCode service")

    def test_a_rejected_row_beside_a_healthy_one_still_stops_the_service(self) -> None:
        # Every unity-mcp row decides the probe, not just the first: a stale
        # duplicate entry running on rejected credentials must be stopped.
        result = self.run_lifecycle("--attach", UNITY_MCP_ENABLED="1", mcp_multirow="1")
        self.assertIn("rejected the Unity credentials", result.stderr)
        self.assertIn("service stop", self.calls(), "a rejected duplicate unity-mcp row did not stop the service")

    def test_prepare_stops_after_the_readiness_gate(self) -> None:
        # updateContentCommand: repair, configure, and verify v2 - but never
        # touch the service, the rc files, or the background refresh.
        result = self.run_lifecycle("--prepare")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((self.root / "cache-calls.txt").read_text(encoding="utf-8").splitlines(), ["repair"])
        self.assertNotIn("service restart", self.calls(), "--prepare restarted the OpenCode service")
        self.assertNotIn(
            "# >>> dxcommandterminal .env.local autoload >>>",
            (self.home / ".bashrc").read_text(encoding="utf-8"),
            "--prepare installed the interactive autoload block",
        )

    def test_an_unknown_mode_is_refused(self) -> None:
        result = self.run_lifecycle("--frobnicate")
        self.assertEqual(result.returncode, 2, "an unknown lifecycle mode was not refused")


    def test_failed_repair_stops_start_and_prepare_but_attach_skips_repair(self) -> None:
        write_script(self.devcontainer / CACHE_CONTRACT.name, STUB_CACHE_CONTRACT.replace("return True", "return False"))
        write_script(self.bin / "node", STUB_NODE_CONFIGURE)
        node_calls = self.root / "node-calls.txt"
        for args in ((), ("--prepare",)):
            with self.subTest(args=args):
                result = self.run_lifecycle(*args)
                self.assertEqual(result.returncode, 1, result.stderr)
                self.assertEqual(self.calls(), [])
                self.assertFalse(node_calls.exists())
        calls = self.root / "cache-calls.txt"
        self.assertEqual(calls.read_text(encoding="utf-8").splitlines(), ["repair", "repair"])
        result = self.run_lifecycle("--attach")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(calls.read_text(encoding="utf-8").splitlines(), ["repair", "repair"])
        self.assertEqual(node_calls.read_text(encoding="utf-8").splitlines(), [
            str(self.root / "tooling~/scripts/mcp/unity-mcp.mjs") + " configure --offline",
        ])


@SKIP_ON_WINDOWS
class PostCreateContract(unittest.TestCase):
    """post-create repairs, configures, and bootstraps; fatal steps stop it.

    The sandbox mirrors the LifecycleContract harness: real tracked entries
    for the typed flow, stubbed CLIs and optional tools, and a sanitized PATH
    so nothing outside the sandbox can answer a probe.
    """

    def setUp(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="dxt-post-create-"))
        self.addCleanup(shutil.rmtree, self.root, True)
        self.devcontainer = self.root / ".devcontainer"
        self.devcontainer.mkdir()
        self.bin = self.root / "bin"
        self.bin.mkdir()
        self.home = self.root / "home"
        self.home.mkdir()
        (self.root / "tooling~/scripts/mcp").mkdir(parents=True)
        (self.root / "tooling~/node_modules").mkdir()
        for name in (
            POST_CREATE_PY.name,
            "install_env_autoload.py",
            "lifecycle_lock.py",
            VERIFY_SCRIPT.name,
        ):
            shutil.copy2(REPO_ROOT / ".devcontainer" / name, self.devcontainer / name)
        write_script(self.devcontainer / CACHE_CONTRACT.name, STUB_CACHE_CONTRACT)
        write_script(self.devcontainer / INSTALLER_PY.name, STUB_INSTALLER)
        write_script(self.devcontainer / "ai_backends.py", STUB_AI_BACKENDS)
        write_script(self.bin / "node", STUB_NODE_CONFIGURE)
        write_script(self.bin / "npm", STUB_NPM_PREFIX)
        write_script(self.bin / "dotnet", STUB_DOTNET)
        write_script(self.bin / "prek", STUB_PREK)
        write_script(self.bin / "opencode", FAKE_OPENCODE_V2)
        write_script(self.bin / "opencode2", FAKE_OPENCODE2_V2)
        (self.home / ".bashrc").touch()
        (self.home / ".profile").touch()
        (self.root / "package.json").write_text("", encoding="utf-8")
        for name in ("Runtime", "Editor", "Tests"):
            (self.root / name).mkdir()

    def calls(self, name: str) -> List[str]:
        record = self.root / name
        if not record.exists():
            return []
        return record.read_text(encoding="utf-8").splitlines()

    def run_post_create(self, **env_overrides: str) -> subprocess.CompletedProcess[str]:
        env = sanitize_env()
        env.update(
            {
                "HOME": str(self.home),
                "TMPDIR": str(self.root),
                "PATH": f"{self.bin}:{LIFECYCLE_PATH}",
                **env_overrides,
            }
        )
        return subprocess.run(
            [sys.executable, str(self.devcontainer / POST_CREATE_PY.name)],
            capture_output=True,
            text=True,
            env=env,
            timeout=180,
        )

    def rc_text(self, name: str) -> str:
        return (self.home / name).read_text(encoding="utf-8")

    def test_bootstrap_completes_and_records_every_step(self) -> None:
        result = self.run_post_create()
        self.assertEqual(result.returncode, 0, result.stderr)
        # The prefix is set and verified against the read-back.
        self.assertIn(f"config set prefix {self.home}/.local", self.calls("npm-calls.txt"))
        self.assertIn("Cache mounts are user-writable", result.stdout)
        self.assertEqual(self.calls("cache-calls.txt"), ["repair"])
        self.assertIn(f"npm prefix configured: {self.home}/.local", result.stdout)
        # The rc files gain the user-global PATH line exactly once each.
        for rc in (".bashrc", ".profile"):
            self.assertEqual(
                line_count(self.rc_text(rc), 'export PATH="$HOME/.local/bin:$PATH"'),
                1,
                f"{rc} did not gain exactly one PATH line",
            )
        # The optional bootstrap steps all ran: MCP configure, launchers,
        # .NET tools, the prek hooks, and the autoload block in both rc files.
        self.assertEqual(len(self.calls("node-calls.txt")), 1, "the MCP configure run was not recorded")
        self.assertIn("configure --offline", self.calls("node-calls.txt")[0])
        self.assertEqual(self.calls("ai-backends-calls.txt"), ["install"])
        self.assertIn("tool restore", self.calls("dotnet-calls.txt"))
        self.assertIn("install", self.calls("prek-calls.txt"))
        self.assertIn("# >>> dxcommandterminal .env.local autoload >>>", self.rc_text(".bashrc"))
        gitconfig = (self.home / ".gitconfig").read_text(encoding="utf-8")
        self.assertIn("[safe]", gitconfig)
        self.assertIn(f"directory = {self.root}", gitconfig)
        # The welcome panel names the workspace and reports every check.
        self.assertIn(f"Workspace:      {self.root}", result.stdout)
        self.assertIn("Workspace validation: 4/4 checks passed", result.stdout)
        self.assertIn("Environment setup complete!", result.stdout)

    def test_the_path_line_stays_single_after_a_rerun(self) -> None:
        self.assertEqual(self.run_post_create().returncode, 0)
        result = self.run_post_create()
        self.assertEqual(result.returncode, 0, result.stderr)
        for rc in (".bashrc", ".profile"):
            self.assertEqual(
                line_count(self.rc_text(rc), 'export PATH="$HOME/.local/bin:$PATH"'),
                1,
                f"a rerun appended a second PATH line to {rc}",
            )
        self.assertEqual(self.calls("ai-backends-calls.txt"), ["install", "install"], "a rerun skipped a bootstrap step")

    def test_a_failed_cache_repair_stops_before_the_prefix(self) -> None:
        write_script(self.devcontainer / CACHE_CONTRACT.name, STUB_CACHE_CONTRACT.replace("return True", "return False"))
        result = self.run_post_create()
        self.assertNotEqual(result.returncode, 0, "a failed cache repair did not stop post-create")
        self.assertIn("Volume permission repair failed", result.stderr)
        self.assertNotIn("Configuring npm Global Prefix", result.stdout, "the prefix ran after a failed cache repair")
        self.assertEqual(self.calls("npm-calls.txt"), [])

    def test_a_prefix_mismatch_stops_the_bootstrap(self) -> None:
        result = self.run_post_create(NPM_FAKE_PREFIX="/usr")
        self.assertNotEqual(result.returncode, 0, "an uncorrected npm prefix passed readiness")
        self.assertIn("npm prefix is '/usr', expected", result.stderr)
        self.assertNotIn("Bootstrapping Workspace", result.stdout, "the bootstrap ran after a prefix mismatch")
        self.assertEqual(self.calls("node-calls.txt"), [])

    def test_a_failed_readiness_gate_stops_before_the_bootstrap(self) -> None:
        write_script(self.bin / "opencode", STUB_OPENCODE_V1)
        result = self.run_post_create()
        self.assertNotEqual(result.returncode, 0, "post-create passed readiness with a v1-only OpenCode")
        self.assertIn("No usable OpenCode command is available", result.stderr)
        self.assertIn("OpenCode readiness check failed", result.stderr)
        self.assertNotIn("Bootstrapping Workspace", result.stdout, "the bootstrap ran after a failed gate")
        self.assertEqual(self.calls("node-calls.txt"), [])
        # The prefix step precedes the gate and still ran.
        self.assertIn(f"config set prefix {self.home}/.local", self.calls("npm-calls.txt"))

    def test_a_failed_installer_with_a_usable_cli_still_succeeds(self) -> None:
        result = self.run_post_create(DXT_FAKE_INSTALLER_RESULT="1")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("Agent refresh failed; the baked OpenCode command is usable", result.stdout)
        self.assertEqual(self.calls("installer-calls.txt"), ["installer"])

    def test_a_failing_optional_step_continues_to_the_next(self) -> None:
        result = self.run_post_create(DXT_FAKE_NODE_CONFIGURE="1")
        self.assertEqual(result.returncode, 0, "an optional configure failure failed post-create")
        self.assertIn("Configuring MCP servers for every agent front end failed (continuing)", result.stdout)
        # The steps after the failure still ran.
        self.assertEqual(self.calls("ai-backends-calls.txt"), ["install"])
        self.assertIn("# >>> dxcommandterminal .env.local autoload >>>", self.rc_text(".bashrc"))

    def test_an_unusable_lock_path_degrades_to_the_optional_failure(self) -> None:
        # A failing `flock` degraded to warn-and-continue in bash; an
        # unwritable TMPDIR must not turn the configure step into a
        # traceback that aborts the remaining bootstrap.
        result = self.run_post_create(TMPDIR=str(self.root / "no-such-directory"))
        self.assertEqual(result.returncode, 0, "an unusable lock path aborted the bootstrap")
        self.assertIn("Configuring MCP servers for every agent front end failed (continuing)", result.stdout)
        self.assertEqual(self.calls("ai-backends-calls.txt"), ["install"], "the bootstrap stopped at the lock")

    def test_a_missing_workspace_entry_is_a_warning_not_a_failure(self) -> None:
        (self.root / "Tests").rmdir()
        result = self.run_post_create()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("Tests not found", result.stdout)
        self.assertIn("Workspace validation: 3/4 checks passed", result.stdout)

    def test_a_summary_probe_answers_na_for_a_missing_cli(self) -> None:
        result = self.run_post_create()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("    claude:        N/A", result.stdout, "a missing CLI left an empty summary cell")
        self.assertIn("    nanocoder:     N/A", result.stdout)
        self.assertIn("    agy:           N/A", result.stdout)
        self.assertIn("    .NET SDK:      9.0.100", result.stdout)
        self.assertIn("    Node.js:       v24.0.0", result.stdout)
        self.assertIn("    opencode:      opencode v2.0.16", result.stdout)

    def test_container_workspace_folder_overrides_the_bootstrap_target(self) -> None:
        overlay = "/opt/overlay/workspace"
        result = self.run_post_create(containerWorkspaceFolder=overlay)
        self.assertEqual(result.returncode, 0, result.stderr)
        gitconfig = (self.home / ".gitconfig").read_text(encoding="utf-8")
        self.assertIn(overlay, gitconfig, "safe.directory did not use containerWorkspaceFolder")
        self.assertIn(f"DXT_WORKSPACE_ROOT='{overlay}'", self.rc_text(".bashrc"), "the autoload block did not use containerWorkspaceFolder")

    def test_a_legacy_bash_env_loader_never_reaches_the_children(self) -> None:
        # A global loader would hand every Bash child its contents.
        loader = self.root / "leak-loader.sh"
        write_script(loader, BASH_ENV_LOADER.replace("$ROOT", str(self.root)))
        result = self.run_post_create(BASH_ENV=str(loader))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse((self.root / "bash-env-marker.txt").exists())
        self.assertEqual(self.calls("ai-backends-calls.txt"), ["install"], "the bootstrap never ran its bash children")
        self.assertEqual(
            self.calls("ai-backends-bash-env.txt"),
            ["BASH_ENV=<unset>"],
            "a legacy BASH_ENV loader reached a bootstrap child",
        )

    def test_the_shim_delegates_to_the_typed_flow(self) -> None:
        shim = POST_CREATE.read_text(encoding="utf-8")
        self.assertIn("exec python3", shim, "post-create.sh must stay a thin shim over the typed entry")
        self.assertIn("post_create.py", shim)
        text = POST_CREATE_PY.read_text(encoding="utf-8")
        for expected in (
            '"BASH_ENV"',
            '"config", "set", "prefix"',
            '"configure", "--offline"',
            "dxt-mcp-configure.lock",
            '"ai_backends.py"',
            '"safe.directory"',
            "containerWorkspaceFolder",
        ):
            with self.subTest(expected=expected):
                self.assertIn(expected, text)


if __name__ == "__main__":
    unittest.main()
