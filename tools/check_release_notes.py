#!/usr/bin/env python3
"""Validate the release notes shown by installed Watchdog versions."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import zipfile

REPO = "bonaqu/ClashSmartWatchdog-Updates"
HEADER = "## Что нового"
EMPTY = "Автор выпуска не добавил описание."
STOP_PREFIXES = ("## ", "При переходе с ", "Для обновления в приложении")

def require(condition, message):
    if not condition:
        raise ValueError(message)

def visible_notes(body):
    lines = body.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    while lines and (not lines[0].strip() or
                     lines[0].lstrip("# ").casefold() == "что нового"):
        lines.pop(0)
    visible = []
    for line in lines:
        if line.startswith(STOP_PREFIXES):
            break
        heading = line.lstrip("#")
        if len(heading) < len(line) and heading.startswith(" "):
            line = heading.lstrip()
        elif line.startswith(("- ", "* ")):
            line = "• " + line[2:]
        visible.append(line)
    return "\n".join(visible).strip()

def validate(body):
    require(isinstance(body, str), "Release description must be a string.")
    require(body.splitlines() and body.splitlines()[0] == HEADER,
            "First line must be exactly '## Что нового' (no version number).")
    rendered = visible_notes(body)
    require(rendered and EMPTY not in rendered, "Watchdog would show empty notes.")
    bullets = [line[2:].strip() for line in rendered.splitlines() if line.startswith("• ")]
    require(bullets and all(bullets), "Add user-facing changes as '- ' bullets.")
    technical = re.compile(r"\b(?:CI|SHA-?256|WinApp\s+CLI|cross-build|GitHub\s+Actions)\b|\b[0-9a-f]{40,64}\b", re.I)
    require(not technical.search(rendered), "Technical build details belong after a separate ## heading.")
    return rendered

def verify_release(release, expected_notes=None, tag=None, digest=None, draft=False):
    require(isinstance(release, dict), "GitHub release JSON must be an object.")
    actual_tag = release.get("tag_name", "")
    require(re.fullmatch(r"v\d+\.\d+\.\d+", actual_tag), "Unexpected release tag.")
    require(tag is None or actual_tag == tag, "Release has a different tag.")
    require(release.get("draft") is draft and release.get("prerelease") is False,
            "Unexpected draft or prerelease status.")
    body = release.get("body")
    rendered = validate(body)
    if expected_notes is not None:
        normalized = lambda s: s.replace("\r\n", "\n").replace("\r", "\n").strip()
        require(normalized(body) == normalized(expected_notes),
                "Published description differs from the checked description.")
    expected_name = f"ClashSmartWatchdog-{actual_tag[1:]}-local-source-installer.zip"
    matches = [a for a in release.get("assets", []) if a.get("name") == expected_name]
    require(len(matches) == 1, "Expected exactly one correctly named installer.")
    asset = matches[0]
    require(asset.get("state") == "uploaded" and isinstance(asset.get("size"), int)
            and asset["size"] > 0, "Installer upload is incomplete.")
    require(re.fullmatch(r"sha256:[0-9a-fA-F]{64}", asset.get("digest") or ""),
            "Installer is missing its GitHub SHA-256 digest.")
    if digest is not None:
        require(asset["digest"].lower() == "sha256:" + digest.lower(),
                "Uploaded installer digest differs from approved archive.")
    return rendered

def sha_file(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()

def gh(*args, capture=False):
    return subprocess.run(["gh", *args], check=True, text=True,
                          capture_output=capture).stdout

def publish(tag, notes_path, archive, digest):
    require(re.fullmatch(r"v\d+\.\d+\.\d+", tag), "Invalid version tag.")
    notes = notes_path.read_text(encoding="utf-8")
    validate(notes)
    expected_name = f"ClashSmartWatchdog-{tag[1:]}-local-source-installer.zip"
    require(archive.name == expected_name and archive.is_file(), "Invalid installer filename.")
    require(re.fullmatch(r"[0-9a-fA-F]{64}", digest), "Supply the approved SHA-256.")
    require(sha_file(archive) == digest.lower(), "Archive differs from approved SHA-256.")
    with zipfile.ZipFile(archive) as z:
        require(z.testzip() is None, "Damaged installer ZIP.")
        require(json.loads(z.read("manifest.json")).get("version") == tag[1:],
                "Installer manifest version does not match release tag.")
    # Never overwrite a release. Verify draft asset before publishing.
    gh("release", "create", tag, str(archive.resolve()), "--repo", REPO,
       "--title", f"Clash Smart Watchdog {tag[1:]}", "--notes-file",
       str(notes_path.resolve()), "--draft")
    # Drafts may not appear in the public tag endpoint; gh release view is
    # authenticated and can locate drafts by tag.
    draft = json.loads(gh("release", "view", tag, "--repo", REPO,
                          "--json", "databaseId", capture=True))
    release = json.loads(gh("api", f"repos/{REPO}/releases/{draft['databaseId']}", capture=True))
    verify_release(release, notes, tag, digest, draft=True)
    gh("release", "edit", tag, "--repo", REPO, "--draft=false", "--latest")
    latest = json.loads(gh("api", f"repos/{REPO}/releases/latest", capture=True))
    verify_release(latest, notes, tag, digest)
    print("PASS: verified stable update, visible notes and installer digest.")

def self_test():
    good = HEADER + "\n\n### Исправления\n\n- Исправлена проверка скорости.\n\n## Проверки выпуска\n\nCI SHA-256"
    require(validate(good) == "Исправления\n\n• Исправлена проверка скорости.", "Valid notes failed.")
    require(validate(good.replace("\n", "\r\n")) == validate(good), "CRLF failed.")
    for bad in (None, "", HEADER, "## Что нового в 14.9.60\n\n- Исправление.",
                HEADER + "\n## Исправления\n- Исправление.",
                HEADER + "\n- Автор выпуска не добавил описание.",
                HEADER + "\n- CI сборка завершена."):
        try:
            validate(bad)
        except ValueError:
            pass
        else:
            raise AssertionError(f"Invalid notes were accepted: {bad!r}")
    release = {"tag_name": "v14.9.60", "draft": False, "prerelease": False,
               "body": good, "assets": [{"name": "ClashSmartWatchdog-14.9.60-local-source-installer.zip",
                                          "state": "uploaded", "size": 1,
                                          "digest": "sha256:" + "a" * 64}]}
    verify_release(release, good, "v14.9.60", "a" * 64)
    verify_release({**release, "draft": True}, good, "v14.9.60", "a" * 64, draft=True)
    for change in ({"body": "## Что нового в 14.9.60\n- Ошибка."},
                   {"draft": True}, {"prerelease": True}, {"assets": []},
                   {"tag_name": "v14.9.61"}):
        try:
            verify_release({**release, **change}, good, "v14.9.60", "a" * 64)
        except ValueError:
            pass
        else:
            raise AssertionError(f"Invalid release was accepted: {change!r}")
    print("PASS: valid template, exact historic 14.9.60 bug, empty notes, technical noise, release metadata and digest.")

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    check = sub.add_parser("check")
    check.add_argument("notes", type=Path)
    verify = sub.add_parser("verify")
    verify.add_argument("release", type=Path)
    verify.add_argument("--expected-notes", type=Path)
    verify.add_argument("--tag")
    sub.add_parser("self-test")
    pub = sub.add_parser("publish")
    pub.add_argument("--tag", required=True)
    pub.add_argument("--notes", required=True, type=Path)
    pub.add_argument("--archive", required=True, type=Path)
    pub.add_argument("--sha256", required=True)
    args = parser.parse_args()
    if args.command == "check":
        print(validate(args.notes.read_text(encoding="utf-8")))
    elif args.command == "verify":
        notes = args.expected_notes.read_text(encoding="utf-8") if args.expected_notes else None
        print(verify_release(json.loads(args.release.read_text(encoding="utf-8")), notes, args.tag))
    elif args.command == "publish":
        publish(args.tag, args.notes, args.archive, args.sha256)
    else:
        self_test()

if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, subprocess.CalledProcessError, zipfile.BadZipFile) as ex:
        print(f"Release validation failed: {ex}", file=sys.stderr)
        sys.exit(1)
