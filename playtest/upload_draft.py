"""Attach one new asset to a matching draft. Never create a release, tag or replacement."""

import json
import os
from pathlib import Path
import re
import sys
from urllib.request import Request, urlopen

REPO = "xxrgo/lazer-input-and-audio"
API = f"https://api.github.com/repos/{REPO}"


def request(url, data=None):
    headers = {"Authorization": "Bearer " + os.environ["GH_TOKEN"], "Accept": "application/vnd.github+json"}
    if data is not None:
        headers["Content-Type"] = "application/gzip"
    with urlopen(Request(url, data=data, headers=headers), timeout=90) as response:
        return json.load(response)


def upload(path, tag, sha):
    if not re.fullmatch(r"playtest-[1-9][0-9]*", tag):
        raise ValueError("Enter a playtest draft tag such as playtest-4")
    if path.name != f"InputAudio-{os.environ['RID']}.tar.gz" or not path.is_file():
        raise ValueError("Expected the verified playtest archive")

    # The release-by-tag endpoint only finds published releases. A draft can
    # target a branch before its tag exists, or refer to an existing tag.
    drafts = [r for r in request(f"{API}/releases?per_page=100") if r["draft"] and r["tag_name"] == tag]
    if len(drafts) != 1:
        raise ValueError("Expected exactly one existing draft for this playtest")
    release_id = int(drafts[0]["id"])
    refs = request(f"{API}/git/matching-refs/tags/{tag}")
    if any(r["ref"] == f"refs/tags/{tag}" for r in refs):
        target = request(f"{API}/commits/refs/tags/{tag}")["sha"]
    else:
        target = drafts[0]["target_commitish"]
        if target == "master":
            target = request(f"{API}/commits/master")["sha"]
    if target != sha:
        raise ValueError("Draft and workflow must use the same commit")

    draft = request(f"{API}/releases/{release_id}")
    if not draft["draft"] or draft["tag_name"] != tag or draft["target_commitish"] != drafts[0]["target_commitish"]:
        raise ValueError("Release changed during the build")
    if any(asset["name"] == path.name for asset in draft["assets"]):
        raise ValueError(f"{path.name} already exists. Refusing to overwrite it.")

    # GitHub rejects duplicate names on POST. No delete, overwrite or publish calls.
    url = f"https://uploads.github.com/repos/{REPO}/releases/{release_id}/assets?name={path.name}"
    result = request(url, path.read_bytes())
    if result["state"] != "uploaded" or result["size"] != path.stat().st_size:
        raise RuntimeError("GitHub did not confirm a complete upload")


if __name__ == "__main__":
    upload(Path(sys.argv[1]), os.environ["DRAFT_TAG"], os.environ["GITHUB_SHA"])
