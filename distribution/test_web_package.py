import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
import zipfile

import web_package as package


class WebPackageTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        stage = tempfile.TemporaryDirectory()
        cls.addClassCleanup(stage.cleanup)
        cls.root = Path(stage.name)
        cls.private = cls.root / "private.pem"
        cls.public = cls.root / "public.pem"
        package.openssl("genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048",
                        "-out", cls.private)
        package.openssl("pkey", "-in", cls.private, "-pubout", "-out", cls.public)
        cls.updates = cls.root / "updates"
        cls.notes = package.ROOT / "distribution/web-beta-notes.md"
        cls.repository = "RobsonFranca/StreamBridge"
        cls.manifest = package.build(cls.updates, cls.repository, cls.notes, cls.private, cls.public)
        cls.name = f'web-{cls.manifest["version"]}.zip'

    def copy(self):
        stage = tempfile.TemporaryDirectory()
        self.addCleanup(stage.cleanup)
        return shutil.copytree(self.updates, Path(stage.name) / "updates")

    def test_reject_private_configuration(self):
        for name, data in (("assets/.env", b""), ("lib/%2EENV.local", b""),
                           ("app.js", b"client_secret"), ("app.dll", "ClientSecret".encode("utf-16le")),
                           ("lib/app/Microsoft.AspNetCore.Authentication.OAuth.dll", b"ClientSecret=test")):
            with self.subTest(name=name), tempfile.TemporaryFile() as file:
                with zipfile.ZipFile(file, "w") as archive:
                    archive.writestr(name, data)
                with zipfile.ZipFile(file) as archive, self.assertRaises(ValueError):
                    package.check_public_files(archive)

    def test_inventory_relative_paths_and_metadata(self):
        self.assertEqual(package.verify(self.updates, self.public, exact_files=True), self.manifest)
        with zipfile.ZipFile(self.updates / self.name) as archive:
            index = archive.read("web/index.html").decode("utf-8-sig")
            for asset in ("events", "kick", "twitch"):
                self.assertIn(f"../shared/{asset}.js", index)
                self.assertIn(f"shared/{asset}.js", archive.namelist())
            for name in archive.namelist():
                self.assertIn(name.split("/")[0], ("web", "shared"))
                if name.endswith(".json"):
                    self.assertEqual(name, "web/version.json")

    def test_immutable_and_deterministic(self):
        candidate = self.root / "candidate"
        new = package.build(candidate, self.repository, self.notes, self.private, self.public)
        package.compare(self.manifest, new)
        self.assertEqual((self.updates / self.name).read_bytes(), (candidate / self.name).read_bytes())
        original = (self.updates / "manifest.json").read_bytes()
        package.build(self.updates, self.repository, self.notes, self.private, self.public)
        self.assertEqual((self.updates / "manifest.json").read_bytes(), original)
        with self.assertRaisesRegex(ValueError, "already exists"):
            package.build(self.updates, "other/repo", self.notes, self.private, self.public)
        self.assertEqual((self.updates / "manifest.json").read_bytes(), original)

    def test_modified_package(self):
        staged = self.copy()
        path = staged / self.name
        contents = path.read_bytes()
        path.write_bytes(bytes([contents[0] ^ 1]) + contents[1:])
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            package.verify(staged, self.public)

    def test_modified_signature_and_manifest(self):
        for name in ("manifest.sig", "manifest.json"):
            with self.subTest(name=name):
                staged = self.copy()
                path = staged / name
                contents = path.read_bytes()
                path.write_bytes(bytes([contents[0] ^ 1]) + contents[1:])
                with self.assertRaises(subprocess.CalledProcessError):
                    package.verify(staged, self.public)

    def test_signed_invalid_manifest(self):
        staged = self.copy()
        manifest = staged / "manifest.json"
        manifest.write_text(json.dumps({**self.manifest, "protocolVersion": True}), encoding="utf-8")
        package.openssl("dgst", "-sha256", "-sign", self.private, "-out",
                        staged / "manifest.sig", manifest)
        with self.assertRaisesRegex(ValueError, "protocol"):
            package.verify(staged, self.public)

    def test_invalid_version(self):
        for version in ("0.1.0", "00.1.0-beta.1", "0.1.0-beta.01", "0.1.0-alpha.1"):
            with self.subTest(version=version), self.assertRaises(ValueError):
                package.validate_metadata({**self.manifest, "version": version})
