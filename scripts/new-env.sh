#!/bin/sh
# Creates the files with local secrets: .env for Docker Compose and secrets.env for Kubernetes.
# Every value is random. A file that already exists is left alone.
# On Windows, use scripts/new-env.ps1 instead.
set -eu
cd "$(dirname "$0")/.."
command -v openssl > /dev/null || { echo "This script needs openssl." >&2; exit 1; }

random() { openssl rand -base64 48 | tr -dc 'A-Za-z0-9' | cut -c1-24; }

# SQL Server wants upper case, lower case, digits and a symbol.
sql_password="Sql-$(random)-7"
demo_password="Demo-$(random)"
# ES256 private key: PKCS#8, base64 on one line.
private_key=$(openssl ecparam -name prime256v1 -genkey -noout | openssl pkcs8 -topk8 -nocrypt -outform DER | openssl base64 -A)

create() { # template, target, name of the key setting, name of the demo password setting
  if [ -e "$2" ]; then
    echo "$2 already exists and was not changed."
    return
  fi
  sed -e "s|^MSSQL_SA_PASSWORD=.*|MSSQL_SA_PASSWORD=$sql_password|" \
      -e "s|^$3=.*|$3=$private_key|" \
      -e "s|^$4=.*|$4=$demo_password|" "$1" > "$2"
  echo "Created $2. The password of the demo accounts is on the line $4."
}

create .env.example .env JWT_PRIVATE_KEY SEED_DEFAULT_PASSWORD
create k8s/overlays/local/secrets.env.example k8s/overlays/local/secrets.env Jwt__PrivateKey Seed__DefaultPassword
