#!/usr/bin/env bash
set -euo pipefail
: "${WEB_UPDATE_SIGNING_PRIVATE_KEY:?Missing environment signing secret}"
: "${WEB_UPDATE_SIGNING_PUBLIC_KEY:?Missing environment public key variable}"
umask 077
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
printf '%s\n' "$WEB_UPDATE_SIGNING_PRIVATE_KEY" > "$stage/private.pem"
printf '%s\n' "$WEB_UPDATE_SIGNING_PUBLIC_KEY" > "$stage/public.pem"
unset WEB_UPDATE_SIGNING_PRIVATE_KEY
public="$stage/public.pem"
updates="$stage/updates"
python distribution/web_package.py build "$updates" --repository "$GITHUB_REPOSITORY" \
  --private-key "$stage/private.pem" --public-key "$public"
rm "$stage/private.pem"
version=$(jq -er '.version' "$updates/manifest.json")
tag="web-$version"
zip="$tag.zip"

matches=$(gh api --paginate "repos/$GITHUB_REPOSITORY/releases?per_page=100" --jq \
  ".[] | select(.tag_name == \"$tag\") | .draft")
if [[ -n "$matches" ]]; then
  if [[ "$matches" != false ]]; then
    echo "Existing draft or multiple releases for $tag require review." >&2
    exit 1
  fi
  gh release download "$tag" --dir "$stage/existing" --pattern "$zip" \
    --pattern manifest.json --pattern manifest.sig
  python distribution/web_package.py compare "$stage/existing" "$updates" --public-key "$public"
  exit 0
fi

gh release create "$tag" --draft --prerelease --target "$GITHUB_SHA" --title "Web $version" \
  --notes-file distribution/web-beta-notes.md "$updates/$zip" "$updates/manifest.json" "$updates/manifest.sig"
gh release download "$tag" --dir "$stage/uploaded" --pattern "$zip" \
  --pattern manifest.json --pattern manifest.sig
for asset in "$zip" manifest.json manifest.sig; do
  cmp "$updates/$asset" "$stage/uploaded/$asset"
done
python distribution/web_package.py verify "$stage/uploaded" --public-key "$public"
gh release edit "$tag" --draft=false
