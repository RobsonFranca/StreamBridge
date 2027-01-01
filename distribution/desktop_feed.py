import argparse
import hashlib
import json
import zipfile
from pathlib import Path

from web_package import check_public_files, openssl, require, validate_metadata


FEED = "releases.desktop-beta.json"


def verify_files(directory, package_id):
    feed_path = directory / FEED
    assets = json.loads(feed_path.read_text(encoding="utf-8-sig"))["Assets"]
    require(len(assets) == 1, "Expected a single full Desktop package")
    asset = assets[0]
    version = asset["Version"]
    validate_metadata({"version": version, "minimumDesktopVersion": version, "protocolVersion": 1})
    name = f"{package_id}-{version}-desktop-beta-full.nupkg"
    require(asset["PackageId"] == package_id and asset["FileName"] == name and asset["Type"] == "Full",
            "Unexpected package identity")
    package = directory / name
    digest = hashlib.sha256()
    with package.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    require(digest.hexdigest() == asset["SHA256"].lower() and package.stat().st_size == asset["Size"],
            "Desktop package integrity failed")
    with zipfile.ZipFile(package) as archive:
        check_public_files(archive)
    return feed_path, package


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("sign", "verify"))
    parser.add_argument("directory", type=Path)
    parser.add_argument("--package-id", default="StreamBridgeDesktop")
    parser.add_argument("--public-key", type=Path, required=True)
    parser.add_argument("--private-key", type=Path)
    args = parser.parse_args()

    file, package = verify_files(args.directory, args.package_id)
    signature = file.with_suffix(".json.sig")
    if args.action == "sign":
        require(args.private_key is not None, "Signing requires --private-key")
        openssl("dgst", "-sha256", "-sign", args.private_key, "-out", signature, file)
    openssl("dgst", "-sha256", "-verify", args.public_key, "-signature", signature, file)
    print(package.name)


if __name__ == "__main__":
    main()
