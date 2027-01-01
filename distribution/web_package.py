import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from urllib.parse import unquote, urlsplit
import zipfile


ROOT = Path(__file__).resolve().parent.parent
FILES = tuple(sorted((ROOT / "distribution/web-files.txt").read_text().splitlines()))
SEMVER = re.compile(
    r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)"
    r"(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?"
    r"(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?"
)
METADATA = {"version", "minimumDesktopVersion", "protocolVersion"}
FIELDS = METADATA | {
    "schemaVersion", "product", "component", "channel", "packageUrl",
    "sha256", "sizeBytes", "publishedAt", "notes",
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def check_public_files(archive):
    """Reject environment files and OAuth secret markers in text and .NET strings."""
    for entry in archive.infolist():
        name = unquote(entry.filename).replace("\\", "/").lower()
        require(not any(part.startswith(".env") for part in name.split("/")),
                "Environment file in release package")
        with archive.open(entry) as stream:
            tail = b""
            while chunk := stream.read(1024 * 1024):
                data = tail + chunk.replace(b"\x00", b"").lower()
                if name == "lib/app/microsoft.aspnetcore.authentication.oauth.dll":
                    # The framework defines OAuthOptions.ClientSecret and the wire field name.
                    require(not re.search(rb"""client[_-]?secret["'\s]*[:=]""", data),
                            "OAuth secret assignment in runtime")
                else:
                    require(not any(marker in data for marker in
                                    (b"client_secret", b"clientsecret", b"client-secret")),
                            "OAuth secret marker in release package")
                tail = data[-64:]


def version_parts(value):
    match = SEMVER.fullmatch(value) if isinstance(value, str) else None
    require(match is not None, "Invalid SemVer")
    prerelease = (match[4] or "").split(".")
    require(all(not (item.isdigit() and len(item) > 1 and item.startswith("0"))
                for item in prerelease), "Invalid numeric SemVer identifier")
    return match


def validate_metadata(data):
    version = version_parts(data["version"])
    require(version[4] and version[4].split(".")[0] == "beta" and not version[5],
            "Distribution requires a beta version without build metadata")
    version_parts(data["minimumDesktopVersion"])
    protocol = data["protocolVersion"]
    require(type(protocol) is int and 0 < protocol <= 2147483647, "Invalid protocol version")


def read_metadata(contents):
    data = json.loads(contents.decode("utf-8-sig"))
    require(isinstance(data, dict) and data.keys() == METADATA, "Invalid web/version.json fields")
    validate_metadata(data)
    return data


def source_path(name):
    path = ROOT / name
    require(path.resolve() == path and path.is_file(), f"Invalid package source: {name}")
    return path


def create_zip(path):
    with zipfile.ZipFile(path, "w") as archive:
        for name in FILES:
            entry = zipfile.ZipInfo(name)
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            contents = source_path(name).read_bytes().replace(b"\r\n", b"\n")
            archive.writestr(entry, contents)


def openssl(*args):
    program = shutil.which("openssl")
    if not program:
        git_openssl = Path(r"C:\Program Files\Git\usr\bin\openssl.exe")
        require(git_openssl.is_file(), "OpenSSL is required on PATH")
        program = str(git_openssl)
    subprocess.run([program, *map(str, args)], check=True, stdout=subprocess.DEVNULL)


def verify(directory, public_key, exact_files=False):
    manifest_path = directory / "manifest.json"
    signature = directory / "manifest.sig"
    openssl("dgst", "-sha256", "-verify", public_key,
            "-sigopt", "rsa_padding_mode:pkcs1", "-signature", signature, manifest_path)
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    require(isinstance(manifest, dict) and manifest.keys() == FIELDS, "Invalid manifest fields")
    require(type(manifest["schemaVersion"]) is int and manifest["schemaVersion"] == 1
            and (manifest["product"], manifest["component"], manifest["channel"])
            == ("StreamBridge", "web", "beta"), "Unsupported manifest")
    validate_metadata(manifest)
    require(isinstance(manifest["notes"], str) and manifest["notes"].strip(), "Missing notes")
    date = manifest["publishedAt"]
    require(isinstance(date, str) and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ", date),
            "Expected a UTC publication date")
    datetime.strptime(date, "%Y-%m-%dT%H:%M:%SZ")
    name = f'web-{manifest["version"]}.zip'
    url = urlsplit(manifest["packageUrl"])
    require(url.scheme == "https" and url.hostname == "github.com" and url.netloc == "github.com"
            and not url.query and not url.fragment
            and re.fullmatch(r"/[\w.-]+/[\w.-]+/releases/download/" +
                             re.escape(f"{name[:-4]}/{name}"), url.path, re.ASCII),
            "Invalid package URL")
    path = directory / name
    require(type(manifest["sizeBytes"]) is int and 0 < manifest["sizeBytes"] == path.stat().st_size,
            "Package size mismatch")
    require(hashlib.sha256(path.read_bytes()).hexdigest() == manifest["sha256"],
            "Package SHA-256 mismatch")
    with zipfile.ZipFile(path) as archive:
        entries = archive.infolist()
        names = [entry.filename for entry in entries]
        require(len(names) == len(set(names)) and {"web/index.html", "web/version.json"} <= set(names)
                and any(name.startswith("shared/") for name in names)
                and all(re.fullmatch(r"(?:web|shared)/(?:[\w-]+/)*[\w.-]+\.(?:css|html|js|json)",
                                     name, re.ASCII) for name in names)
                and all(entry.external_attr >> 16 == 0o100644 for entry in entries),
                "Invalid ZIP entries")
        if exact_files:
            require(tuple(names) == FILES, "ZIP contents differ from the package inventory")
        require(archive.testzip() is None, "Invalid ZIP CRC")
        check_public_files(archive)
        require(read_metadata(archive.read("web/version.json")) ==
                {key: manifest[key] for key in METADATA}, "ZIP metadata mismatch")
    return manifest


def build(output, repository, notes, private_key, public_key):
    require(re.fullmatch(r"[\w.-]+/[\w.-]+", repository, re.ASCII), "Expected OWNER/REPO")
    metadata = read_metadata(source_path("web/version.json").read_bytes())
    tag = f'web-{metadata["version"]}'
    name = f"{tag}.zip"
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as temp:
        staged = Path(temp) / "updates"
        staged.mkdir()
        package = staged / name
        create_zip(package)
        manifest = {
            "schemaVersion": 1, "product": "StreamBridge", "component": "web",
            "channel": "beta", **metadata,
            "packageUrl": f"https://github.com/{repository}/releases/download/{tag}/{name}",
            "sha256": hashlib.sha256(package.read_bytes()).hexdigest(),
            "sizeBytes": package.stat().st_size,
            "publishedAt": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "notes": notes.read_text(encoding="utf-8-sig").strip(),
        }
        manifest_path = staged / "manifest.json"
        manifest_path.write_bytes((json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode())
        openssl("dgst", "-sha256", "-sign", private_key, "-sigopt", "rsa_padding_mode:pkcs1",
                "-out", staged / "manifest.sig", manifest_path)
        verify(staged, public_key, exact_files=True)
        if output.exists():
            compare(verify(output, public_key), manifest)
        else:
            staged.rename(output)
    return verify(output, public_key, exact_files=True)


def compare(previous, candidate):
    require({k: v for k, v in previous.items() if k != "publishedAt"} ==
            {k: v for k, v in candidate.items() if k != "publishedAt"},
            "Version already exists with different content or metadata")


def main():
    parser = argparse.ArgumentParser(description="Build and verify signed StreamBridge Web updates")
    commands = parser.add_subparsers(dest="command", required=True)
    for command in ("build", "verify", "compare"):
        arguments = commands.add_parser(command)
        arguments.add_argument("directory", type=Path)
        arguments.add_argument("--public-key", type=Path, required=True)
        if command == "build":
            arguments.add_argument("--repository", required=True)
            arguments.add_argument("--private-key", type=Path, required=True)
            arguments.add_argument("--notes", type=Path, default=ROOT / "distribution/web-beta-notes.md")
        if command == "compare":
            arguments.add_argument("candidate", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "build":
            manifest = build(args.directory, args.repository, args.notes, args.private_key, args.public_key)
        else:
            manifest = verify(args.directory, args.public_key)
            if args.command == "compare":
                compare(manifest, verify(args.candidate, args.public_key, exact_files=True))
        print(json.dumps(manifest, ensure_ascii=True))
    except (ValueError, TypeError, OSError, subprocess.CalledProcessError, zipfile.BadZipFile) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
