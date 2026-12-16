#!/bin/bash
# OPTIONAL, read-only, evidence only. NOT part of the test suite or CI (CI must not depend on
# the internet). Sends ONE GET to Microsoft's public, tenant-independent discovery document:
# no credentials, no token, no tenant ID. Do not loop it and do not point it at anything else.
set -euo pipefail
url="https://login.microsoftonline.com/common/v2.0/.well-known/openid-configuration"
body="$(mktemp)"
trap 'rm -f "$body"' EXIT
curl --silent --show-error --max-time 10 --fail --output "$body" \
  --write-out 'HTTP %{http_code}, %{size_download} bytes, TLS certificate verified, %{time_total}s\n' "$url"
python -c "import json,sys; d=json.load(open(sys.argv[1])); print('issuer template:', d['issuer']); print('has jwks_uri:', 'jwks_uri' in d)" "$body"
