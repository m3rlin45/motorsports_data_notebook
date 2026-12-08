#!/usr/bin/env bash
# Lists the DNS records Firebase Hosting asks for, and the state of each name (#449 A3). Run from
# the operator's machine under the owner's Google login, after a name has been added to
# `hosting_domains` and merged:
#
#   infra/bootstrap/dns_records.sh staging|production
#
# It reads and changes nothing. The owner makes the records at the DNS host.

set -euo pipefail

case "${1:-}" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *)
    sed -n '2,6p' "$0" | sed 's/^# \{0,1\}//'
    exit 2
    ;;
esac

# The login's token is held in memory for this run and is never printed or written.
curl --silent --show-error --fail-with-body \
  --header "Authorization: Bearer $(gcloud auth print-access-token)" \
  --header "x-goog-user-project: ${PROJECT_ID}" \
  "https://firebasehosting.googleapis.com/v1beta1/projects/${PROJECT_ID}/sites/${PROJECT_ID}/customDomains" \
  | jq --raw-output '
    # Hosting names an action on what it wants and does not find (ADD) and on what it finds and
    # does not want (REMOVE: address records of another host at the name, for one). A record that
    # is already as Hosting wants it carries no action and is not listed.
    def records(updates): [(updates.desired[]?, updates.discovered[]?) | .records[]?
      | select(.requiredAction != null)
      | "    \(.requiredAction)  \(.domainName)  \(.type)  \(.rdata)"];
    if (.customDomains // []) == [] then "no custom domain" else
    .customDomains[] |
      "\(.name | sub(".*/"; ""))\(if .redirectTarget then "  (redirects to \(.redirectTarget))" else "" end)",
      "  host: \(.hostState // "-")   ownership: \(.ownershipState // "-")   certificate: \(.cert.state // "-")",
      "  records to make or remove:",
      (records(.requiredDnsUpdates // {}) | if . == [] then "    none" else .[] end),
      (if (.cert.state // "") | IN("CERT_ACTIVE", "CERT_PROPAGATING") then empty else
        "  optional, to have the certificate before the name is switched:",
        (records(.cert.verification.dns // {}) | if . == [] then "    none" else .[] end)
      end),
      ""
    end'
